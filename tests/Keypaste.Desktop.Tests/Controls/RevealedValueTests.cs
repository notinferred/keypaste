using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// The masked value cell: dots at rest, characters while revealed, and nothing to the accessibility bus.
/// </summary>
/// <remarks>
/// <para>
/// The sibling of <c>UnlockFocusTests.The_control_shows_dots_and_never_the_characters</c>, and a
/// harder claim than that one. <c>MaskedInput</c> can say it holds no password at all; this control
/// exists to draw one. What it claims instead is that the value is there only while it is revealed,
/// and that no automation path returns it, both of which are asserted below rather than asserted in
/// a comment.
/// </para>
/// <para>
/// <b>The automation assertions are made while the value is on screen.</b> Checking a peer at rest
/// is the vacuous version: every implementation passes it, including one whose peer returns the
/// value the moment there is a value to return.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class RevealedValueTests
{
    internal const string Value = "SENTINEL-ENV-VALUE-7d5e08";

    [Fact]
    public Task At_rest_it_shows_dots_and_never_the_characters() => HeadlessSession.On(() =>
    {
        var cell = New(out _);

        Assert.Equal(new string('•', RevealedValue.MaskDots), cell.Rendered);
        Assert.DoesNotContain(Value, cell.Rendered, StringComparison.Ordinal);
        Assert.False(cell.IsRevealed);
    });

    /// <summary>A row being built or taken away can be measured while it has no styles.</summary>
    [Fact]
    public Task It_can_be_measured_before_a_style_gives_it_a_size() => HeadlessSession.On(() =>
    {
        var cell = new RevealedValue { MaskedLength = Value.Length };

        cell.Measure(Size.Infinity);

        Assert.True(cell.DesiredSize is { Width: > 0, Height: > 0 });
    });

    [Fact]
    public Task While_revealed_it_shows_the_value() => HeadlessSession.On(() =>
    {
        var cell = New(out _);

        cell.BeginReveal();

        Assert.True(cell.IsRevealed);
        Assert.Equal(Value, cell.Rendered);
        cell.EndReveal();
    });

    /// <summary>A value whose face hugs it needs room for the face too: with less it is cut with an ellipsis and a tooltip, never by the face alone.</summary>
    [Fact]
    public Task A_hugged_value_says_it_is_cut_as_soon_as_its_face_would_cover_a_letter() => HeadlessSession.On(() =>
    {
        var cell = New(out _);
        cell.HugsShownValue = true;
        cell.FontSize = 14;
        cell.BeginReveal();
        cell.Measure(Size.Infinity);
        var room = cell.DesiredSize.Inflate(new Thickness(6, 0));

        cell.Arrange(new Rect(room));
        Assert.False(cell.IsCut);
        cell.Arrange(new Rect(room.WithWidth(room.Width - 6)));
        Assert.True(cell.IsCut, "the last letter was covered and nothing said so");
        cell.EndReveal();
    });

    [Fact]
    public Task Hiding_takes_it_away_again() => HeadlessSession.On(() =>
    {
        var cell = New(out var source);

        cell.BeginReveal();
        cell.EndReveal();

        Assert.False(cell.IsRevealed);
        Assert.Equal(new string('•', RevealedValue.MaskDots), cell.Rendered);
        Assert.Equal(1, source.ConcealCount);
    });

    /// <summary>
    /// Leaving the visual tree hides the value, which is what a lock does.
    /// </summary>
    /// <remarks>
    /// <c>ShellViewModel</c> replaces its content rather than hiding it, so a cell showing a value
    /// when the vault locks is detached rather than released. Without this the last thing drawn
    /// would be a secret, on a control nobody can reach any more.
    /// </remarks>
    [Fact]
    public Task Leaving_the_visual_tree_hides_it() => HeadlessSession.On(() =>
    {
        var cell = New(out var source);
        var host = new ContentControl { Content = cell };
        var window = new Window { Content = host };
        window.Show();

        cell.BeginReveal();
        Assert.True(cell.IsRevealed);

        host.Content = null;

        Assert.False(cell.IsRevealed);
        Assert.Equal(1, source.ConcealCount);

        window.Close();
    });

    /// <summary>
    /// A reveal that could not read a value gives the reveal slot straight back.
    /// </summary>
    /// <remarks>
    /// The locked-vault case. No later click may come, so a reveal that skipped
    /// <see cref="IRevealSource.Conceal"/> would leave the view model's single slot held by a row
    /// showing dots.
    /// </remarks>
    [Fact]
    public Task A_reveal_that_read_nothing_still_ends_cleanly() => HeadlessSession.On(() =>
    {
        var cell = New(out var source);
        source.Value = null;

        cell.BeginReveal();

        Assert.False(cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
        Assert.Equal(1, source.ConcealCount);
    });

    [Fact]
    public Task A_shown_value_is_read_again_when_its_row_says_it_moved_on_and_not_once_hidden() => HeadlessSession.On(() =>
    {
        const string next = "SENTINEL-NEXT-VALUE-3a1f";
        var cell = New(out var source);

        source.RaiseChanged();
        Assert.Equal(0, source.RevealCount);

        cell.BeginReveal();
        source.Value = next;
        source.RaiseChanged();

        Assert.Equal(2, source.RevealCount);
        Assert.Equal(next, cell.Rendered);

        cell.EndReveal();
        source.RaiseChanged();

        Assert.Equal(2, source.RevealCount);
        Assert.False(cell.IsRevealed);
    });

    [Fact]
    public Task A_row_that_can_no_longer_be_read_hides_the_value() => HeadlessSession.On(() =>
    {
        var cell = New(out var source);
        cell.BeginReveal();

        source.Value = null;
        source.RaiseChanged();

        Assert.False(cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
    });

    [Fact]
    public Task Revealing_twice_asks_the_row_once() => HeadlessSession.On(() =>
    {
        var cell = New(out var source);

        cell.BeginReveal();
        cell.BeginReveal();

        Assert.Equal(1, source.RevealCount);
        cell.EndReveal();
    });

    /// <summary>
    /// No accessibility path returns the value, while the value is on screen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// T-22 was written about <c>IValueProvider</c>, which is only half the surface. Avalonia 12.1.0
    /// ships <c>TextBlockAutomationPeer</c>, whose name comes from the control's text — so a
    /// <c>TextBlock</c> publishes a secret over AT-SPI as the automation <em>name</em>, a different
    /// property on the same bus. Both halves are checked here, and the peer type is checked too, so
    /// swapping in a TextBlock for convenience fails rather than quietly re-opening the hole.
    /// </para>
    /// </remarks>
    [Fact]
    public Task No_automation_property_carries_the_value_while_it_is_shown() => HeadlessSession.On(() =>
    {
        var cell = New(out _);
        cell.BeginReveal();
        Assert.Equal(Value, cell.Rendered);

        // The factory Avalonia itself uses, so this asks for the peer the accessibility bus would
        // get rather than for one the test built.
        var peer = ControlAutomationPeer.CreatePeerForElement(cell);

        Assert.IsType<NoneAutomationPeer>(peer);
        Assert.Null(peer.GetProvider<Avalonia.Automation.Provider.IValueProvider>());

        foreach (var text in new[]
        {
            peer.GetName(),
            peer.GetHelpText(),
            peer.GetItemStatus(),
            peer.GetLocalizedControlType(),
            peer.GetAutomationId(),
        })
        {
            Assert.DoesNotContain(Value, text ?? string.Empty, StringComparison.Ordinal);
        }

        cell.EndReveal();
    });

    /// <summary>
    /// The attached automation name is empty, which a one-line XAML mistake would fill.
    /// </summary>
    /// <remarks>
    /// <c>AutomationProperties.Name="{Binding Value}"</c> in a template compiles, renders
    /// identically, publishes the secret, and is invisible in review. This is the only thing that
    /// would catch it.
    /// </remarks>
    [Fact]
    public Task The_attached_automation_name_is_not_set() => HeadlessSession.On(() =>
    {
        var cell = New(out _);
        cell.BeginReveal();

        Assert.Null(AutomationProperties.GetName(cell));
        Assert.Null(AutomationProperties.GetHelpText(cell));
        cell.EndReveal();
    });

    /// <summary>
    /// The value is in no styled property, so nothing can bind to it or read it back.
    /// </summary>
    [Fact]
    public Task The_value_is_in_no_styled_property() => HeadlessSession.On(() =>
    {
        var cell = New(out _);
        cell.BeginReveal();

        foreach (var property in AvaloniaPropertyRegistry.Instance.GetRegistered(cell))
        {
            Assert.DoesNotContain(
                Value,
                cell.GetValue(property)?.ToString() ?? string.Empty,
                StringComparison.Ordinal);
        }

        cell.EndReveal();
    });

    [Fact]
    public Task Hiding_what_is_shown_from_outside_hides_it_and_is_safe_with_nothing_shown() => HeadlessSession.On(() =>
    {
        RevealedValue.HideShown();
        var cell = New(out _);
        cell.BeginReveal();

        RevealedValue.HideShown();

        Assert.False(cell.IsRevealed);
    });

    private static RevealedValue New(out FakeRevealSource source)
    {
        source = new FakeRevealSource { Value = Value };
        return new RevealedValue { Source = source, MaskedLength = Value.Length };
    }

    private sealed class FakeRevealSource : IRevealSource
    {
        internal string? Value { get; set; }

        internal int RevealCount { get; private set; }

        internal int ConcealCount { get; private set; }

        public event EventHandler? Changed;

        public int MaskedLength => Value?.Length ?? 0;

        public string? Reveal()
        {
            RevealCount++;
            return Value;
        }

        public void Conceal() => ConcealCount++;

        internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
