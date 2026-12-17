using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The app's shared parts, each drawn alone from the theme's own styles in a cell of the design's components page, under the same
/// ID, so a part is scored against its drawing apart from any screen that uses it.
/// </summary>
/// <remarks>
/// A cell is the window colour with the part 8 in from its top left, as the page draws it. A drawn part the theme holds no single
/// style for is listed in <see cref="Missing"/> with what the app has instead, never drawn from a stand-in.
/// </remarks>
internal static class ComponentSheet
{
    private const double _inset = 8;

    private const string _focused = "sheet-focused";

    /// <summary>Each part: its ID, its cell's size and how the theme builds it.</summary>
    internal static IReadOnlyList<(string Id, int Width, int Height, Func<Control> Build)> Parts { get; } =
    [
        ("button-default", 150, 46, () => Button("Copy as .env")),
        ("button-default-focus", 150, 46, () => Focused(Button("Copy as .env"))),
        ("button-quiet", 150, 46, () => Button("Recent", "ghost")),
        ("button-primary", 150, 46, () => Button("Unlock", "primary")),
        ("button-primary-focus", 150, 46, () => Focused(Button("Unlock", "primary"))),
        ("button-danger", 150, 46, () => Button("Delete", "danger")),
        ("button-disabled", 150, 46, () => Disabled(Button("Unlock"))),
        ("link", 150, 34, () => Button("Review", "link")),

        ("text-body", 360, 34, () => Text("Postgres - Default release-checklist")),
        ("text-secondary", 360, 34, () => Text("Postgres - Default release-checklist", "secondary")),
        ("text-meta", 360, 34, () => Text("Changed 1 hour ago, by you", "muted", "size-12-5")),
        ("text-label", 360, 34, () => Text("Details", "section-heading")),
        ("text-mono", 360, 34, () => Text("DATABASE_URL NEWSLETTER_FROM", "mono")),
        ("text-title-mono", 360, 44, () => Text(".env.newsletter", "item-title")),
        ("text-title-sans", 360, 44, () => Text("Claude Code", "title")),
        ("text-sheet-title", 360, 38, () => Text("Share a copy", "dialog-title")),

        ("field-rest", 420, 50, () => Field("news@acme.dev")),
        ("field-placeholder", 420, 50, () => Field(string.Empty, "Username or email")),
        ("field-editing", 420, 50, () => Focused(Field("news@acme.dev"))),

        ("list-row", 320, 46, () => Row("line-rows", "Postgres - Default")),
        ("list-row-selected", 320, 46, () => Row("line-rows", "Postgres - Default", selected: true)),
        ("list-row-hover", 320, 46, () => Row("line-rows", "Postgres - Default", hovered: true)),
        ("nav-row", 244, 44, () => Row("nav", "All items", count: "341")),
        ("nav-row-selected", 244, 44, () => Row("nav", "All items", count: "341", selected: true)),
        ("section-header", 244, 40, () => Text("Folders", "row-section")),

        ("switch-off", 60, 32, () => new ToggleSwitch { IsChecked = false, OnContent = null, OffContent = null }),
        ("switch-on", 60, 32, () => new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null }),
        ("checkbox-off", 60, 32, () => new CheckBox { IsChecked = false }),
        ("checkbox-on", 60, 32, () => new CheckBox { IsChecked = true }),
        ("radio-off", 60, 32, () => new RadioButton { IsChecked = false }),
        ("radio-on", 60, 32, () => new RadioButton { IsChecked = true }),

        ("tag", 120, 36, () => Chip("Login")),
        ("tag-ok", 120, 36, () => Chip("Reaches", "ok")),
        ("tag-warn", 120, 36, () => Chip("Weak", "warn")),
        ("tag-danger", 120, 36, () => Chip("Leaked", "danger")),
        ("keycap", 80, 34, () => new KeyHint { Content = new TextBlock { Text = "⌘K" } }),
        ("agent-mark", 40, 32, () => Surface("agent-mark", null, new Thickness(4))),
        ("icon-tile", 60, 52, () => Surface("tile", null)),
        ("icon-tile-agent", 60, 52, () => Surface("place-tile agent", null)),

