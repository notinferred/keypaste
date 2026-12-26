using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>
/// Copy as .env in an environment's menu: its values leave only through the clipboard that clears itself and carries the
/// secret markers, a protected environment's only once the person confirms.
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
    public async Task Copy_as_dotenv_puts_the_environment_on_the_clipboard_as_a_secret_and_takes_it_back()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var copy = Open(screen).Copy;

        await copy.CopyAsync("dev");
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

    /// <summary>A copy holds what the vault holds, so while the table shows something else in that environment the notice says the copy leaves it out.</summary>
    [Fact]
    public async Task The_notice_says_when_unsaved_changes_are_left_out()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.Null(await NoteAsync("dev"));

        project.Table.Type("DATABASE_URL", "dev", "typed-only");
        Assert.Equal(Strings.SavedValuesOnly, await NoteAsync("dev"));
        Assert.Contains($"DATABASE_URL={_devValue}\n", _clipboard.Content, StringComparison.Ordinal);
        Assert.Null(await NoteAsync("prod"));

        _clock.Advance(TimeSpan.FromMinutes(5));
        await _countdown.SettledAsync();
        project.Table.Discard();
        Assert.Null(await NoteAsync("dev"));

        project.Table.RemoveKey(project.Table.Find("REDIS_URL"));
        Assert.Equal(Strings.SavedValuesOnly, await NoteAsync("dev"));
        Assert.Null(await NoteAsync("prod"));

        project.Table.Discard();
        project.Table.AddKey("NEW_KEY");
        project.Table.NewKey!.ValueFor("prod").TypeOver("typed-only");
        Assert.Null(await NoteAsync("dev"));
        Assert.Equal(Strings.SavedValuesOnly, await NoteAsync("prod"));

        await _countdown.CopyAsync("another", "Password");
        Assert.Null(_countdown.Details);

        async Task<string?> NoteAsync(string environment)
        {
            await project.Copy.CopyAsync(environment);

            if (project.Copy.IsConfirmingCopy)
            {
                await project.Copy.ConfirmCopyCommand.ExecuteAsync(null);
            }

            await _countdown.SettledAsync();
            Assert.True(_countdown.IsCounting);
            return _countdown.Details;
        }
    }

    [Fact]
    public async Task A_protected_environment_asks_first_and_Cancel_copies_nothing()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        await project.Copy.CopyAsync("prod");
        await _countdown.SettledAsync();

        Assert.True(project.Copy.IsConfirmingCopy);
        Assert.Equal("Copy prod’s value?", project.Copy.CopyQuestion);
        Assert.Equal("prod is protected; the clipboard clears shortly.", project.Copy.CopyNote);
        Assert.Equal("Copy value", project.Copy.CopyAction);
        Assert.Null(_clipboard.Content);

        project.Copy.CancelCopyCommand.Execute(null);
        Assert.False(project.Copy.IsConfirmingCopy);
        Assert.Null(_clipboard.Content);

        await project.Copy.CopyAsync("prod");
        await project.Copy.ConfirmCopyCommand.ExecuteAsync(null);
        await _countdown.SettledAsync();

        Assert.True(_clipboard.ContentWasSetAsASecret);
        Assert.Contains($"DATABASE_URL={_prodValue}\n", _clipboard.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_environment_that_cannot_be_copied_whole_copies_nothing_and_names_the_key_not_its_value()
    {
        var stripe = new EntryName("services", "Stripe");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(_session.Unlocked.SetFields(stripe, [new FieldWrite("DATABASE_URL", "second-copy")]));
        Assert.True(_session.Unlocked.AddTag(stripe, "env:acme-api"));
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var copy = Open(screen).Copy;

        await copy.CopyAsync("dev");
        await _countdown.SettledAsync();

        Assert.Null(_clipboard.Content);
        Assert.StartsWith("Nothing was copied:", screen.Error, StringComparison.Ordinal);
        Assert.Contains("DATABASE_URL", screen.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(_devValue, screen.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("second-copy", screen.Error, StringComparison.Ordinal);
    }

    private static EnvProjectViewModel Open(EnvSetsViewModel screen)
    {
        screen.OpenCommand.Press("acme-api");
        return screen.OpenProject!;
    }
}
