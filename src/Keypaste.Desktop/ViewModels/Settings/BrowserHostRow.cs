using Keypaste.Core.Browser;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One browser as Settings › Browser lists it: who it starts for keypaste's extension, and whether the extension is in it.</summary>
/// <param name="status">What the browser's manifest and folders show.</param>
internal sealed partial class BrowserHostRow(HostStatus status) : ObservableObject
{
    internal HostBrowser Browser => status.Browser;

    internal string Name => status.Browser.ToString();

    /// <summary>Whether the browser is on this computer; a browser that isn't shows no switch.</summary>
    internal bool IsInstalled => status.Extension != ExtensionState.BrowserNotFound;

    /// <summary>The row's one line: On, Off, or what is in the way.</summary>
    internal string Status => status switch
    {
        { Extension: ExtensionState.BrowserNotFound } => Strings.NotInstalled,
        { State: HostState.KeypasteMissing } => Strings.KeypasteMovedTurnOnAgain,
        { State: HostState.Other } => Strings.AnotherProgramAnswersItsExtension,
        { State: HostState.Keypaste } => Strings.On,
        { Extension: ExtensionState.Installed } => Strings.Off,
        _ => Strings.ExtensionNotInstalled,
    };

    /// <summary>Where to get the extension, while the browser lacks it.</summary>
    internal string Hint => IsInstalled && status.Extension == ExtensionState.NotFound
        ? $"Get it from {Store}."
        : string.Empty;

    internal bool HasHint => Hint.Length > 0;

    /// <summary>Whether the row has a second line, so it keeps room around both.</summary>
    internal bool IsTall => HasHint || IsConfirmingReplace;

    /// <summary>The program the browser starts for keypaste's extension, for the row's tooltip.</summary>
    internal string? Program => status.Program;

    internal bool OffersSwitch => IsInstalled && !IsConfirmingReplace;

    /// <summary>The switch's position: on while keypaste answers, and while turning on over another program waits on its confirmation.</summary>
    internal bool SwitchedOn => IsOn || IsConfirmingReplace;

    /// <summary>Whether the browser has the extension and keypaste doesn't answer it, though the person didn't turn it off, so the Browsers disclosure starts open.</summary>
    internal bool NeedsAttention => IsInstalled && (status.State is HostState.KeypasteMissing or HostState.Other || (status.Extension == ExtensionState.Installed && !IsOn && !status.TurnedOff));

    internal bool IsOn => status.State == HostState.Keypaste;

    /// <summary>The other browsers that read this one's manifest: Brave and Chrome on Windows.</summary>
    internal IReadOnlyList<HostBrowser> SharesWith => status.SharesWith;

    /// <summary>Whether turning on would overwrite another program's manifest, which keypaste cannot put back.</summary>
    internal bool ReplacesAnother => status.State == HostState.Other;

    internal string ActionName => IsOn ? $"Turn off for {Name}" : $"Turn on for {Name}";

    internal string ReplaceName => $"Replace the other program for {Name}";

    internal string ReplacePrompt => $"Replaces {status.Program} for {Name}, and keypaste can't put it back.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersSwitch), nameof(SwitchedOn), nameof(IsTall))]
    internal partial bool IsConfirmingReplace { get; set; }

    private string Store => status.Browser switch
    {
        HostBrowser.Edge => BrowserIdentity.EdgeAddOns.Store,
        HostBrowser.Firefox or HostBrowser.LibreWolf => BrowserIdentity.FirefoxAddOns.Store,
        _ => BrowserIdentity.ChromeWebStore.Store,
    };
}
