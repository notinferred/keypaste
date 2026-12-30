using System.Text.RegularExpressions;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The acts the installed-app exercise drives from outside the process, found by accessible
/// name and done through the automation tree UI Automation and AT-SPI read, never by calling a command.
/// </summary>
/// <remarks>
/// Each find takes the first visible element with that name and control type in tree order, as
/// <c>drive-desktop-windows.ps1</c> and <c>drive-desktop-linux.py</c> do.
/// </remarks>
[Trait("Level", "UI")]
public sealed partial class AccessibleDriveTests
{
    /// <summary>A card the acts wait for is found by its whole title, so a title the app no longer gives a card is a wait that always times out.</summary>
    [Fact]
    public void Every_card_the_acts_wait_for_is_titled_as_a_card_window_declares()
    {
        var root = RepoRoot();
        var declared = Directory.GetFiles(Path.Combine(root, "src", "Keypaste.Desktop", "Views"), "*.axaml", SearchOption.AllDirectories)
            .SelectMany(view => DeclaredCardTitle().Matches(File.ReadAllText(view)).Select(title => title.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var awaited = AwaitedCardTitle().Matches(File.ReadAllText(Path.Combine(root, "scripts", "exercise-desktop-acts.sh")))
            .Select(title => title.Groups[2].Value)
            .ToList();

        Assert.NotEmpty(awaited);
        Assert.All(awaited, title => Assert.Contains(title, declared));
    }

    [GeneratedRegex("""\bTitle="(keypaste: [^"]*)""")]
    private static partial Regex DeclaredCardTitle();

    [GeneratedRegex("""^readonly \w+=(["'])(keypaste: .*?)\1$""", RegexOptions.Multiline)]
    private static partial Regex AwaitedCardTitle();

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "keypaste.app.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("the repository is not above the tests");
    }

    [Fact]
    public Task An_entry_is_edited_a_variable_pasted_and_the_vault_locked_by_name() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-drive-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Select(shell, "github");

        // A field edits in place: its row takes the keyboard by name, ⌘E (Ctrl+E elsewhere) edits it, its editor takes the value by name and Return keeps it.
        RowOf(shell, "Username").SetFocus();
        Press(shell, PhysicalKey.E, CommandKey());
        After(shell, "Username").SetValue("edited-by-name");
        Press(shell, PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();

        Assert.Equal("edited-by-name", shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Username);

        Select(shell, "Projects");
        Select(shell, "billing");

        // New key opens its row by name; its Name takes its value by name; a value publishes none, so it takes keystrokes as a screen reader's user types them, and Return adds the key.
        Named<IInvokeProvider>(shell, "New key", AutomationControlType.Button).Invoke();
        shell.Settle();
        Named<IValueProvider>(shell, "Name of the new key", AutomationControlType.Edit).SetValue("APP_ADDED");
        Find(shell, "Value of APP_ADDED", AutomationControlType.Custom).SetFocus();
        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "added-by-keys");
        Press(shell, PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Named<IInvokeProvider>(shell, "Save", AutomationControlType.Button).Invoke();
        shell.Settle();

        Assert.Contains(EnvResolution.List(shell.Session.Unlocked!, "billing", "dev").Variables, variable => variable.Key == "APP_ADDED");

        Named<IInvokeProvider>(shell, "Lock now", AutomationControlType.Button).Invoke();
        shell.UntilLocked();
    });

    [Fact]
    public Task No_control_on_the_main_screens_is_announced_by_its_type() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-names-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        AssertNamedByText(shell, "Items");

        foreach (var button in new[] { "EntryMenu", "NewButton" })
        {
            var (menu, drawn) = shell.OpenMenu(button);
            AssertNamedByText(drawn, "Items' menus");
            menu.Hide();
        }

        foreach (var kind in new[] { DestinationKind.AgentActivity, DestinationKind.Trash, DestinationKind.Settings, DestinationKind.Log, DestinationKind.Sharing, DestinationKind.Diagnostics })
        {
            shell.Shell.Current = Destinations.Of(kind);
            AssertNamedByText(shell, kind.ToString());
        }

        shell.Shell.OpenProjectCommand.Press("billing");
        AssertNamedByText(shell, "a project");

        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        project.Table.AddKey(null);
        AssertNamedByText(shell, "a project's new key");
        project.Table.CancelNewKey();
        project.ShowPage(ProjectPage.Here);
        AssertNamedByText(shell, "a project on this computer");
        project.ShowPage(ProjectPage.Agents);
        AssertNamedByText(shell, "what agents can read of a project");

