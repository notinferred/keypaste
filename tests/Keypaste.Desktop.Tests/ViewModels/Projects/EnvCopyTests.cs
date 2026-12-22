using Avalonia;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>
/// Copy ▾ on a project: a stage's values leave as a <c>.env</c> only through the clipboard that clears itself and carries
/// the secret markers, a protected stage's only once the person confirms, and references and the run command plainly.
/// </summary>
[Trait("Level", "UI")]
public sealed class EnvCopyTests : IDisposable
{
    private const string _devValue = "dev-db-copy-sentinel-4e9a";
    private const string _prodValue = "prod-db-copy-sentinel-91c3";

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly FakeClipboard _clipboard = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly ClipboardCountdown _countdown;

    public EnvCopyTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", _devValue);
            ProjectVariables.Set(vault, "acme-api", "REDIS_URL", "redis://localhost:6379");
            ProjectVariables.Set(vault, "acme-api", "prod", "DATABASE_URL", _prodValue);
            vault.Save();
        }

        _countdown = new ClipboardCountdown(_clipboard, _clock);
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Copy_as_dotenv_puts_the_stage_on_the_clipboard_as_a_secret_and_takes_it_back()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var copy = Open(screen).Copy;

        await copy.CopyDotEnvCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();

        Assert.Null(screen.Error);
        Assert.False(copy.IsConfirmingCopy);
        Assert.True(_clipboard.ContentWasSetAsASecret);
        Assert.Contains($"DATABASE_URL={_devValue}\n", _clipboard.Content, StringComparison.Ordinal);
        Assert.Contains("REDIS_URL=redis://localhost:6379\n", _clipboard.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(_prodValue, _clipboard.Content, StringComparison.Ordinal);
        Assert.Equal("acme-api/dev .env", _countdown.Label);
        Assert.True(_countdown.IsCounting);

        _clock.Advance(TimeSpan.FromMinutes(5));
        await _countdown.SettledAsync();
        Assert.Null(_clipboard.Content);
    }

    [Fact]
    public async Task A_protected_stage_asks_first_and_Cancel_copies_nothing()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "prod";

        await project.Copy.CopyDotEnvCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();

        Assert.True(project.Copy.IsConfirmingCopy);
        Assert.True(project.IsFormOpen);
        Assert.Equal("Copy prod’s value?", project.Copy.CopyQuestion);
        Assert.Equal("prod is protected; the clipboard clears shortly.", project.Copy.CopyNote);
        Assert.Equal("Copy value", project.Copy.CopyAction);
        Assert.Null(_clipboard.Content);

        project.Copy.CancelCopyCommand.Execute(null);
        Assert.False(project.Copy.IsConfirmingCopy);
        Assert.Null(_clipboard.Content);

        await project.Copy.CopyDotEnvCommand.ExecuteAsync(null);
        await project.Copy.ConfirmCopyCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();

        Assert.True(_clipboard.ContentWasSetAsASecret);
        Assert.Contains($"DATABASE_URL={_prodValue}\n", _clipboard.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stage_that_cannot_be_copied_whole_copies_nothing_and_names_the_key_not_its_value()
    {
        var stripe = new EntryName("services", "Stripe");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(_session.Unlocked.SetFields(stripe, [new FieldWrite("DATABASE_URL", "second-copy")]));
        Assert.True(_session.Unlocked.AddTag(stripe, "env:acme-api"));
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var copy = Open(screen).Copy;

        await copy.CopyDotEnvCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();

        Assert.Null(_clipboard.Content);
        Assert.StartsWith("Nothing was copied:", screen.Error, StringComparison.Ordinal);
        Assert.Contains("DATABASE_URL", screen.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(_devValue, screen.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("second-copy", screen.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task References_and_the_run_command_are_copied_plainly_and_hold_no_value()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var copy = Open(screen).Copy;

        await copy.CopyReferencesCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();
        Assert.False(_clipboard.ContentWasSetAsASecret);
        Assert.Equal(copy.ReferenceLines, _clipboard.Content);
        Assert.Contains("DATABASE_URL=kp://acme-api/DATABASE_URL", _clipboard.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("kp://acme-api/dev/", _clipboard.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(_devValue, _clipboard.Content, StringComparison.Ordinal);
        Assert.False(_countdown.IsCounting);

        await copy.CopyRunCommandCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();
        Assert.False(_clipboard.ContentWasSetAsASecret);
        Assert.Equal(copy.RunCommand, _clipboard.Content);
    }

    /// <summary>A variable's Copy reference copies the line a run resolves to that variable's own field, with its ID, plainly, and never its value.</summary>
    [Fact]
    public async Task A_variables_Copy_reference_copies_the_reference_a_run_resolves_to_its_field_and_no_value()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "prod";
        var variable = project.Variables.Single(row => row.Key == "DATABASE_URL");

        await variable.CopyReferenceCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();

        // The first copy gives the project its record and saves it, so the reference carries the variable's ID.
        Assert.Equal(SavedRead.Current, _session.Unlocked!.ReadSaved(out _));
        var id = Core.Projects.ProjectRecords.IdsOf(_session.Unlocked, "acme-api", [variable.Source])["DATABASE_URL"];
        Assert.Equal($"kp://acme-api/prod/DATABASE_URL?id={id}", _clipboard.Content);
        Assert.False(_clipboard.ContentWasSetAsASecret);
        Assert.DoesNotContain(_prodValue, _clipboard.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(_devValue, _clipboard.Content, StringComparison.Ordinal);
        Assert.False(_countdown.IsCounting);

        Assert.True(EnvReferenceFile.TryParse(System.Text.Encoding.UTF8.GetBytes("DATABASE_URL=" + _clipboard.Content + "\n"), out var document));
        var resolved = EnvReferenceResolution.Resolve(_session.Unlocked!, document, _clock);
        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        var source = Assert.Single(resolved.Sources);
        Assert.Equal((variable.Source.Entry, variable.Source.Field), (source.Entry, source.Field));
    }

    [Fact]
    public void A_stage_with_no_variable_offers_neither_copy()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "staging";

        Assert.False(project.Copy.CopyDotEnvCommand.CanExecute(null));
        Assert.False(project.Copy.CopyReferencesCommand.CanExecute(null));
    }

    /// <summary>The stage's ⋯ menu, which holds the copies other than Copy as .env, opens under its button with their right edges together, as a Mac's button menus do, at any width and zoom.</summary>
    [Theory]
    [InlineData(1280, 100)]
    [InlineData(720, 100)]
    [InlineData(1280, 200)]
    public Task The_stage_menu_opens_under_its_button(double width, int percent) => HeadlessSession.On(() =>
    {
        Keypaste.Desktop.Platform.InterfaceZoom.Set(percent);

        try
        {
            using var shell = new Rendering.RenderedShell("keypaste-copy-menu-");
            shell.OpenProject();
            shell.Window.Width = width * Keypaste.Desktop.Platform.InterfaceZoom.Factor;
            Rendering.RenderedShell.Drain();
            var button = shell.Named<Avalonia.Controls.Button>("ProjectMore");
            var zoom = Keypaste.Desktop.Platform.InterfaceZoom.Factor;

            var (menu, _) = shell.OpenMenu("ProjectMore");
            var drawn = Rendering.Menus.Presenter(menu);
            var buttonCorner = button.PointToScreen(new Point(button.Bounds.Width, button.Bounds.Height));
            var menuTopLeft = drawn.PointToScreen(default);
            var menuRight = drawn.PointToScreen(new Point(drawn.Bounds.Width, 0));
            menu.Hide();

            Assert.InRange(menuRight.X - buttonCorner.X, -8 * zoom, 8 * zoom);
            Assert.InRange(menuTopLeft.Y - buttonCorner.Y, -4 * zoom, 16 * zoom);
        }
        finally
        {
            Keypaste.Desktop.Platform.InterfaceZoom.Set(100);
        }
    });

    private static EnvProjectViewModel Open(EnvSetsViewModel screen)
    {
        screen.OpenCommand.Press("acme-api");
        return screen.OpenProject!;
    }
}
