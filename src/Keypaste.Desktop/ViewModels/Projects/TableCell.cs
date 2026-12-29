using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key in one environment: what the vault holds of it, and what it will hold once saved.</summary>
internal sealed class TableCell : ObservableObject, IRevealSource, ICountsCopies
{
    private readonly ProjectTableViewModel _table;

    internal TableCell(ProjectTableViewModel table, TableKeyRow row, ProjectTableCell saved)
    {
        _table = table;
        Row = row;
        Saved = saved;
    }

    internal TableKeyRow Row { get; }

    internal string Environment => Saved.Environment;

    internal string ShownEnvironment => EntryNameSanitizer.Sanitize(Environment).Text;

    internal ProjectTableCell Saved { get; }

    internal TableDraft? Draft { get; private set; }

    internal bool HasValue => Draft is { } draft ? draft.Value is not null : Saved.HasValue;

    /// <summary>Whether its value is hidden: always, but for one of a key marked "not secret" that is the environment's own.</summary>
    internal bool IsHidden { get; private set; } = true;

    internal bool IsChanged => !Row.IsRemoved && (Row.IsNew || Draft is not null);

    internal ProjectLogin? Login => Draft is { } draft ? draft.Login : Saved.Login;

    /// <summary>The login's title, or null when the value is the environment's own.</summary>
    internal string? LoginName => Login is { } login ? EntryNameSanitizer.Sanitize(login.Item.Title).Text : null;

    internal int MoreLines => Draft is { } draft ? draft.Value is { } value ? LinesAfterFirst(value) : 0 : Saved.MoreLines;

    /// <summary>A shown value's first line; null for a hidden one, a missing value and one nothing can read.</summary>
    internal string? Plain
    {
        get
        {
            var whole = IsHidden ? null : Draft is { } draft ? draft.Value?.Compose() : Saved.Plain;
            return whole is null ? null : TableValue.FirstLine(whole);
        }
    }

    /// <summary>The value's mark, equal to another cell's only when the values are.</summary>
    internal string? Mark => Draft is { } draft ? draft.Value is { } value ? _table.MarkOf(value) : null : Saved.Mark;

    /// <summary>The other environments with the same secret: said quietly, since a dev key in prod is a mistake people make.</summary>
    internal IReadOnlyList<string> SameAs => IsHidden && Mark is { } mark
        ? [.. Row.Cells.Where(other => !ReferenceEquals(other, this) && other.Mark == mark).Select(other => other.ShownEnvironment)]
        : [];

    /// <summary>What stops the saved value from being given to anything, in a word or two, or null.</summary>
    internal string? Problem => Draft is not null || Saved.Problems is not [var first, ..] ? null : first.Kind switch
    {
        EnvProblemKind.OnSeveralItems => UseText.OnItems(Saved.Holders.Count),
        EnvProblemKind.Expired => Strings.Expired,
        EnvProblemKind.Reference => Strings.LinkIsBroken,
        _ => Strings.NotUsable,
    };

    /// <summary>Whether several items hold the key here with different values, so there is none to show, reveal or copy until the person chooses.</summary>
    internal bool NeedsAChoice => Draft is null && Saved.IsOnSeveralItems;

    /// <summary>What is wrong with it, and that a kept .env goes without it as an agent does.</summary>
    internal string? ProblemDetail => Problem is null ? null : UseText.NoEnvGetsIt(EntryNameSanitizer.SanitizeProse(string.Join("; ", Saved.Problems.Select(problem => $"{problem.Key} {problem.Reason}")).TrimEnd('.'), 1024).Text);

    internal bool IsFile => Draft is null && Saved.IsFile;

    /// <summary>Whether it can hold what is typed, vault aside.</summary>
    internal bool TakesValues => !Row.IsRemoved && !IsFile;

    internal bool TakesEdits => TakesValues && VaultChanges.Allowed;

    internal VaultChanges VaultChanges => _table.VaultChanges;

    /// <summary>Whether a generated value makes sense here: a secret's, not a setting's.</summary>
    internal bool TakesGenerated => IsHidden && TakesValues;

    /// <summary>What a screen reader says of the cell. A secret's value is never in it.</summary>
    internal string Label
    {
        get
        {
            List<string> said = NeedsAChoice ? [] : [!HasValue ? Strings.CellMissing : IsHidden ? Strings.CellHidden : Plain ?? string.Empty];

            if (MoreLines > 0)
            {
                said.Add(UseText.MoreLines(MoreLines));
            }

            if (IsChanged)
            {
                said.Add(Strings.CellChanged);
            }

            if (SameAs is { Count: > 0 } same)
            {
                said.Add(UseText.SameAs(same));
            }

            if (LoginName is { } login)
            {
                said.Add(UseText.FromLogin(login));
            }

            if (Problem is { } problem)
            {
                said.Add(problem);
            }

            return UseText.CellIs(Row.ShownName, ShownEnvironment, said);
        }
    }

    internal void Judge() => IsHidden = !Row.IsNotSecret || Login is not null
        || (Saved is { HasValue: true, IsHidden: true, Login: null })
        || (Draft?.Value is { } value && ProjectTable.Hides(true, Row.Name, value.Compose()));

    internal void Put(TableDraft? draft)
    {
        if (!ReferenceEquals(Draft, draft))
        {
            Draft?.Dispose();
            Draft = draft;
        }
    }

    /// <summary>Has the cell hold a copy of a value from now on, or none.</summary>
    internal void Hold(SecretField? value, ProjectLogin? login, bool changesLogin)
    {
        Draft?.Dispose();
        Draft = new TableDraft(login, changesLogin) { Value = value is null ? null : _table.Copied(value) };
    }

    /// <summary>Hands over what the cell will hold, so the same cell of a table read again can take it.</summary>
    internal TableDraft? Release()
    {
        var draft = Draft;
        Draft = null;
        return draft;
    }

    /// <summary>Tells the drawing that something it shows changed, here or in another cell of the row.</summary>
    internal void Say()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public int MaskedLength => HasValue ? Mask.StoredDots : 0;

    /// <summary>The type of the value it will hold once saved: a chosen login's, and for one typed here the one the key keeps.</summary>
    internal FieldType Type => Draft is { ChangesLogin: false, Login: { } login } ? _table.TypeOf(login) : Saved.Type;

    /// <summary>Whether Copy and Reveal give anything of it, as on its item's page: never a private key, a passkey or a file.</summary>
    internal bool Gives => FieldRelease.Reaches(Type);

    public string? Reveal() => !Gives ? null : (FieldRelease.GivesStored(Type) ? Read() : _table.Given(this, "shown"))?.Split('\n', 2)[0].TrimEnd('\r');

    public void Conceal()
    {
    }

    public event EventHandler? Changed;

    /// <summary>The value itself, read from the vault or the draft as it is asked for.</summary>
    internal string? Read() => Draft is { } draft ? draft.Value?.Compose() : Saved.HasValue ? _table.ReadSaved(this) : null;

    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => _table.CopyCountedAsync(this, copy);

    private static int LinesAfterFirst(SecretField value)
    {
        var lines = 0;
        value.Meets(text =>
        {
            lines = text.TrimEnd("\r\n").Count('\n');
            return true;
        });
        return lines;
    }
}
