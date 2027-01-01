using System.ComponentModel;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

// A cell changed in place: typing, generating, a login's field, an earlier value, and taking a value or a key out.
internal sealed partial class ProjectTableViewModel
{
    private readonly Dictionary<TableCell, TableDraft?> _beforeEdit = [];

    /// <summary>The cell being typed in, or null.</summary>
    internal TableCell? Editing { get; private set; }

    /// <summary>What is typed in <see cref="Editing"/>, held until it is saved as every typed secret is.</summary>
    internal SecretField? EditText { get; private set; }

    /// <summary>Whether typing opened the cell, so what is typed next follows its first character.</summary>
    internal bool StartedByTyping { get; private set; }

    internal event EventHandler? EditChanged;

    /// <summary>Everywhere else the login's value under the hand is used, the login first, or null when only this cell changes.</summary>
    internal string? AlsoChanges { get; private set; }

    /// <summary>Whether the cell being typed in is empty, where a login's field is offered.</summary>
    internal bool OffersLogin => Editing is not null && EditText is { HasValue: false };

    /// <summary>Opens a cell to type in, on its value whole, or on the first character when typing opened it.</summary>
    /// <param name="cell">The cell.</param>
    /// <param name="typed">What was typed, or null.</param>
    internal void BeginEdit(TableCell cell, char? typed = null)
    {
        EndEdit();
        cell = Written(cell);

        if (!cell.TakesEdits || _disposed || IsSaving)
        {
            return;
        }

        // While every environment is in view, a value is typed on its line under the key.
        if (IsAll && OpenedKey != cell.Row.Name)
        {
            ToggleKey(cell.Row);
        }

        var text = new SecretField(_clipboard) { TakesLines = true };
        text.Load(cell.Read() ?? string.Empty);
        Editing = cell;
        EditText = text;
        StartedByTyping = typed is not null;
        AlsoChanges = cell.HasValue && cell.Login is { } login ? UseText.ChangesToo(PlacesOf(login, cell)) : null;

        foreach (var reached in Reached(cell))
        {
            // Copied, since the draft it holds is replaced as each character is typed.
            _beforeEdit[reached] = Copy(reached.Draft);
        }

        text.PropertyChanged += OnTyped;

        if (typed is { } first)
        {
            text.RemoveAt(0, text.Length);
            text.Insert(0, first);
        }

        EditChanged?.Invoke(this, EventArgs.Empty);

        // Alone: every count over the keys is as it was until something is typed, which tells of itself.
        OnPropertyChanged(nameof(AsksForAKey));
    }

    // What is typed next goes to the cell that is shown.
    private void FollowEdit()
    {
        if (Editing is not { } cell)
        {
            return;
        }

        if (Now(cell) is not { } now)
        {
            EndEdit();
            return;
        }

        Editing = now;

        foreach (var (reached, before) in _beforeEdit.ToList())
        {
            _beforeEdit.Remove(reached);

            if (Now(reached) is { } follows)
            {
                _beforeEdit[follows] = before;
            }
            else
            {
                before?.Dispose();
            }
        }
    }

