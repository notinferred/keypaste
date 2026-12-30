namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A key whose value can be copied.</summary>
/// <param name="copy">The copy it offers.</param>
/// <param name="name">Its name, fit to show.</param>
/// <param name="login">The login the value comes from, or null.</param>
/// <param name="note">What copying it does.</param>
/// <param name="told">Told as it is ticked or not.</param>
internal sealed partial class CopyValueRow(TableCopy copy, string name, string? login, string note, Action told) : ObservableObject
{
    internal TableCopy Copy => copy;

    internal string Key => copy.Key;

    internal string Name => name;

    internal string? Login => login;

    internal string Note => note;

    internal string Label => $"{name}, {note}";

    [ObservableProperty]
    internal partial bool IsTicked { get; set; }

    partial void OnIsTickedChanged(bool value) => told();
}
