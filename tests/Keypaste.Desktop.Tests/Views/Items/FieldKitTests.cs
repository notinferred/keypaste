using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Every field is one kit that never moves (DESIGN Information 4, Interaction 9, 18 and 19): a value starts at one x after its label and its row
/// keeps its height whether it is at rest, pointed at, revealed, just copied or being edited, since the icons have a slot of their own at the row's
/// end, a shown value starts where its mask did, and an edited value is typed in the cell it is read in.
/// </summary>
[Trait("Level", "UI")]
public sealed class FieldKitTests
{
    private static readonly RawInputModifiers _command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private const string _long = "Kp-9f3!a_long-secret-that-runs-on-past-the-cell-x7Q#2m-and-further-still";

    private static (RenderedShell Shell, EntriesViewModel Entries) OnGithub(string? password = null)
    {
        var shell = new RenderedShell(
            "keypaste-field-kit-",
            seed: password is null ? null : vault => vault.UpdateEntry(new VaultEntry { Title = "github", Username = "me", Password = password, Url = "https://github.com/login" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        return (shell, entries);
    }

    private static Rect At(RenderedShell shell, Visual control)
    {
        var origin = control.TranslatePoint(default, shell.Window)!.Value;
        return new Rect(origin, control.Bounds.Size);
    }

    private static FieldRow RowOf(RenderedShell shell, string label) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == label && row.IsEffectivelyVisible);

    private static Border CellOf(FieldRow row) =>
        row.GetVisualDescendants().OfType<Border>().First(border => border.Name == "Cell" && border.IsEffectivelyVisible);

    /// <summary>Where the row's value starts and how tall the row is.</summary>
    private static (double Left, double Height) Measure(RenderedShell shell, string label)
    {
        RenderedShell.Drain();
        var row = RowOf(shell, label);
        return (At(shell, CellOf(row)).Left, row.Bounds.Height);
    }

    private static void Settle(RenderedShell shell)
    {
        RenderedShell.Drain();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        RenderedShell.Drain();
    }

    public static TheoryData<string> Fields => new() { "Password", "API_TOKEN", "Username" };

    [Theory]
    [MemberData(nameof(Fields))]
    public Task A_value_starts_at_one_place_and_its_row_keeps_its_height_at_rest_hovered_revealed_copied_and_edited(string label) => HeadlessSession.On(() =>
    {
        var (shell, entries) = OnGithub("Kp-9f3!a_secret");
        using var _ = shell;
        var rest = Measure(shell, label);
        Settle(shell);

        var row = RowOf(shell, label);
        shell.Hover(row);
        Settle(shell);
        Assert.Equal(rest, Measure(shell, label));

        var value = row.GetVisualDescendants().OfType<CopyableValue>().Single();

        if (value.Masked)
        {
            shell.Tap(value.RevealToggle);
            Settle(shell);
            Assert.True(row.GetVisualDescendants().OfType<RevealedValue>().Single().IsRevealed, $"{label}'s eye showed nothing");
            Assert.Equal(rest, Measure(shell, label));
        }

        shell.Tap(value.CopyButton);
        Settle(shell);
        Assert.True(value.ShowsCheck, $"{label}'s copy icon did not turn into a check");
        Assert.Equal(rest, Measure(shell, label));

        // In Edit the row turns into its editor, in place.
        entries.Detail!.EditCommand.Press();
        Settle(shell);
        Assert.True(entries.Detail.IsEditing, $"{label} did not start an edit");
        var edited = label == "API_TOKEN"
            ? shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(candidate => candidate.IsEffectivelyVisible && candidate.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" })
            : RowOf(shell, label);
        Assert.Equal(rest.Left, At(shell, CellOf(edited)).Left, 0.5);

        // Beside its type, a secret has less room than where it is read and may take another line.
        var further = edited.GetVisualDescendants().OfType<SecretEditor>().SingleOrDefault(editor => editor.IsEffectivelyVisible)?.Bounds.Height - 18 ?? 0;
        Assert.InRange(further, 0, label == "API_TOKEN" ? 18 : 0);
        Assert.Equal(rest.Height + further, edited.Bounds.Height, 0.5);
    });

    [Fact]
    public Task A_revealed_value_starts_where_its_mask_did_and_a_long_one_wraps() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub(_long);
        using var _ = shell;
        var cell = shell.Named<RevealedValue>("CurrentPassword");
        var before = At(shell, cell);
        shell.Tap(RowOf(shell, "Password").GetVisualDescendants().OfType<CopyableValue>().Single().RevealToggle);
        Settle(shell);

        Assert.True(cell.IsRevealed);
        Assert.Equal(before.WithHeight(3 * 18), At(shell, cell));
        Assert.False(cell.IsCut);
        Assert.Null(ToolTip.GetTip(cell));
    });

    [Fact]
    public Task Every_mask_is_twelve_dots_whatever_the_values_length() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub(_long);
        using var _ = shell;

        var masks = shell.Window.GetVisualDescendants().OfType<RevealedValue>().Where(cell => cell.IsEffectivelyVisible && !cell.IsRevealed).ToList();
        Assert.NotEmpty(masks);
        Assert.All(masks, cell => Assert.Equal(new string('•', RevealedValue.MaskDots), cell.Rendered));
        Assert.Equal(12, RevealedValue.MaskDots);
    });

    /// <summary>
    /// An edited password is typed in the cell its mask was read in, starting from the value it keeps with the caret at its end, so a key adds to it;
    /// it has no placeholder, and its Generate sits in the slot at the row's end.
    /// </summary>
    [Fact]
    public Task An_edited_password_starts_from_the_value_it_keeps_with_no_placeholder_and_its_Generate_in_the_slot() => HeadlessSession.On(() =>
    {
        var (shell, entries) = OnGithub();
        using var _ = shell;
        var mask = At(shell, CellOf(RowOf(shell, "Password")));
        var row = RowOf(shell, "Password");
        row.Focus(NavigationMethod.Tab);
        Assert.True(RowKeys.Begin(row));
        Settle(shell);

        var editor = shell.Named<SecretEditor>("ReplacementPassword");
        Assert.True(editor.IsFocused, "the password's editor did not take the keyboard");
        Assert.True(editor.ShowsValue, "the value being edited is not drawn");
        Assert.Equal(RenderedShell.Current.Length, editor.Caret);
        Assert.Null(editor.PlaceholderText);
        Assert.Equal(mask.Left, At(shell, CellOf(RowOf(shell, "Password"))).Left, 0.5);

        var generate = shell.Named<Button>("ReplacementPasswordGenerate");
        Assert.True(generate.IsEffectivelyVisible);
        Assert.True(At(shell, generate).Left >= At(shell, editor).Right, "Generate lies over the value");

        shell.Window.KeyTextInput("n");
        Settle(shell);
        Assert.Equal(RenderedShell.Current + "n", entries.Detail!.NewPassword.Compose());
    });

    [Fact]
    public Task A_shown_secrets_digits_and_symbols_take_their_own_colours() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub("ab12!?");
        using var _ = shell;
        var cell = shell.Named<RevealedValue>("CurrentPassword");
        Assert.NotNull(cell.DigitBrush);
        Assert.NotNull(cell.SymbolBrush);
        Assert.NotEqual(cell.Foreground?.ToString(), cell.DigitBrush!.ToString());
        Assert.NotEqual(cell.DigitBrush.ToString(), cell.SymbolBrush!.ToString());
        shell.Tap(RowOf(shell, "Password").GetVisualDescendants().OfType<CopyableValue>().Single().RevealToggle);
        Settle(shell);
        Assert.Equal("ab12!?", cell.Rendered);
    });

    public static TheoryData<string> CopyRoutes => new() { "icon", "menu", "shortcut" };

    /// <summary>Whichever way a field is copied, its copy icon turns into a check and the toast names it; a secret's toast counts down, a plain value's does not.</summary>
    [Theory]
    [MemberData(nameof(CopyRoutes))]
    public Task Every_copy_route_checks_the_fields_icon_and_names_it_in_the_toast(string route) => HeadlessSession.On(() =>
    {
        var (shell, entries) = OnGithub();
        using var _ = shell;
        var password = RowOf(shell, "Password").GetVisualDescendants().OfType<CopyableValue>().Single();
        var username = RowOf(shell, "Username").GetVisualDescendants().OfType<CopyableValue>().Single();

        switch (route)
        {
            case "icon":
                shell.Tap(password.CopyButton);
                break;
            case "menu":
                Assert.Single(shell.Commands.All, command => command.Header == Resources.Strings.CopyPassword).Run();
                break;
            default:
                shell.Named<ListBox>("Rows").Focus();
                shell.Window.KeyPressQwerty(PhysicalKey.C, _command);
                shell.Window.KeyReleaseQwerty(PhysicalKey.C, _command);
                break;
        }

        Settle(shell);
        Assert.True(password.ShowsCheck, $"a copy by {route} left the password's icon as it was");
        Assert.False(username.ShowsCheck);
        Assert.True(shell.Shell.Clipboard.IsCounting);
        Assert.True(shell.Shell.Clipboard.ShowsLabel);
        Assert.Equal(Resources.Strings.Password, shell.Shell.Clipboard.Label);

        entries.Detail!.CopyUsernameCommand.Execute(null);
        Settle(shell);
        Assert.True(username.ShowsCheck, "a copy of the username by its menu left its icon as it was");
        Assert.False(shell.Shell.Clipboard.IsCounting);
        Assert.True(shell.Shell.Clipboard.ShowsLabel, "a plain copy showed no toast");
        Assert.Equal(entries.Detail.UsernameLabel, shell.Shell.Clipboard.Label);
    });
}
