using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A value a run refuses says so in its row and above the list, and a link that gives no value is put right by Link, or by Restore while Trash holds its item.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class BrokenVariableTests
{
    private const string _value = "wqk-7Hd2-mZ";
    private const string _other = "tpv-9Lx4-bQ";
    private static readonly EntryName _sentry = new("services", "Sentry");
    private static readonly EntryName _backup = new("services", "Sentry EU");

    [Theory]
    [InlineData("deleted", "Missing: Sentry › DSN was deleted", true, "is missing")]
    [InlineData("deleted, by name", "Missing: Sentry › DSN was deleted", true, "is missing")]
    [InlineData("gone", "Missing: its item isn't in this vault", false, "is missing")]
    [InlineData("gone, by name", "Missing: Sentry › DSN isn't in this vault", false, "is missing")]
    [InlineData("field", "Missing: Sentry has no DSN", false, "is missing")]
    [InlineData("two of one name", "Its link names more than one item", false, "can't be used")]
    [InlineData("loop", "Its link leads back to itself", false, "can't be used")]
    [InlineData("by title", "keypaste doesn't follow this kind of link", false, "can't be used")]
    public Task A_link_that_gives_no_value_says_why_and_offers_what_puts_it_right(string cause, string words, bool restores, string counted) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-broken-words-", vault => Break(vault, cause));
        var project = shell.OpenProject();
        shell.Settle();
        var row = RowOf(shell, "SENTRY_DSN");
        shell.Hover(row);
        shell.Settle();

        var said = Assert.Single(Shown<TextBlock>(row), text => text.Name == "BrokenWords");
        Assert.Equal(words, AutomationProperties.GetName(said));
        Assert.Equal(words, string.Concat(((Grid)said.Parent!).Children.Cast<TextBlock>().Select(part => part.Text)));
        Assert.Contains("warn", said.Classes);
        Assert.Empty(Shown<RevealedValue>(row));
        Assert.Empty(Shown<RevealButton>(row));
        Assert.Equal(restores ? ["LinkVariable", "RestoreSource"] : ["LinkVariable"], Shown<Button>(row).Select(button => button.Name));
        Assert.Equal("Link SENTRY_DSN to a field", AutomationProperties.GetName(Shown<Button>(row)[0]));
        Assert.Equal($"1 value {counted}.|An agent's run stops before it starts.", Line(shell));
        Assert.StartsWith("SENTRY_DSN is ", Row(project, "SENTRY_DSN").Selected.Tip, StringComparison.Ordinal);
        Assert.EndsWith("). An agent's run refuses it.", Row(project, "SENTRY_DSN").Selected.Tip, StringComparison.Ordinal);
    });

    /// <summary>A variable not set is a choice and one two items hold is asked about, so neither is counted; without a refused value the label is Variables.</summary>
    [Fact]
    public Task Only_values_a_run_refuses_are_counted() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-broken-count-", vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
            ProjectVariables.Set(vault, "billing", "prod", "ONLY_PROD", "1");
            vault.AddEntry(new VaultEntry { GroupPath = _backup.GroupPath, Title = _backup.Title });
            Assert.True(vault.SetFields(_backup, [new FieldWrite("PORT", "81")]));
            Assert.True(vault.AddTag(_backup, "env:billing"));
        });
        var project = shell.OpenProject();
        shell.Settle();

        Assert.True(Row(project, "PORT").NeedsPick);
        Assert.True(Row(project, "ONLY_PROD").IsMissingHere);
        Assert.False(project.HasRefused);
        Assert.Null(Line(shell));
        Assert.Contains(Shown<TextBlock>(shell.Window), text => text.Classes.Contains("table-label") && text.Text == "Variables");
    });

    /// <summary>A value that is there but refused keeps its dots, its buttons and says why where its source stood; no Link is offered over a value of its own.</summary>
    [Theory]
    [InlineData("expired", "Expired")]
    [InlineData("placeholder", "Holds the KeePass placeholder {TOTP}, which keypaste does not fill in (services/Sentry)")]
    public Task A_refused_value_of_its_own_keeps_its_dots_and_says_why(string cause, string words) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-refused-own-", vault =>
        {
            Seed(vault);
            Assert.True(vault.AddTag(_sentry, "env:billing"));

            if (cause == "expired")
            {
                vault.SetExpiryUnchecked(_sentry, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
            }
            else
            {
                Assert.True(vault.SetFields(_sentry, [new FieldWrite("DSN", "{TOTP}")]));
            }
        });
        shell.OpenProject();
        shell.Settle();
        var row = RowOf(shell, "DSN");
        shell.Hover(row);
        shell.Settle();

        var source = Assert.Single(Shown<TextBlock>(row), text => text.Classes.Contains("value-source"));
        Assert.Equal(words, source.Text);
        Assert.Contains("warn", source.Classes);
        Assert.Single(Shown<RevealedValue>(row));
        Assert.DoesNotContain(Shown<Button>(row), button => button.Name == "LinkVariable");
        Assert.Equal("1 value can't be used.|An agent's run stops before it starts.", Line(shell));
    });

    /// <summary>The notice names the item as Trash does, which tells it from another deleted item of its name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Restore_puts_the_item_back_and_the_row_has_its_value_again(bool alike) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-restore-", vault =>
        {
            Break(vault, "deleted");

            if (alike)
            {
                var other = new EntryName("archive", "Sentry");
                vault.AddEntry(new VaultEntry { GroupPath = other.GroupPath, Title = other.Title, Username = "old@example.com" });
                vault.RemoveEntry(other);
            }
        });
        var named = shell.Session.Read(vault => TrashRow.Of(vault.ReadRecycled(), shell.Clock.GetUtcNow()).Single(row => row.OriginalGroupPath == "services").DisplayNameBesideFolder, null)!;
        Assert.Equal(alike, named != "Sentry");
        var project = shell.OpenProject();
        shell.Settle();
        var restore = Button(shell, "RestoreSource");
        Assert.True(restore.Focus());

        WindowInput.Enter(shell.Window);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        var row = Row(project, "SENTRY_DSN");
        Assert.False(row.IsBroken);
        Assert.Equal("Sentry › DSN", row.Source);
        Assert.Null(Line(shell));
        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Message == $"{named} is back in services.");
        Assert.Equal("SENTRY_DSN", FocusedKey(shell));
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(alike ? 1 : 0, reopened.ReadRecycled().Count);
        Assert.Equal(EnvOutcome.Resolved, EnvResolution.Resolve(reopened, "billing", "dev", shell.Clock).Outcome);
    });

    /// <summary>Link is worked by the keyboard alone: Return opens the picker with its search ready, and Return there takes the first match.</summary>
    [Fact]
    public Task Link_by_keyboard_links_the_field_picked_and_names_no_value() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-link-", vault => Break(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        Assert.True(Button(shell, "LinkVariable").Focus());

        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(project.Link.IsOpen);
        WindowInput.Type(Picker(shell), "sentry eu");
        shell.Settle();
        Assert.Equal(["services/Sentry EU › DSN"], project.Link.PickOptions.Select(pick => pick.Shown));
        Assert.DoesNotContain(Picker(shell).GetVisualDescendants().OfType<Control>(), control =>
            ControlAutomationPeer.CreatePeerForElement(control).GetName()?.Contains(_other, StringComparison.Ordinal) == true);
        WindowInput.Enter(Picker(shell));
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.False(project.Link.IsOpen);
        Assert.Equal("Sentry EU › DSN", Row(project, "SENTRY_DSN").Source);
        Assert.Null(Line(shell));
        Assert.Equal("SENTRY_DSN", FocusedKey(shell));
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(_other, EnvResolution.Resolve(reopened, "billing", "dev", shell.Clock).Variables.Single(variable => variable.Key == "SENTRY_DSN").Value);
    });

    [Fact]
    public Task Closing_the_picker_links_nothing_and_gives_link_the_keyboard_back() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-broken-cancel-", vault => Break(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        shell.Hover(RowOf(shell, "SENTRY_DSN"));
        shell.Tap(Button(shell, "LinkVariable"));
        shell.Settle();
        Assert.True(project.Link.IsOpen);

        WindowInput.Escape(Picker(shell));
        shell.Settle();

        Assert.False(project.Link.IsOpen);
        Assert.True(Row(project, "SENTRY_DSN").IsBroken);
        Assert.True(Button(shell, "LinkVariable").IsFocused);
    });

    [Theory]
    [InlineData("link")]
    [InlineData("restore")]
    public Task A_failed_save_changes_nothing_and_says_so(string change) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-fails-", vault => Break(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        var path = shell.Session.VaultPath!;
        var good = File.ReadAllBytes(path);
        File.WriteAllText(path, "not a vault");

        await Mend(project, change);
        shell.Settle();

        Assert.True(Row(project, "SENTRY_DSN").IsBroken);
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.DoesNotContain(shell.Shell.Toasts.Shown, shown => shown.Tone == ToastTone.Success);

        File.WriteAllBytes(path, good);
        Assert.Equal(WriteOutcome.Saved, (await shell.Session.WriteAsync(vault => vault.AddTag(_backup, "later"), added => added)).Outcome);
        AssertStillBroken(path);
    });

    [Theory]
    [InlineData("link", "SENTRY_DSN")]
    [InlineData("restore", "Sentry")]
    public Task A_change_waiting_at_a_lock_writes_nothing_and_is_named(string change, string named) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-lock-", vault => Break(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        var path = shell.Session.VaultPath!;
        List<string?> lost = [];
        shell.Session.NotSavedAtLock += (_, dropped) =>
        {
            lock (lost)
            {
                lost.Add(dropped.Item);
            }
        };
        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var saving = shell.Session.WriteAsync(vault => vault.AddTag(_backup, "first"), added => added);
        held.WaitUntilReached();
        var waiting = Mend(project, change);
        var locking = shell.Session.LockAsync(VaultLockReason.Manual);
        held.Release();
        await locking;
        await saving;
        await waiting;
        await shell.Session.LockFinished;

        Assert.Equal([named], lost);
        AssertStillBroken(path);
    });

    /// <summary>A value another device gave the variable after its row was drawn is never written over unseen.</summary>
    [Fact]
    public Task A_value_given_since_is_not_linked_over() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-since-", vault => Break(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        Row(project, "SENTRY_DSN").Broken!.Link.Execute(null);
        var pick = Assert.Single(project.Link.PickOptions, pick => pick.Item.Title == "Sentry EU");
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => { ProjectVariables.Set(vault, "billing", "dev", "SENTRY_DSN", _value); return true; }, changed => changed).Outcome);

        await project.Link.ChooseCommand.ExecuteAsync(pick);
        shell.Settle();

        Assert.False(Row(project, "SENTRY_DSN").HasSource);
        Assert.Equal("SENTRY_DSN changed since, so it wasn't linked. Check the list, then try again.", Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(_value, EnvResolution.List(reopened, "billing", "dev").Variables.Single(variable => variable.Key == "SENTRY_DSN").Value);
    });

    /// <summary>A link given a value of its own from the row's menu is a plain value at once, with nothing left of where it led.</summary>
    [Fact]
    public Task A_link_replaced_with_a_value_leads_nowhere_any_more() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-broken-replace-", vault => Break(vault, "deleted"));
        var project = shell.OpenProject();
        Row(project, "SENTRY_DSN").Variable!.ReplaceCommand.Execute(null);

        foreach (var character in _value)
        {
            project.ReplacementValue.Type(character);
        }

        await project.ConfirmReplaceCommand.ExecuteAsync(null);
        shell.Settle();

        var row = Row(project, "SENTRY_DSN");
        Assert.Equal((false, false, false), (row.IsBroken, row.HasSource, project.HasRefused));
        Assert.Single(Shown<RevealedValue>(RowOf(shell, "SENTRY_DSN")));
    });

    [Theory]
    [InlineData("link")]
    [InlineData("restore")]
    public Task Two_vaults_keep_apart(string change) => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        foreach (var session in (AppVaultSession[])[shell.Session, acme.Session])
        {
            Assert.Equal(WriteOutcome.Saved, session.Write(vault => { Break(vault, "deleted"); return true; }, changed => changed).Outcome);
        }

        var project = shell.OpenProject();
        await Mend(project, change);
        shell.Settle();

        Assert.False(Row(project, "SENTRY_DSN").IsBroken);
        Assert.Equal(EnvOutcome.Resolved, acme.Session.Read(vault => EnvResolution.Resolve(vault, "billing", "dev", shell.Clock).Outcome, default));
        AssertStillBroken(shell.Session.VaultPath!);
    }, withProjects: false);

    private static Task Mend(EnvProjectViewModel project, string change)
    {
        var broken = Row(project, "SENTRY_DSN").Broken!;

        if (change == "restore")
        {
            return broken.Restore!.ExecuteAsync(null);
        }

        broken.Link.Execute(null);
        return project.Link.ChooseCommand.ExecuteAsync(Assert.Single(project.Link.PickOptions, pick => pick.Item.Title == "Sentry EU"));
    }

    private static void AssertStillBroken(string path)
    {
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal("Sentry", Assert.Single(reopened.ReadRecycled()).Title);
        var problem = Assert.Single(EnvResolution.Resolve(reopened, "billing", "dev", TimeProvider.System).Problems);
        Assert.Equal(("SENTRY_DSN", EnvProblemKind.Reference), (problem.Key, problem.Kind));
    }

    private static EnvKeyRow Row(EnvProjectViewModel project, string key) => project.Rows.Single(row => row.Key == key);

    private static FieldRow RowOf(RenderedShell shell, string key) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row is { IsEffectivelyVisible: true, DataContext: EnvKeyRow found } && found.Key == key);

    private static List<T> Shown<T>(Avalonia.Visual within)
        where T : Control => [.. within.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible)];

    private static Button Button(RenderedShell shell, string name) => Shown<Button>(shell.Window).Single(button => button.Name == name);

    /// <summary>The line above the list, its two parts joined by a bar, or null while it isn't shown.</summary>
    private static string? Line(RenderedShell shell) =>
        Shown<WrapPanel>(shell.Window).SingleOrDefault(panel => panel.Name == "RefusedValues") is { } line ? string.Join('|', Shown<TextBlock>(line).Select(text => text.Text)) : null;

    private static TopLevel Picker(RenderedShell shell) =>
        TopLevel.GetTopLevel(shell.Window.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "LinkPicker").Child)!;

    private static string? FocusedKey(RenderedShell shell) =>
        ((shell.Window.FocusManager?.GetFocusedElement() as Control)?.FindAncestorOfType<FieldRow>()?.DataContext as EnvKeyRow)?.Key;

    private static void Seed(Vault vault)
    {
        foreach (var (name, value) in ((EntryName, string)[])[(_sentry, _value), (_backup, _other)])
        {
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("DSN", value)]));
        }
    }

    private static void Break(Vault vault, string cause)
    {
        Seed(vault);
        var linked = _sentry with { Uuid = vault.EntryUuid(_sentry) };
        var byUuid = FieldReferences.To(linked, "DSN");
        ProjectVariables.Set(vault, "billing", "dev", "SENTRY_DSN", cause switch
        {
            "deleted, by name" or "gone, by name" or "two of one name" => "kp:///services/Sentry#DSN",
            "loop" => FieldReferences.To(linked, "AGAIN"),
            "by title" => "{REF:P@T:Sentry}",
            _ => byUuid,
        });

        switch (cause)
        {
            case "field":
                Assert.True(vault.RemoveField(_sentry, "DSN"));
                break;
            case "two of one name":
                vault.AddEntry(new VaultEntry { GroupPath = _sentry.GroupPath, Title = _sentry.Title });
                break;
            case "loop":
                Assert.True(vault.SetFields(_sentry, [new FieldWrite("AGAIN", FieldReferences.To(linked, "AGAIN"))]));
                break;
            case "by title":
                break;
            default:
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_sentry));

                if (cause.StartsWith("gone", StringComparison.Ordinal))
                {
                    Assert.Equal(1, vault.EmptyRecycleBin());
                }

                break;
        }
    }
}
