using Avalonia.Controls;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Platform;

/// <summary>The real launcher, the window's own: the default browser on each platform.</summary>
internal sealed class PlatformWebLauncher(TopLevel top) : IWebLauncher
{
#pragma warning disable RS0030 // The one launcher, which takes a web address.
    private readonly OpenerProcess? _opener = OpenerProcess.ForCurrentPlatform();

    public Task<bool> OpenAsync(Uri address) => _opener?.OpenAsync(address) ?? top.Launcher.LaunchUriAsync(address);

    public Task<bool> ShowFileAsync(string path) =>
        _opener?.ShowFileAsync(path)
        ?? (Path.GetDirectoryName(path) is { } folder ? top.Launcher.LaunchUriAsync(new Uri(folder)) : Task.FromResult(false));
#pragma warning restore RS0030
}
