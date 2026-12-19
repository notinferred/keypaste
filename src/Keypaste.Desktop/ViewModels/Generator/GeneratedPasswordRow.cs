using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>
/// One value the generator history keeps, masked: its eye reads it from the open vault, its copy goes through the clearing
/// clipboard, and Use, in an item's Details, makes it that item's password.
/// </summary>
/// <remarks>
/// The row carries the value's id and time, never the value (THREATS T-71): it is read when revealed or copied and goes
/// nowhere else. The mask has a fixed length, since reading the length would read the value.
/// </remarks>
internal sealed partial class GeneratedPasswordRow : ObservableObject, IRevealSource
{
    private const int _maskLength = 12;

    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly Action<GeneratedPasswordRow>? _use;
    private readonly Func<GeneratedPasswordRow, Task>? _forget;

    internal GeneratedPasswordRow(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        GeneratedValue kept,
        string item,
        Action<GeneratedPasswordRow>? use = null,
        Func<GeneratedPasswordRow, Task>? forget = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(kept);

        _session = session;
        _clipboard = clipboard;
        _use = use;
        _forget = forget;
        Id = kept.Id;
        Created = kept.Created;
        Item = item;
        Field = kept.Field;
    }

    internal string Id { get; }

    internal DateTimeOffset Created { get; }

    /// <summary>When it was kept, in the person's own time and words: by its day and time ("Today, 14:02") where the row knows now, else the moment.</summary>
    internal string When => Now is { } now ? PersonTime.DayAndClock(Created.ToLocalTime(), now.ToLocalTime()) : PersonTime.Moment(Created.ToLocalTime());

    /// <summary>The item's custom field it was generated for, or null for the item's password.</summary>
    internal string? Field { get; }

    /// <summary>The time a row's age or day is told from: the pane's now, or the generator history's.</summary>
    internal DateTimeOffset? Now { get; init; }

    /// <summary>The row's name in an item's Generated passwords: "Generated 2 days ago", or "PIN, generated 2 days ago" for a custom field.</summary>
    internal string Generated => Now is { } now
        ? Field is null ? UseText.GeneratedAgo(Created, now) : UseText.FieldGeneratedAgo(Field, Created, now)
        : Caption;

    /// <summary>The line under the masked value: its field, when it was not the password, and its time.</summary>
    internal string Caption => Field is null ? When : string.Create(CultureInfo.CurrentCulture, $"{Field} · {When}");

    /// <summary>The item it was generated for, or words saying it was for none.</summary>
    internal string Item { get; }

    internal bool Uses => _use is not null;

    internal bool Forgets => _forget is not null;

    /// <summary>The copy, reveal and Use buttons' name: the row's time, never its value.</summary>
    internal string Spoken => string.Create(CultureInfo.CurrentCulture, $"{Strings.GeneratedValueName}, {When}");

    internal string CopyName => UseText.Copy(Spoken);

    internal string ForgetName => UseText.Delete(Spoken);

    internal string UseName => UseText.UseAsPassword(Spoken);

    /// <inheritdoc/>
    public int MaskedLength => _maskLength;

    /// <summary>Reads the value from the open vault into a buffer the caller disposes, or null when it is gone or the vault locked.</summary>
    internal SecretBuffer? Read() => _session.Read(vault => vault.ReadGenerated(Id), null);

    /// <inheritdoc/>
    public string? Reveal()
    {
        using var value = Read();
        return value is null ? null : new string(value.Value);
    }

    /// <inheritdoc/>
    public void Conceal()
    {
    }

    [RelayCommand]
    private Task CopyAsync() => Reveal() is { } value ? _clipboard.CopyAsync(value, Strings.GeneratedValueName) : Task.CompletedTask;

    [RelayCommand]
    private void Use() => _use?.Invoke(this);

    [RelayCommand]
    private Task ForgetAsync() => _forget?.Invoke(this) ?? Task.CompletedTask;
}
