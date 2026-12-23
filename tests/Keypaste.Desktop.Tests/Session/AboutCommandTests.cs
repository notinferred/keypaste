using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.ClosingTheMainWindowTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>About keypaste opens Settings › About with a vault open, and the licences while every vault is locked, so the copyright and warranty notice is always a menu away.</summary>
[Trait("Level", "UI")]
public sealed class AboutCommandTests
{
    [Fact]
    public Task About_opens_the_licences_while_locked_and_Settings_About_once_a_vault_opens() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true), QuickUnlockKeys = () => null };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        var main = lifetime.MainWindow!;
        main.Show();
        var root = main.FindControl<ContentControl>("Root")!;
        var about = app.Menus!.AppMenu.OfType<AppCommand>().Single(command => command.Header == Strings.AboutKeypaste);
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);

        Assert.True(about.CanRun());
        about.Run();
        about.Run();
        WindowInput.Drain();

        var reader = Assert.IsType<LegalTextWindow>(Assert.Single(main.OwnedWindows));
        var texts = reader.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToList();
        Assert.Contains($"keypaste {CoreInfo.Version}", texts);
        Assert.Contains(Strings.LicenceNoWarranty, texts);
        WindowInput.Escape(reader);
        Assert.Empty(main.OwnedWindows);

        Assert.True(unlock.Offer(fixture.Path_));

        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();
        await Until(() => root.Content is ShellView);
        var shell = Assert.IsType<ShellViewModel>(((ShellView)root.Content!).DataContext);

        about.Run();
        WindowInput.Drain();

        Assert.Same(SettingsSectionChoice.About, Assert.IsType<SettingsViewModel>(shell.Content).Section);
        Assert.Empty(main.OwnedWindows);

        // Behind a sheet About waits, as Settings does.
        shell.OpenGeneratorCommand.Execute(null);
        Assert.False(about.CanRun());
    });
}
