using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

// New key: a row of its own at the top of the table, whose name may be a whole pasted .env.
internal sealed partial class ProjectTableViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowsTable), nameof(AsksForAKey), nameof(HasNothing))]
    internal partial NewKeyRow? NewKey { get; private set; }

    private bool CanAddKey => CanSave && VaultTakesChanges;

    [RelayCommand(CanExecute = nameof(CanAddKey))]
    internal void AddKey(string? name)
    {
        ShowWritten();
        EndEdit();
        ShowsChanges = false;
        Query = string.Empty;

        // A key being typed stays, and takes the name when it has none yet.
        if (NewKey is { IsBlank: false } typed)
        {
            typed.Name = string.IsNullOrWhiteSpace(typed.Name) ? name ?? string.Empty : typed.Name;
        }
        else
        {
            NewKey?.Dispose();
            NewKey = new NewKeyRow(_clipboard, Environments, InView, name ?? string.Empty);
        }

        Arrange();
    }

    /// <summary>Closes the new key's row unless something is typed in it.</summary>
    internal void CloseBlankNewKey()
    {
        if (NewKey is { IsBlank: true })
        {
            CancelNewKey();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    internal void CancelNewKey()
    {
        NewKey?.Dispose();
        NewKey = null;
        Arrange();
    }

    /// <summary>Opens the generator for the new key's value, naming the environments that get it.</summary>
    internal void GenerateForNewKey()
    {
        if (NewKey is not { } adding || IsSaving)
        {
            return;
        }

        var goesTo = GoesTo();

        // The environments can change under the generator, so they must still be the ones that were named.
        _actions.Generate(null, adding.Name.Trim(), goesTo, made =>
        {
            if (!ReferenceEquals(adding, NewKey) || IsSaving || GoesTo() != goesTo)
            {
                return false;
            }

            adding.Value.TakeFrom(made);
            return true;
        });

        string GoesTo() => string.Join(", ", adding.Environments.Where(adding.GoesTo).Select(environment => EntryNameSanitizer.Sanitize(environment).Text));
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void ConfirmNewKey() => FinishNewKey();

    /// <summary>Puts the new key in the table, unsaved like any other change, or says what is wrong with its name.</summary>
    /// <returns>Whether it is in the table.</returns>
    internal bool FinishNewKey()
    {
        ShowWritten();

        if (NewKey is not { } adding)
        {
            return false;
        }

        if (adding.Name.Contains('=', StringComparison.Ordinal))
        {
            PasteAsName(adding.Name);
        }

        if (!ReferenceEquals(adding, NewKey))
        {
            return false;
        }

        var name = adding.Name.Trim();
        adding.Problem = name.Length == 0 ? Strings.TypeAName
            : !EnvConvention.IsValidKey(name, out _) || FieldNameRules.IsStandard(name) || !FieldNameRules.IsWritable(name, out _) ? Strings.KeyNameRule
            : _keys.Find(key => string.Equals(key.Name, name, StringComparison.OrdinalIgnoreCase)) is { } taken ? UseText.AlreadyHere(taken.ShownName)
            : !adding.CanAdd ? Strings.ChooseWhereItGoes
            : null;

        if (adding.Problem is not null)
        {
            return false;
        }

        var row = Row(new ProjectTableKey(name, false, []), isNew: true);

        foreach (var cell in row.Cells.Where(cell => adding.Value.HasValue && adding.GoesTo(cell.Environment)))
        {
            Stage(cell, adding.Value);
        }

        _keys.Insert(0, row);

        if (Filter != TableFilter.None)
        {
            _staying.Add(name);
        }

        NewKey = null;
        adding.Dispose();
        Added = row;
        OpenedKey = IsAll ? name : null;
        Told([row]);
        return true;
    }

    /// <summary>The key last added here, whose first cell takes the keyboard.</summary>
    internal TableKeyRow? Added { get; private set; }

    /// <summary>Takes what was pasted as a new key's name: a whole .env opens the import check, and one line of it fills in the row.</summary>
    /// <param name="text">What was pasted.</param>
    /// <returns>Whether it was a .env's.</returns>
    internal bool PasteAsName(string text)
    {
        var read = Read(text);

        if (read.Variables.Count > 1)
        {
            if (NewKey is { } typed && typed.Name == text)
            {
                typed.Name = string.Empty;
            }

            CloseBlankNewKey();
            _actions.Import(text);
            return true;
        }

        if (read.Variables is [var only] && NewKey is { } adding)
        {
            adding.Name = only.Key;
            adding.Value.Load(only.Value);
            return true;
        }

        return false;
    }

    private static DotEnvDocument Read(string text)
    {
        _ = DotEnv.TryParse(text, out var document);
        return document;
    }

    /// <summary>Pastes into the new key's name, where a .env is taken for what it is.</summary>
    [RelayCommand]
    private async Task PasteNameAsync()
    {
        using var pasted = new SecretBuffer();

        if (NewKey is { } adding && await _clipboard.TryPasteLinesIntoAsync(pasted).ConfigureAwait(true) == PasteOutcome.Pasted && ReferenceEquals(adding, NewKey))
        {
            var text = new string(pasted.Value);

            if (!PasteAsName(text))
            {
                adding.Name = text.Split('\n', 2)[0].Trim();
            }
        }
    }

    /// <summary>Pastes with nothing chosen to paste into: a .env opens the import check and anything else is left alone.</summary>
    [RelayCommand(CanExecute = nameof(VaultTakesChanges))]
    private async Task PasteAsync()
    {
        using var pasted = new SecretBuffer();

        if (NewKey is null && await _clipboard.TryPasteLinesIntoAsync(pasted).ConfigureAwait(true) == PasteOutcome.Pasted)
        {
            PasteOnTable(new string(pasted.Value));
        }
    }

    /// <summary>Opens the import check when what was pasted on the table is a .env.</summary>
    /// <param name="text">What was pasted.</param>
    /// <returns>Whether it was.</returns>
    internal bool PasteOnTable(string text)
    {
        if (Read(text).Variables.Count < 2)
        {
            return false;
        }

        EndEdit();
        _actions.Import(text);
        return true;
    }
}