    private void OnTyped(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SecretField.MaskedLength) && Editing is { } cell && EditText is { } text)
        {
            StageText(cell, text);
            ReadLoosening();
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>Closes the cell being typed in and keeps what was typed, unsaved.</summary>
    [RelayCommand]
    internal void EndEdit() => Close(restore: false);

    /// <summary>Closes the cell being typed in and puts back what it held.</summary>
    [RelayCommand]
    internal void CancelEdit() => Close(restore: true);

    private void Close(bool restore)
    {
        if (Editing is not { } cell || EditText is not { } text)
        {
            return;
        }

        text.PropertyChanged -= OnTyped;
        Editing = null;
        EditText = null;
        AlsoChanges = null;

        foreach (var (reached, before) in _beforeEdit)
        {
            if (restore)
            {
                reached.Put(before);
            }
            else
            {
                before?.Dispose();
            }
        }

        _beforeEdit.Clear();
        text.Dispose();

        if (!restore && Filter != TableFilter.None)
        {
            _staying.Add(cell.Row.Name);
        }

        Told([cell.Row, .. _keys.Where(key => key.Cells.Any(other => other.Login is not null))]);
        EditChanged?.Invoke(this, EventArgs.Empty);
    }

    private TableDraft? Copy(TableDraft? draft)
    {
        if (draft?.Value is not { } value)
        {
            return draft;
        }

        var copy = new SecretField(_clipboard) { TakesLines = true };
        copy.TakeFrom(value);
        return draft with { Value = copy };
    }

    /// <summary>The cells a value typed in <paramref name="cell"/> changes: it alone, or with a login's value each cell of this project that uses it.</summary>
    private IEnumerable<TableCell> Reached(TableCell cell) =>
        cell.HasValue && cell.Login is { } login ? _keys.SelectMany(key => key.Cells).Where(other => other.HasValue && login.IsSameField(other.Login)) : [cell];

    private List<string> PlacesOf(ProjectLogin login, TableCell cell)
    {
        var elsewhere = Read(vault => EnvResolution.StagesReading(vault, login.Item, login.Field), null) ?? [];
        return
        [
            EntryNameSanitizer.Sanitize(login.Item.Title).Text,
            .. Reached(cell).Where(other => !ReferenceEquals(other, cell)).Select(other => other.ShownEnvironment)
                .Concat(elsewhere.Where(place => !string.Equals(place.Project, Project, StringComparison.Ordinal))
                    .Select(place => EntryNameSanitizer.Sanitize($"{place.Project} {place.Environment}").Text))
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>Marks what a cell will hold; the value the vault already has is no change.</summary>
    private void StageText(TableCell cell, SecretField text)
    {
        // An emptied cell is only this environment's, whatever its value came from.
        if (!text.HasValue)
        {
            foreach (var (reached, before) in _beforeEdit.Where(reached => !ReferenceEquals(reached.Key, cell)))
            {
                reached.Put(Copy(before));
            }

            Stage(cell, null);
        }
        else if (_beforeEdit.Keys.Where(reached => LoginBefore(reached) is not null).ToList() is { Count: > 0 } shared && LoginBefore(cell) is { } login)
        {
            foreach (var reached in shared)
            {
                Stage(reached, text, login, changesLogin: true);
            }
        }
        else
        {
            Stage(cell, text);
        }

        cell.Row.Say();
    }

    private ProjectLogin? LoginBefore(TableCell cell) => _beforeEdit.TryGetValue(cell, out var before) && before is not null ? before.Login : cell.Saved.HasValue ? cell.Saved.Login : null;

    internal SecretField Copied(SecretField text)
    {
        var copy = new SecretField(_clipboard) { TakesLines = true };
        copy.TakeFrom(text);
        return copy;
    }

    private void Stage(TableCell cell, SecretField? value, ProjectLogin? login = null, bool changesLogin = false, FieldType? type = null)
    {
        var saved = cell.Saved;
        var isSame = value is null ? !saved.HasValue
            : saved.HasValue && saved.Mark == MarkOf(value) && (login is null ? saved.Login is null : login.IsSameField(saved.Login)) && (type is null || type == saved.Copy?.Type);

        if (isSame)
        {
            cell.Put(null);
        }
        else
        {
            cell.Hold(value, login, changesLogin, type);
        }
    }

    /// <summary>Marks a change made without typing: the row stays in view whatever the filter, and everything that counts changes says so.</summary>
    private void Staged(TableCell cell)
    {
        if (Filter != TableFilter.None)
        {
            _staying.Add(cell.Row.Name);
        }

        Told([cell.Row]);
    }

    private void Told(IEnumerable<TableKeyRow> rows)
    {
        foreach (var row in rows.Distinct())
        {
            row.Say();
        }

        Arrange();
    }

    /// <summary>Takes a value out of its environment, and the key stays.</summary>
    /// <param name="cell">The cell.</param>
    [RelayCommand(CanExecute = nameof(VaultTakesChanges))]
    internal void Clear(TableCell? cell)
    {
        cell = cell is null ? null : Written(cell);

        if (cell is { TakesEdits: true, HasValue: true } && !IsSaving)
        {
            EndEdit();
            Stage(cell, null);
            Staged(cell);
        }
    }

    /// <summary>Opens the generator for a cell, which takes the value used there, unsaved like any other change; on a login's value it is the login's that changes.</summary>
    /// <param name="cell">The cell.</param>
    [RelayCommand(CanExecute = nameof(VaultTakesChanges))]
    internal void Generate(TableCell? cell)
    {
        cell = cell is null ? null : Written(cell);

        if (cell is not { TakesEdits: true } || IsSaving)
        {
            return;
        }

        EndEdit();
        var (key, environment) = (cell.Row.Name, cell.Environment);
        var (place, changes, held) = (PlaceOf(cell), ChangedBy(cell), cell.Saved.Version);

        // The table can be read again under the generator, so the cell is found again and must still be the place that was named, holding what it did.
        _actions.Generate(place, key, changes, made =>
        {
            ShowWritten();

            if (Find(key)?[environment] is not { TakesValues: true } now || IsSaving
                || !(place?.IsSameField(PlaceOf(now)) ?? PlaceOf(now) is null) || ChangedBy(now) != changes || now.Saved.Version != held)
            {
                return false;
            }

            Give(now, made);
            return true;
        });
    }

    /// <summary>What a new value for a cell changes: its environment, and with a login's value the login and each other place that uses it.</summary>
    private string ChangedBy(TableCell cell) =>
        cell.HasValue && cell.Login is { } login ? $"{cell.ShownEnvironment} · {UseText.ChangesToo(PlacesOf(login, cell))}" : cell.ShownEnvironment;

    /// <summary>The item's field a cell's value is in, or null where no one item holds it.</summary>
    private static ProjectLogin? PlaceOf(TableCell cell) =>
        cell.Login is { } login ? login
        : cell.Saved is { HasValue: true, IsOnSeveralItems: false, Source: { } source } ? new ProjectLogin(source.HeldBy, source.Field)
        : null;

    private void Give(TableCell cell, SecretField value)
    {
        if (cell.HasValue && cell.Login is { } login)
        {
            foreach (var reached in Reached(cell).ToList())
            {
                Stage(reached, value, login, changesLogin: true);
                reached.Row.Say();
            }
        }
        else
        {
            Stage(cell, value);
        }

        Staged(cell);
    }

    /// <summary>Has a cell take its value from a login's field.</summary>
    /// <param name="cell">The cell.</param>
    /// <param name="login">The login's field.</param>
    internal void UseLogin(TableCell cell, ProjectLogin login)
    {
        cell = Written(cell);

        if (Now(cell) is not { TakesEdits: true } now || IsSaving || Read(vault => ReadField(vault, login), null) is not { } value)
        {
            return;
        }

        EndEdit();
        using var text = new SecretField(_clipboard) { TakesLines = true };
        text.Load(value);
        Stage(now, text, login);
        Staged(now);
    }

    internal static string? ReadField(Vault vault, ProjectLogin login) => login.Field switch
    {
        "title" => vault.Find(login.Item)?.Title,
        "username" => vault.Find(login.Item)?.Username,
        "password" => vault.Find(login.Item)?.Password,
        "url" => vault.Find(login.Item)?.Url,
        "notes" => vault.Find(login.Item)?.Notes,
        _ => vault.ReadField(login.Item, login.Field),
    };

    /// <summary>The values a cell held before, newest first.</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The values and when each was replaced.</returns>
    internal IReadOnlyList<EarlierValue> EarlierOf(TableCell cell)
    {
        if (!cell.Saved.HasValue || cell.Saved.IsOnSeveralItems || (cell.Saved.Login ?? new ProjectLogin(cell.Saved.Source!.HeldBy, cell.Saved.Source.Field)) is not { } place)
        {
            return [];
        }

        return Read<IReadOnlyList<EarlierValue>>(vault => EarlierValue.Read(vault, place, ReadSaved(cell)), []) ?? [];
    }

    /// <summary>Puts an earlier value back, unsaved like any other change.</summary>
    /// <param name="cell">The cell.</param>
    /// <param name="earlier">The value.</param>
    internal void UseEarlier(TableCell cell, EarlierValue earlier)
    {
        cell = Written(cell);

        if (Now(cell) is not { TakesEdits: true } now || IsSaving)
        {
            return;
        }

        EndEdit();
        using var value = new SecretField(_clipboard) { TakesLines = true };
        value.Load(earlier.Value);
        Give(now, value);
    }

    /// <summary>The cell's earlier values as a list to choose from.</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The choices, newest first.</returns>
    internal IReadOnlyList<ValueChoice> EarlierChoices(TableCell cell) =>
        [.. EarlierOf(cell).Select(earlier => new ValueChoice(
            earlier.Value,
            PersonTime.DayOrClock(new DateTimeOffset(DateTime.SpecifyKind(earlier.Until, DateTimeKind.Utc)).ToLocalTime(), DateTimeOffset.Now),
            () => UseEarlier(cell, earlier),
            FieldRelease.GivesStored(cell.Saved.Type)))];

    /// <summary>What each item says where several hold the key with different values. Using one leaves that value alone, once saved.</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The choices, one for each item that can be read.</returns>
    internal IReadOnlyList<ValueChoice> ItemChoices(TableCell cell)
    {
        if (!cell.Saved.IsOnSeveralItems)
        {
            return [];
        }

        var held = Read<IReadOnlyList<ProjectHolding>>(vault => ProjectTable.ReadHoldings(vault, Project, cell.Row.Name, cell.Environment), []) ?? [];
        List<ValueChoice> choices = [];

        foreach (var holding in held)
        {
            var title = EntryNameSanitizer.Sanitize(holding.Item.Title).Text;
            var alike = held.Where(other => other.Item.Title == holding.Item.Title).ToList();
            choices.Add(new ValueChoice(holding.Value, alike.Count > 1 ? string.Create(CultureInfo.CurrentCulture, $"{title} ({alike.IndexOf(holding) + 1})") : title, () => UseHolding(cell, holding), FieldRelease.GivesStored(holding.Type)));
        }

        return choices;
    }

    private void UseHolding(TableCell cell, ProjectHolding holding)
    {
        cell = Written(cell);

        if (Now(cell) is not { TakesEdits: true } now || IsSaving)
        {
            return;
        }

        EndEdit();
        using var value = new SecretField(_clipboard) { TakesLines = true };
        value.Load(holding.Value);
        Stage(now, value, holding.Login);
        Staged(now);
    }

    /// <summary>Marks a key to be taken out everywhere; one not saved yet goes at once.</summary>
    /// <param name="row">The key.</param>
    [RelayCommand(CanExecute = nameof(VaultTakesChanges))]
    internal void RemoveKey(TableKeyRow? row)
    {
        ShowWritten();
        row = row is null ? null : Find(row.Name);

        if (row is null || IsSaving || !VaultTakesChanges)
        {
            return;
        }

        EndEdit();
        Drop(row);

        if (row.IsNew)
        {
            _keys.Remove(row);
            Arrange();
            return;
        }

        _staying.Add(row.Name);
        row.Remove(true);
        Arrange();
    }

    [RelayCommand]
    internal void KeepKey(TableKeyRow? row)
    {
        ShowWritten();
        row = row is null ? null : Find(row.Name);

        if (row is not null && !IsSaving)
        {
            row.Remove(false);
            Arrange();
        }
    }

    internal IReadOnlyList<LoginChoice> LoginsFor(TableCell cell) => Read(vault => LoginChoice.For(vault, Project, cell.Row.Name), []) ?? [];
}
