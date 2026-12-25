using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Every choice's list opens as DESIGN's menu (DX-030), as the restore's Backups draws it (A04): the menu-box on the surface, 6 in, radius
/// r-card, its rows menu-height with the chosen one's check in the accent; and a row is still chosen by the pointer and the keyboard.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class DropdownMenusTests
{
    /// <summary>Walks every group of screens, and on each frame opens each choice it shows that no frame opened before.</summary>
    [Fact]
    public Task Every_choice_in_the_app_opens_as_the_menu() => HeadlessSession.On(async () =>
    {
        InterfaceZoom.Set(100);
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<string> problems = [];
        ScreenDrawing.CutOff = [];
        ScreenDrawing.EachFrame = (window, frame) => OpenEach(window, frame, seen, problems);

        try
        {
            foreach (var screen in ScreenDrawing.ScreenNames)
            {
                ScreenDrawing.DrawScreen(screen, "dropdowns");
            }

            await ScreenDrawing.DrawAgents("dropdowns");
        }
        finally
        {
            ScreenDrawing.CutOff = null;
            ScreenDrawing.EachFrame = null;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{seen.Count} choices opened: {string.Join(", ", seen.Order(StringComparer.Ordinal))}");
        Assert.True(problems.Count == 0, string.Join('\n', problems));

        // One from each area that has a choice, so a walk that stopped reaching them fails rather than passes on fewer.
        Assert.Subset(seen, new HashSet<string>(StringComparer.Ordinal) { "TextSize", "AgentVault", "ReviewStage", "BackupList" });
    });

    /// <summary>A row of the list is chosen by a press on it, and by the arrows and Return, under the row's own theme.</summary>
    [Theory]
    [InlineData("quiet", 28, "KpFocus")]
    [InlineData("field", 34, "KpEditLine")]
    public Task A_row_is_chosen_by_the_pointer_and_the_keyboard(string variant, int height, string focus) => HeadlessSession.On(() =>
    {
        var choice = new ComboBox { Name = "Choice", Classes = { variant }, Width = 160, ItemsSource = new[] { "Daily", "Weekly", "Monthly" }, SelectedIndex = 0 };
        var window = new Window { Width = 400, Height = 300, Content = new StackPanel { Children = { choice } } };
        window.Show();
        WindowInput.Drain();

        var face = choice.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Background");
        Assert.Equal(height, choice.Bounds.Height);
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color.A);
        WindowInput.Hover(window, choice);
        var hover = Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color;
        if (variant == "quiet")
        {
            Assert.Equal(Brush(choice, "KpFillHover"), hover);
        }
        else
        {
            Assert.Equal(0, hover.A);
        }

        WindowInput.Leave(window);
        Assert.True(choice.Focus(NavigationMethod.Tab));
        WindowInput.Drain();
        Assert.Equal(Application.Current!.FindResource(choice.ActualThemeVariant, focus), face.BoxShadow);
        choice.IsDropDownOpen = true;
        WindowInput.Drain();
        Assert.Equal(hover, Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
        var problems = Problems(choice, "Choice");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
        var monthly = Assert.IsType<ComboBoxItem>(choice.ContainerFromIndex(2));
        var root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(monthly));
        var centre = monthly.TranslatePoint(new Point(monthly.Bounds.Width / 2, monthly.Bounds.Height / 2), root)!.Value;
        root.MouseDown(centre, MouseButton.Left);
        root.MouseUp(centre, MouseButton.Left);
        WindowInput.Drain();

        Assert.Equal(2, choice.SelectedIndex);
        Assert.False(choice.IsDropDownOpen);

        choice.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.Equal(1, choice.SelectedIndex);
        window.Close();
    });

    /// <summary>The wheel over a closed choice scrolls the page and leaves the choice, even while it has the keyboard; over its open list it changes nothing either.</summary>
    [Fact]
    public Task The_wheel_over_a_closed_choice_scrolls_the_page_and_keeps_it() => HeadlessSession.On(() =>
    {
        var choice = new ComboBox { Classes = { "quiet" }, ItemsSource = new[] { "Daily", "Weekly", "Monthly" }, SelectedIndex = 1, Margin = new Thickness(0, 100, 0, 1000) };
        var page = new ScrollViewer { Content = new StackPanel { Children = { choice } } };
        var window = new Window { Width = 400, Height = 300, Content = page };
        window.Show();
        WindowInput.Drain();
        Assert.True(choice.Focus(NavigationMethod.Tab));

        Wheel(-1);
        Assert.Equal(1, choice.SelectedIndex);
        Assert.True(page.Offset.Y > 0, "the page did not scroll");
        Wheel(1);
        Assert.Equal((1, 0d), (choice.SelectedIndex, page.Offset.Y));

        choice.IsDropDownOpen = true;
        WindowInput.Drain();
        Wheel(-1);
        Assert.Equal((1, 0d), (choice.SelectedIndex, page.Offset.Y));
        window.Close();

        void Wheel(int notch)
        {
            window.MouseWheel(choice.TranslatePoint(new Point(choice.Bounds.Width / 2, choice.Bounds.Height / 2), window)!.Value, new Vector(0, notch));
            WindowInput.Drain();
        }
    });

    /// <summary>
    /// A page's quiet choices end in one column of chevrons (A30), however many pixels its words take, with the words 4 before the chevron, and a list
    /// ends where its choice does.
    /// </summary>
    [Fact]
    public Task Quiet_choices_stand_their_chevrons_in_one_column() => HeadlessSession.On(() =>
    {
        var column = new StackPanel { Width = 390 };

        foreach (var words in new[] { "1", "Default", "Personal", "14 days", "30 days", "7 days", "An aA", "iii", "1" })
        {
            column.Children.Add(new ComboBox { Classes = { "quiet" }, ItemsSource = new[] { words }, SelectedIndex = 0 });
        }

        var window = new Window { Width = 400, Height = 500, Content = column };
        window.Show();
        WindowInput.Drain();

        foreach (var choice in column.Children.OfType<ComboBox>())
        {
            var chevron = choice.GetVisualDescendants().OfType<PathIcon>().Single(icon => icon.Name == "DropDownGlyph");
            var words = choice.GetVisualDescendants().OfType<TextBlock>().Last(text => text.IsEffectivelyVisible);
            var left = chevron.TranslatePoint(default, column)!.Value.X;
            Assert.Equal((378d, 12d), (left, chevron.Bounds.Width));

            Assert.Equal(left - 4, words.TranslatePoint(new Point(words.Bounds.Width, 0), column)!.Value.X, tolerance: 1);

            choice.IsDropDownOpen = true;
            WindowInput.Drain();
            var list = choice.GetVisualDescendants().OfType<Popup>().Single(part => part.Name == "PART_Popup").Child!;
            var root = TopLevel.GetTopLevel(list)!;
            Assert.Equal(200, list.Bounds.Width);
            Assert.Equal(390, ScreenDrawing.OffsetIn(window, root).X + list.TranslatePoint(new Point(list.Bounds.Width, 0), root)!.Value.X - column.TranslatePoint(default, window)!.Value.X, tolerance: 1);
            choice.IsDropDownOpen = false;
            WindowInput.Drain();
        }

        window.Close();
    });

    private static void OpenEach(TopLevel window, string frame, HashSet<string> seen, List<string> problems)
    {
        foreach (var choice in window.GetVisualDescendants().OfType<ComboBox>().ToList())
        {
            var key = choice.Name ?? $"{frame}#{choice.GetHashCode()}";

            if (!choice.IsEffectivelyVisible || !choice.IsEffectivelyEnabled || choice.ItemCount == 0 || !seen.Add(key))
            {
                continue;
            }

            var selected = choice.SelectedIndex;
            choice.IsDropDownOpen = true;
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(10);
            problems.AddRange(Problems(choice, key).Select(problem => $"{frame}: {problem}"));
            choice.IsDropDownOpen = false;
            WindowInput.Drain();

            if (choice.SelectedIndex != selected)
            {
                problems.Add($"{frame}: {key} chose another row by opening");
            }
        }
    }

    // What differs from the menu in one open list: its box, then each row it draws.
    private static List<string> Problems(ComboBox choice, string name)
    {
        List<string> problems = [];
        if (choice.Classes.Contains("quiet") == choice.Classes.Contains("field"))
        {
            problems.Add($"{name} needs one choice variant");
        }

        var slot = choice.GetVisualDescendants().OfType<PathIcon>().Single(icon => icon.Name == "DropDownGlyph");
        var arrow = slot.GetVisualDescendants().OfType<KpIcon>().SingleOrDefault();
        if (arrow is not { Icon: "chevron-down", Size: 12, IsEffectivelyVisible: true, Foreground: ISolidColorBrush tone }
            || tone.Color != Brush(choice, "KpDim") || arrow.Bounds.Size != new Size(12, 12))
        {
            problems.Add($"{name} lacks the 12 px dim chevron");
        }

        var popup = choice.GetVisualDescendants().OfType<Popup>().SingleOrDefault(part => part.Name == "PART_Popup");

        if (popup is not { IsOpen: true, Child: Border box })
        {
            return [$"{name} did not open its list"];
        }

        if (box.Background is not ISolidColorBrush fill || fill.Color != Brush(choice, "KpSurface"))
        {
            problems.Add($"{name}'s list is not on the surface");
        }

        if (box.BorderBrush is not ISolidColorBrush ring || ring.Color != Brush(choice, "KpRingSurface"))
        {
            problems.Add($"{name}'s list is not ringed in ring-surface");
        }

        if (box.CornerRadius != new CornerRadius(12) || box.Padding != new Thickness(6) || box.Bounds.Width < 200)
        {
            problems.Add($"{name}'s list is not the menu-box: radius {box.CornerRadius}, padding {box.Padding}, {box.Bounds.Width:F0} wide");
        }

        // The first row 6 inside the box's border, with nothing more round the rows.
        if (choice.ContainerFromIndex(0) is ComboBoxItem { IsEffectivelyVisible: true } first && first.TranslatePoint(default, box) is { } at
            && Math.Abs(at.Y - box.BorderThickness.Top - 6) > 0.5)
        {
            problems.Add($"{name}'s first row is {at.Y - box.BorderThickness.Top:F1} inside its list, not 6");
        }

        for (var i = 0; i < choice.ItemCount; i++)
        {
            if (choice.ContainerFromIndex(i) is not ComboBoxItem row || !row.IsEffectivelyVisible)
            {
                continue;
            }

            var check = row.GetVisualDescendants().OfType<KpIcon>().SingleOrDefault(icon => icon.Name == "PART_Check");

            if (check is not { Icon: "check", Size: 14 })
            {
                problems.Add($"{name}'s row {i} is not the menu's row");
                continue;
            }

            if (row.Bounds.Height < 28 - 0.5)
            {
                problems.Add($"{name}'s row {i} is {row.Bounds.Height:F1} high, under menu-height");
            }

            if (check.IsEffectivelyVisible != (i == choice.SelectedIndex))
            {
                problems.Add($"{name}'s row {i} {(check.IsEffectivelyVisible ? "draws" : "lacks")} the chosen row's check");
            }
        }

        return problems;
    }

    private static Color Brush(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var found) && found is ISolidColorBrush brush ? brush.Color : default;
}
