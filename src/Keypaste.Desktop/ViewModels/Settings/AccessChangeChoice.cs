namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One way a method's form can change the master password, the key file or the YubiKey.</summary>
/// <param name="Choice">What the change does to it.</param>
/// <param name="Label">How the pop-up reads.</param>
internal sealed record AccessChangeChoice(KeyfileChoice Choice, string Label)
{
    public override string ToString() => Label;
}