        shell.PressLock();
        AssertNamedByText(shell, "the lock screen");
    });

    /// <summary>
    /// Fails on a name a reader would say that is a type rather than words: a control whose content is
    /// an icon and text, or a row whose content is a record, is otherwise announced by its type's name.
    /// </summary>
    private static void AssertNamedByText(RenderedShell shell, string where) => AssertNamedByText(shell.Window, where);

    private static void AssertNamedByText(TopLevel root, string where)
    {
        RenderedShell.Drain();
        var window = ControlAutomationPeer.CreatePeerForElement(root);
        var types = Visible(window)
            .Select(peer => peer.GetName() ?? string.Empty)
            .Where(name => name.StartsWith("Avalonia.", StringComparison.Ordinal)
                || name.StartsWith("Keypaste.", StringComparison.Ordinal)
                || name.Contains(" { ", StringComparison.Ordinal))
            .ToList();

        Assert.True(types.Count == 0, $"on {where}, controls are announced as {string.Join(", ", types)}");
    }

    private static IEnumerable<AutomationPeer> Visible(AutomationPeer peer)
    {
        foreach (var child in peer.GetChildren())
        {
            if (child is ControlAutomationPeer { Owner.IsEffectivelyVisible: true })
            {
                yield return child;

                foreach (var descendant in Visible(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static AutomationPeer Find(RenderedShell shell, string name, AutomationControlType type)
    {
        RenderedShell.Drain();
        var window = ControlAutomationPeer.CreatePeerForElement(shell.Window);
        var peer = Visible(window).FirstOrDefault(peer => peer.GetName() == name && peer.GetAutomationControlType() == type);
        return peer ?? throw new Xunit.Sdk.XunitException($"nothing visible is a {type} named '{name}'");
    }

    private static T Named<T>(RenderedShell shell, string name, AutomationControlType type)
        where T : class =>
        Find(shell, name, type) as T ?? throw new Xunit.Sdk.XunitException($"the {type} named '{name}' is not {typeof(T).Name}");

    /// <summary>A list item holding the text, selected as the drivers do.</summary>
    private static void Select(RenderedShell shell, string text)
    {
        var peer = Find(shell, text, AutomationControlType.Text);

        while (peer is not null && peer.GetAutomationControlType() != AutomationControlType.ListItem)
        {
            peer = peer.GetParent();
        }

        Assert.NotNull(peer);
        Assert.IsAssignableFrom<ISelectionItemProvider>(peer).Select();
        RenderedShell.Drain();
    }

    private static IEnumerable<AutomationPeer> Subtree(AutomationPeer peer) => [peer, .. peer.GetChildren().SelectMany(Subtree)];

    /// <summary>
    /// The first field after the label in reading order: among what follows the label, or the line holding it, such as a row's label beside
    /// its agent mark, within the label's row.
    /// </summary>
    private static IValueProvider After(RenderedShell shell, string label)
    {
        RenderedShell.Drain();
        var text = Find(shell, label, AutomationControlType.Text);

        for (var node = text; node.GetParent() is { } parent; node = parent)
        {
            var siblings = parent.GetChildren();
            var field = siblings.Skip(siblings.ToList().IndexOf(node) + 1)
                .SelectMany(Subtree)
                .FirstOrDefault(peer => peer.GetAutomationControlType() == AutomationControlType.Edit);

            if (field is IValueProvider value)
            {
                return value;
            }

            if (parent.IsKeyboardFocusable())
            {
                throw new Xunit.Sdk.XunitException($"no field after '{label}' in its row");
            }
        }

        throw new Xunit.Sdk.XunitException($"'{label}' is in no row that takes the keyboard, so what follows it is no field of its own");
    }

    /// <summary>The row a field's label names: the nearest element around the label that takes the keyboard, as a screen reader's user tabs to it.</summary>
    private static AutomationPeer RowOf(RenderedShell shell, string label)
    {
        var peer = Find(shell, label, AutomationControlType.Text).GetParent();

        while (peer is not null && !peer.IsKeyboardFocusable())
        {
            peer = peer.GetParent();
        }

        return peer ?? throw new Xunit.Sdk.XunitException($"no row around '{label}' takes the keyboard");
    }

    private static RawInputModifiers CommandKey() =>
        Avalonia.Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }
}