        ("note-warn", 420, 56, () => Surface("statement warn", Text("The vault was changed on another computer."), stretch: true)),
        ("note-info", 420, 56, () => Surface("statement", Text("The vault was changed on another computer."), stretch: true)),
        ("toast", 360, 52, () => new ToastBox { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { Text("Moved to Trash"), Button("Undo", "ghost") } } }),
        ("sheet", 360, 120, () => new SheetBox { Tag = "stretch", Content = new StackPanel { Spacing = 6, Children = { Text("Share a copy", "dialog-title"), Text("Anyone with the link can open it once.", "subtitle") } } }),
    ];

    /// <summary>Each drawn part the theme holds no single style for, and what the app draws instead.</summary>
    internal static IReadOnlyDictionary<string, string> Missing { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["field-error"] = "an in-place field's error is FieldCell.in-place.error inside a field row; no text field draws an error underline alone",
        ["tag-agent"] = "no chip in the agent's colours",
        ["icon-tile-quiet"] = "no tile in the control fill",
        ["icon-tile-warn"] = "no tile in the warning colours",
        ["menu"] = "menus are Avalonia's MenuFlyout, styled in Fluent.axaml, with no row drawable alone",
    };

    /// <summary>Draws each part into <paramref name="output"/> as <c>&lt;id&gt;.png</c>, at 1x on the window colour.</summary>
    internal static void Draw(string output)
    {
        foreach (var (id, width, height, build) in Parts)
        {
            var part = build();
            part.HorizontalAlignment = part is Control { Tag: "stretch" } or ListBox or TextBox ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            part.VerticalAlignment = VerticalAlignment.Top;
            var window = new Window
            {
                Width = width,
                Height = height,
                Content = new Border { Padding = new Thickness(_inset), Child = part },
            };
            window.Show();
            if (part.Classes.Contains(_focused))
            {
                part.Focus(NavigationMethod.Tab);
            }

            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            WindowInput.Drain();
            using var frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(output, id + ".png"), PngBitmapEncoderOptions.Default);
            window.Close();
        }
    }

    private static Button Button(string text, string? kind = null)
    {
        var button = new Button { Content = text };
        if (kind is not null)
        {
            button.Classes.Add(kind);
        }

        return button;
    }

    private static TextBlock Text(string text, params string[] classes)
    {
        var block = new TextBlock { Text = text };
        block.Classes.AddRange(classes);
        return block;
    }

    private static TextBox Field(string text, string? placeholder = null) =>
        new() { Text = text, PlaceholderText = placeholder, HorizontalAlignment = HorizontalAlignment.Stretch };

    private static ListBox Row(string list, string text, string? count = null, bool selected = false, bool hovered = false)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new TextBlock { Text = text } } };
        if (count is not null)
        {
            var counted = Text(count, "count");
            Grid.SetColumn(counted, 1);
            content.Children.Add(counted);
        }

        var item = new ListBoxItem { Content = content, IsSelected = selected };
        if (hovered)
        {
            Pseudo(item, ":pointerover");
        }

        var box = new ListBox { Items = { item }, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.Classes.Add(list);
        return box;
    }

    private static Border Chip(string text, string? tone = null)
    {
        var label = Text(text);
        if (tone is not null)
        {
            label.Classes.Add(tone);
        }

        return Surface("chip", label);
    }

    private static Border Surface(string classes, Control? child, Thickness margin = default, bool stretch = false)
    {
        var border = new Border { Child = child, Margin = margin, Tag = stretch ? "stretch" : null };
        border.Classes.AddRange(classes.Split(' '));
        return border;
    }

    // Marks a part to take keyboard focus once its window shows, which is what draws the theme's focus look.
    private static T Focused<T>(T control) where T : Control
    {
        control.Classes.Add(_focused);
        return control;
    }

    private static T Disabled<T>(T control) where T : Control
    {
        control.IsEnabled = false;
        return control;
    }

    private static T Pseudo<T>(T control, params string[] classes) where T : Control
    {
        foreach (var pseudo in classes)
        {
            ((IPseudoClasses)control.Classes).Set(pseudo, true);
        }

        return control;
    }
}
