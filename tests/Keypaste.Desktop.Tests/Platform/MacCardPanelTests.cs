using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>
/// The unlock card is the panel that takes the keyboard on a Mac, in a program that names the macOS SDK the packaged app names, which AppKit
/// changes its windows by.
/// </summary>
/// <remarks>The windows are real and never shown (<see cref="UnshownMacWindow"/>), so who gets the keys stays unseen here.</remarks>
[Trait("Level", "Process")]
public sealed class MacCardPanelTests
{
    [Fact]
    public async Task The_card_alone_is_a_panel_in_a_program_stamped_as_the_app_is()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only a Mac has it");

        var host = await StampAsync();

        try
        {
            var made = JsonSerializer.Deserialize<UnshownMacWindow.Made>(Assert.Single(await UnshownMacWindow.AskAsync(UnshownMacWindow.Card, host)))!;

            Assert.True(made.Observed, "AppKit made the windows as it does for an older SDK, so this shows nothing of the packaged app");
            Assert.True(made.CardIsPanel, "the card is no panel, so it never gets the keyboard");
            Assert.False(made.MainIsPanel);
            Assert.False(made.NextIsPanel);
        }
        finally
        {
            File.Delete(host);
        }
    }

    // This project's own program, stamped by the script that stamps the app and signed again, since that breaks the signature.
    private static async Task<string> StampAsync()
    {
        var assembly = typeof(MacCardPanelTests).Assembly.Location;
        var folder = Path.GetDirectoryName(assembly)!;
        var work = Directory.CreateTempSubdirectory("keypaste-stamp-").FullName;

        try
        {
            var app = Path.Combine(work, "keypaste-app");
            File.Copy(Path.ChangeExtension(assembly, null), app);
            File.Copy(Directory.EnumerateFiles(folder, "libAvaloniaNative.dylib", SearchOption.AllDirectories).First(), Path.Combine(work, "libAvaloniaNative.dylib"));
            await RunAsync(Path.Combine(RepoRoot(), "scripts", "macos-app-sdk.sh"), "set", work);
            await RunAsync("codesign", "--force", "--sign", "-", app);

            // A .NET program finds its assembly beside it.
            var host = Path.Combine(folder, $"stamped-{Guid.NewGuid():N}");
            File.Move(app, host);
            return host;
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static async Task RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true })!;
        var errors = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, $"{Path.GetFileName(program)}: {errors}");
    }

    private static string RepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "scripts")))
        {
            folder = folder.Parent;
        }

        return folder!.FullName;
    }
}
