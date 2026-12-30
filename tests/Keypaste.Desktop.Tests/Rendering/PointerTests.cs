using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The pointer says what a click does: a beam where it edits or selects text, a hand where it opens something, the arrow elsewhere. A pointer is
/// inherited, so what lies in a text area or an opening row, or opens from one, is where a wrong one shows.
/// </summary>
[Trait("Level", "UI")]
public sealed class PointerTests
{
    [Fact]
    public Task A_field_has_the_beam_to_its_edge_and_its_buttons_bar_and_menu_the_arrow() => HeadlessSession.On(() =>
    {
        var text = new TextBox { Classes = { "field" }, Text = "words" };
        var lines = new TextBox { AcceptsReturn = true, Height = 60, Text = string.Join('\n', Enumerable.Range(0, 40)) };
        using var clipboard = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var typed = new SecretField(clipboard);
        var secret = new MaskedInput { Classes = { "field" }, Sink = typed };
        var search = new SearchField { Text = "words", ClearCommand = new NothingToDo() };
        var window = new Window { Width = 360, Height = 320, Content = new StackPanel { Spacing = 12, Children = { text, lines, secret, search } } };
        window.Show();
        try
        {
            WindowInput.Drain();

            foreach (var field in new Control[] { text, lines, secret, search })
            {
                Assert.Equal(Pointers.Beam, Pointers.Over(window, field));
                var edge = new Point(3, field.Bounds.Height / 2);
                Assert.Equal(Pointers.Beam, Pointers.Over(window, field, edge));
                window.MouseDown(field.TranslatePoint(edge, window)!.Value, MouseButton.Left);
                window.MouseUp(field.TranslatePoint(edge, window)!.Value, MouseButton.Left);
                WindowInput.Drain();
                Assert.True(field.IsKeyboardFocusWithin);
            }

            Assert.Equal(Pointers.Arrow, Pointers.Over(window, secret.Eye!));
            Assert.Equal(Pointers.Arrow, Pointers.Over(window, search.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_Clear")));
            Assert.Equal(Pointers.Arrow, Pointers.Over(window, lines.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.IsEffectivelyVisible)));

            foreach (var field in new Control[] { text, secret.Editor! })
            {
                field.RaiseEvent(new ContextRequestedEventArgs());
                WindowInput.Drain();
                var menu = (MenuFlyout)field.ContextFlyout!;
                var row = Menus.Rows(menu).First(item => item.IsEffectivelyEnabled);
                Assert.Equal(Pointers.Arrow, Pointers.Over(TopLevel.GetTopLevel(row)!, row));
                menu.Hide();
                Menus.WaitOutTheExit(menu);
            }
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task An_items_shown_value_has_the_beam_and_a_secret_the_arrow() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pointer-item-");
        shell.OpenPane();
        shell.Settle();
        var masked = shell.Named<RevealedValue>("CurrentPassword");

        Assert.Equal(Pointers.Beam, Pointers.Over(shell.Window, shell.Window.GetVisualDescendants().OfType<SelectableValueText>().First(value => value.IsEffectivelyVisible)));
        Assert.Equal(Pointers.Arrow, Pointers.Over(shell.Window, masked));
        shell.Toggle(shell.ToggleOf(masked));
        Assert.True(masked.IsRevealed);
        Assert.Equal(Pointers.Arrow, Pointers.Over(shell.Window, masked));
    });

    [Fact]
    public Task A_projects_cell_has_the_beam_where_it_is_typed_in_and_the_hand_where_it_opens_its_key() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pointer-table-", ProjectTableSample.Fill);
        var table = shell.OpenProject(ProjectTableSample.Shopfront).Table;
        table.Open(null);
        shell.Settle();

        Assert.Equal(Pointers.Beam, Pointers.Over(shell.Window, Mark(isMissing: true)));
        Assert.Equal(Pointers.Hand, Pointers.Over(shell.Window, Mark(isMissing: false)));

        var cell = shell.Window.TableCell("NODE_ENV", "dev");
        Assert.Equal(Pointers.Beam, Pointers.Over(shell.Window, cell));
        shell.Hover(cell);
        var action = cell.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible);
        Assert.Equal(Pointers.Arrow, Pointers.Over(shell.Window, action));
        Assert.Equal(Pointers.Beam, Pointers.Over(shell.Window, action, new Point(action.Bounds.Width / 2, -1)));

        TableMark Mark(bool isMissing) => shell.Window.GetVisualDescendants().OfType<TableMark>().First(mark => mark.Classes.Contains("missing") == isMissing);
    });

    private sealed class NothingToDo : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
        }
    }
}
