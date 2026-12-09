using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The accent detector, held to frames whose count is known, so that a journey passing it means what
/// it says. Each case is drawn by Skia with the app's own theme.
/// </summary>
[Trait("Level", "UI")]
public sealed class AccentElementsTests
{
    [Fact]
    public Task One_primary_button_is_one_element_and_two_are_two() => HeadlessSession.On(() =>
    {
        Assert.Single(Count(Row(Primary("Save"))));
        Assert.Equal(2, Count(Row(Primary("Save"), Primary("Send"))).Count);
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public Task Accent_text_a_switch_a_checkbox_and_a_badge_are_none_in_either_theme(string theme) => HeadlessSession.On(() =>
    {
        var text = new TextBlock { Text = "42m left", FontSize = 11 };
        text.Classes.Add("mono");
        text.Classes.Add("accent");
        var badge = new Border { Child = new TextBlock { Text = "3" } };
        badge.Classes.Add("badge");

        Assert.Empty(Count(Row(text, new ToggleSwitch { IsChecked = true }, new CheckBox { IsChecked = true }, badge), theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark));
    });

    [Fact]
    public Task A_primary_button_stays_one_element_when_it_is_drawn_at_200_percent() => HeadlessSession.On(() =>
    {
        Keypaste.Desktop.Views.InterfaceZoom.Set(200);

        Assert.Single(Count(new Keypaste.Desktop.Views.ZoomFrame(Row(Primary("Copy password")))));
    });

    [Fact]
    public Task A_tint_a_selected_row_and_a_focused_field_are_none() => HeadlessSession.On(() =>
    {
        var tint = new Border { Width = 120, Height = 40 };
        tint.Bind(Border.BackgroundProperty, tint.GetResourceObservable("KpAccentTint"));
        Assert.Empty(Count(Row(tint)));

        var list = new ListBox { Width = 200, ItemsSource = new[] { "github", "gmail" }, SelectedIndex = 0 };
        Assert.Empty(Count(Row(list)));

        var field = new TextBox { Width = 200, Text = "query" };
        Assert.Empty(Count(Row(field), focus: field));
    });

    [Fact]
    public Task The_detector_follows_the_systems_accent_and_leaves_status_colours_out() => HeadlessSession.On(() =>
    {
        var app = Assert.IsType<App>(Application.Current);

        try
        {
            app.ApplyAccent(Color.FromRgb(0x95, 0x3D, 0x96));
            Assert.Single(Count(Row(Primary("Save"))));
            Assert.Single(Count(Row(Primary("Save")), ThemeVariant.Light));
        }
        finally
        {
            app.ApplyAccent(null);
        }

        foreach (var status in new[] { "info", "ok", "danger" })
        {
            var text = new TextBlock { Text = "Opened twice", FontSize = 13 };
            text.Classes.Add(status);
            Assert.Empty(Count(Row(text)));
        }
    });

    [Fact]
    public Task A_waiting_dot_is_none() => HeadlessSession.On(() =>
    {
        var dot = new Border();
        dot.Classes.Add("dot");
        dot.Classes.Add("waiting");

        Assert.Empty(Count(Row(dot)));
    });

    [Fact]
    public Task The_mark_is_not_counted_beside_a_primary() => HeadlessSession.On(() =>
    {
        Assert.Single(Count(Row(new BrandMark { Width = 32, Height = 32 }, Primary("Unlock"))));
    });

    [Fact]
    public Task Only_the_dialog_counts_over_a_backdrop() => HeadlessSession.On(() =>
    {
        var dialog = new Border { Child = Primary("Import"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dialog.Classes.Add("dialog");
        var backdrop = new Border { Child = dialog };
        backdrop.Classes.Add("backdrop");
        var behind = Row(Primary("New"), Primary("Save"));

        Assert.Single(Count(new Panel { Children = { behind, backdrop } }));
    });

    /// <summary>The filled accent marks one primary action per form or dialog, so two forms side by side may each hold one, and one form may not hold two.</summary>
    [Fact]
    public Task One_primary_in_each_form_passes_and_two_in_one_form_do_not() => HeadlessSession.On(() =>
    {
        Assert.Empty(Crowded(Row(Form(Primary("Save")), Form(Primary("Send")))));
        Assert.Single(Crowded(Row(Form(Primary("Save"), Primary("Send")))));
        Assert.Single(Crowded(Row(Primary("Save"), Primary("Send"))));
    });

    private static Border Form(params Control[] controls)
    {
        var form = new Border { Child = Row(controls) };
        form.Classes.Add("form");
        return form;
    }

    private static IReadOnlyList<string> Crowded(Control content)
    {
        var window = new Window { Width = 640, Height = 240, Content = content, RequestedThemeVariant = ThemeVariant.Dark };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("KpBgApp"));
        window.Show();

        try
        {
            return AccentElements.CrowdedForms(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static Button Primary(string text)
    {
        var button = new Button { Content = text };
        button.Classes.Add("primary");
        return button;
    }

    private static StackPanel Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 40, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Top };
        row.Children.AddRange(controls);
        return row;
    }

    private static IReadOnlyList<PixelRect> Count(Control content, ThemeVariant? theme = null, Control? focus = null)
    {
        var window = new Window { Width = 480, Height = 240, Content = content, RequestedThemeVariant = theme ?? ThemeVariant.Dark };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("KpBgApp"));
        window.Show();

        try
        {
            focus?.Focus();
            return AccentElements.In(window);
        }
        finally
        {
            window.Close();
        }
    }
}
