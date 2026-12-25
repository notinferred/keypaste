using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// Everything a process on the accessibility bus, or a reader of a control's own state, can get
/// back from it.
/// </summary>
/// <remarks>
/// <para>
/// Shared because a masked field publishing only its length is a claim about every field a secret
/// reaches, and every suite that checks one sweeps it through here. A second copy of this sweep would be
/// a second thing to weaken, and the differentials it backs would go on passing against it.
/// </para>
/// <para>
/// <b>It is proved by the tests that require it to fail.</b> Those live beside the master-password
/// tests, where the controls that leak on purpose already are.
/// </para>
/// </remarks>
internal static class AutomationSurface
{
    /// <summary>Fails if anything the sweep reaches contains <paramref name="secret"/>.</summary>
    internal static void AssertNothingExposes(Control control, string secret)
    {
        foreach (var (source, text) in Of(control))
        {
            if (text.Contains(secret, StringComparison.Ordinal))
            {
                Assert.Fail($"{source} exposes the fixture password");
            }
        }
    }

    /// <summary>Fails if anything the sweep reaches contains any <paramref name="length"/> characters of <paramref name="secret"/> in a row; a shorter secret is looked for whole.</summary>
    internal static void AssertNoPartExposes(Control control, string secret, int length)
    {
        var runs = secret.Length <= length ? [secret] : Enumerable.Range(0, secret.Length - length + 1).Select(start => secret.Substring(start, length)).ToList();

        foreach (var (source, text) in Of(control))
        {
            if (runs.Exists(run => text.Contains(run, StringComparison.Ordinal)))
            {
                Assert.Fail($"{source} gives assistive technology part of a secret");
            }
        }
    }

    /// <summary>
    /// The field is announced by what it is for: a non-empty name its view sets as a literal, which
    /// <see cref="Views.Shell.InteractionRulesTests"/> holds every view to, so the name cannot move with what is typed.
    /// </summary>
    internal static void AssertNamedByPurpose(MaskedInput field)
    {
        var name = ControlAutomationPeer.CreatePeerForElement(field).GetName();

        Assert.False(string.IsNullOrWhiteSpace(name), $"{field.Name} has no accessible name");
        Assert.Equal(AutomationProperties.GetName(field), name);
    }

    /// <summary>
    /// The sweep leaving out the reveal toggles, whose words change with the reveal on purpose: everything else
    /// must read the same whether or not a value is drawn. <see cref="AssertNothingExposes"/> still sweeps the toggles.
    /// </summary>
    internal static List<(string Source, string Text)> OutsideTheToggles(Control control) => Of(control, skipToggles: true);

    /// <summary>
    /// Peer by peer down the tree, then every attached automation property and every registered
    /// styled property on every element in it.
    /// </summary>
    internal static List<(string Source, string Text)> Of(Control control) => Of(control, skipToggles: false);

    private static List<(string Source, string Text)> Of(Control control, bool skipToggles)
    {
        var found = new List<(string Source, string Text)>();

        Walk(ControlAutomationPeer.CreatePeerForElement(control), found, skipToggles);

        foreach (var element in Descendants(control).Where(element => !skipToggles || !IsToggle(element)))
        {
            var what = element.GetType().Name;

            Add(found, $"AutomationProperties.Name on {what}", AutomationProperties.GetName(element));
            Add(found, $"AutomationProperties.HelpText on {what}", AutomationProperties.GetHelpText(element));
            Add(found, $"AutomationProperties.ItemStatus on {what}", AutomationProperties.GetItemStatus(element));
            Add(found, $"AutomationProperties.ItemType on {what}", AutomationProperties.GetItemType(element));
            Add(found, $"AutomationProperties.AutomationId on {what}", AutomationProperties.GetAutomationId(element));
            Add(found, $"AutomationProperties.AcceleratorKey on {what}", AutomationProperties.GetAcceleratorKey(element));
            Add(found, $"AutomationProperties.AccessKey on {what}", AutomationProperties.GetAccessKey(element));

            foreach (var property in AvaloniaPropertyRegistry.Instance.GetRegistered(element))
            {
                Add(found, $"the {property.Name} styled property on {what}", element.GetValue(property)?.ToString());
            }
        }

        return found;
    }

    private static IEnumerable<Control> Descendants(Control control) =>
        new[] { control }.Concat(control.GetVisualDescendants().OfType<Control>());

    private static bool IsToggle(Control element) =>
        element is RevealButton || element.GetVisualAncestors().OfType<RevealButton>().Any();

    private static void Walk(AutomationPeer peer, List<(string Source, string Text)> found, bool skipToggles)
    {
        if (skipToggles && peer is ControlAutomationPeer { Owner: RevealButton })
        {
            return;
        }

        var what = peer.GetType().Name;

        Add(found, $"{what}.GetName", peer.GetName());
        Add(found, $"{what}.GetHelpText", peer.GetHelpText());
        Add(found, $"{what}.GetPlaceholderText", peer.GetPlaceholderText());
        Add(found, $"{what}.GetItemStatus", peer.GetItemStatus());
        Add(found, $"{what}.GetItemType", peer.GetItemType());
        Add(found, $"{what}.GetAutomationId", peer.GetAutomationId());
        Add(found, $"{what}.GetClassName", peer.GetClassName());
        Add(found, $"{what}.GetLocalizedControlType", peer.GetLocalizedControlType());
        Add(found, $"{what}.GetAcceleratorKey", peer.GetAcceleratorKey());
        Add(found, $"{what}.GetAccessKey", peer.GetAccessKey());
        Add(found, "IValueProvider.Value", peer.GetProvider<IValueProvider>()?.Value);

        foreach (var child in peer.GetChildren())
        {
            Walk(child, found, skipToggles);
        }
    }

    private static void Add(List<(string Source, string Text)> found, string source, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            found.Add((source, text));
        }
    }
}
