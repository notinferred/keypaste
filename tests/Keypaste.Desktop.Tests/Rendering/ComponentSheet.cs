using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia;
using Keypaste.Core.Agents;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Items;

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

    private const string _pointed = "sheet-pointed";

    /// <summary>Each part: its ID, its cell's size and how the theme builds it.</summary>
    internal static IReadOnlyList<(string Id, int Width, int Height, Func<Control> Build)> Parts { get; } =
    [
        ("button-default", 150, 46, () => Button("Copy as .env")),
        ("button-default-focus", 150, 46, () => Focused(Button("Copy as .env"))),
        // The quiet action is a muted ghost button. A table's quiet menu shows its value and a chevron.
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
        ("text-title-mono", 360, 44, () => Text(".env.newsletter", "item-title", "mono")),
        ("text-title-sans", 360, 44, () => Text("Claude Code", "title")),
        ("text-sheet-title", 360, 38, () => Text("Share a copy", "dialog-title")),

        ("boxed-table", 660, 92, Details),
        ("field-row", 660, 54, () => FieldRows(Row("Username", Plain("news@acme.dev")))),
        ("field-row-hover", 660, 54, () => FieldRows(Pointed(Row("Password", Masked())))),
        ("field-row-editing", 660, 54, () => FieldRows(Editor("news@acme.dev", problem: null))),
        ("tag-editor", 660, 54, () => new TagSample()),
        ("field-row-error", 660, 76, () => FieldRows(Editor("news@acme.dev", problem: "The vault could not be saved."))),

        ("field-rest", 420, 50, () => Field("news@acme.dev")),
        ("field-placeholder", 420, 50, () => Field(string.Empty, "Username or email")),
        ("field-editing", 420, 50, () => Focused(Field("news@acme.dev"))),
        ("field-error", 420, 50, () => Field("news@acme", error: true)),

        ("empty-state", 336, 116, () => new Panel
        {
            Width = 320,
            Height = 100,
            Children = { new EmptyState { Text = Keypaste.Desktop.Resources.Strings.NoFavoritesYet } },
        }),
        ("list-row", 320, 46, () => ItemRow("Postgres - Default")),
        ("list-row-selected", 320, 46, () => ItemRow("Postgres - Default", selected: true)),
        ("list-row-hover", 320, 46, () => ItemRow("Postgres - Default", hovered: true)),
        ("nav-row", 244, 44, () => NavRow("All items", count: "341")),
        ("nav-row-selected", 244, 44, () => NavRow("All items", count: "341", selected: true)),
        ("section-header", 244, 40, () => Text("Folders", "section-heading")),

        ("switch-off", 60, 32, () => new ToggleSwitch { IsChecked = false, OnContent = null, OffContent = null }),
        ("switch-on", 60, 32, () => new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null }),
        ("checkbox-off", 60, 32, () => new CheckBox { IsChecked = false }),
        ("checkbox-on", 60, 32, () => new CheckBox { IsChecked = true }),
        ("radio-off", 60, 32, () => new RadioButton { IsChecked = false }),
        ("radio-on", 60, 32, () => new RadioButton { IsChecked = true }),
        ("radio-row", 488, 54, () => new RadioButton { Tag = "stretch", Classes = { "radio-row" }, Content = "Personal", IsChecked = true }),
        ("option-row", 364, 50, OptionRow),
        ("progress", 276, 19, () => new ProgressBar { Tag = "stretch", Classes = { "thin" }, Value = 60 }),

        ("tag", 120, 36, () => Chip("Login")),
        ("tag-ok", 120, 36, () => Chip("Reaches", "ok")),
        ("tag-warn", 120, 36, () => Chip("Weak", "warn")),
        ("tag-danger", 120, 36, () => Chip("Leaked", "danger")),
        ("tag-agent", 120, 36, () => Chip("Agent", "agent")),
        ("keycap", 80, 34, () => new KeyHint { Content = new TextBlock { Text = "⌘K" } }),
        ("agent-mark", 40, 32, () => new Border { Classes = { "agent-mark" }, Margin = new Thickness(4) }),
        ("icon-tile", 60, 52, () => new IconTile()),
        ("icon-tile-agent", 60, 52, () => new IconTile { Classes = { "agent" } }),
        ("icon-tile-quiet", 60, 52, () => new IconTile { Classes = { "plain" } }),
        ("icon-tile-warn", 60, 52, () => new IconTile { Classes = { "warn" } }),

        ("note-warn", 420, 56, () => new Note { Classes = { "warn" }, Tag = "stretch", Content = Text("The vault was changed on another computer.") }),
        ("note-info", 420, 56, () => new Note { Tag = "stretch", Content = Text("The vault was changed on another computer.") }),
        ("toast", 360, 52, () => new ToastBox { Message = "Moved to Trash", ActionText = "Undo" }),
        ("menu", 240, 120, () => Menu(("Rename", null), ("Move…", _pointed), (null, null), ("Move to Trash", "danger"))),
        ("sheet", 360, 120, () => new SheetBox { Tag = "stretch", Content = new StackPanel { Spacing = 6, Children = { Text("Share a copy", "dialog-title"), Text("Anyone with the link can open it once.", "sheet-sub") } } }),
    ];

    /// <summary>
    /// The design taxonomy's values each part draws (DESIGN-TAXONOMY, DX-nnn), so a part's rules and values are found by its class:
    /// the emphasis and state of a button, the value a text shows, the place or surface a row or box is.
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> Taxonomy { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["button-default"] = ["DX-046"],
        ["button-default-focus"] = ["DX-046", "DX-056"],
        ["button-quiet"] = ["DX-046"],
        ["button-primary"] = ["DX-045"],
        ["button-primary-focus"] = ["DX-045", "DX-056"],
        ["button-danger"] = ["DX-048"],
        ["button-disabled"] = ["DX-055"],
        ["link"] = ["DX-046"],
        ["text-mono"] = ["DX-022"],
        ["text-title-mono"] = ["DX-022", "DX-026"],
        ["text-title-sans"] = ["DX-026"],
        ["text-sheet-title"] = ["DX-029"],
        ["boxed-table"] = ["DX-026"],
        ["field-row"] = ["DX-018", "DX-033"],
        ["field-row-hover"] = ["DX-019", "DX-021", "DX-047"],
        ["field-row-editing"] = ["DX-033"],
        ["tag-editor"] = ["DX-033"],
        ["field-row-error"] = ["DX-033", "DX-054"],
        ["field-rest"] = ["DX-036"],
        ["field-placeholder"] = ["DX-036"],
        ["field-editing"] = ["DX-036", "DX-056"],
        ["field-error"] = ["DX-036", "DX-054"],
        ["empty-state"] = ["DX-051"],
        ["list-row"] = ["DX-025"],
        ["list-row-selected"] = ["DX-025"],
        ["list-row-hover"] = ["DX-025"],
        ["nav-row"] = ["DX-024"],
        ["nav-row-selected"] = ["DX-024"],
        ["switch-off"] = ["DX-036"],
        ["switch-on"] = ["DX-036"],
        ["checkbox-off"] = ["DX-036"],
        ["checkbox-on"] = ["DX-036"],
        ["radio-off"] = ["DX-036"],
        ["radio-on"] = ["DX-036"],
        ["radio-row"] = ["DX-036"],
        ["option-row"] = ["DX-027"],
        ["tag-ok"] = ["DX-050"],
        ["tag-warn"] = ["DX-049"],
        ["tag-danger"] = ["DX-048"],
        ["tag-agent"] = ["DX-014"],
        ["agent-mark"] = ["DX-014"],
        ["icon-tile"] = ["DX-026"],
        ["icon-tile-agent"] = ["DX-014"],
        ["icon-tile-warn"] = ["DX-049"],
        ["note-warn"] = ["DX-049"],
        ["toast"] = ["DX-032"],
        ["menu"] = ["DX-030"],
        ["sheet"] = ["DX-029", "DX-042"],
    };

    /// <summary>Each part the design taxonomy has no value for yet, and why: a value needs a decision and a screen (DESIGN-TAXONOMY, Governance).</summary>
    internal static IReadOnlyDictionary<string, string> Unplaced { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["text-body"] = "the type scale is DESIGN's values, with no taxonomy value of its own",
        ["text-secondary"] = "the type scale is DESIGN's values, with no taxonomy value of its own",
        ["text-meta"] = "the type scale is DESIGN's values, with no taxonomy value of its own",
        ["text-label"] = "the type scale is DESIGN's values, with no taxonomy value of its own",
        ["section-header"] = "a section's label has no taxonomy value",
        ["tag"] = "a neutral tag has no taxonomy value; the toned ones take their tone's",
        ["progress"] = "continuous progress has no taxonomy entry",
        ["keycap"] = "a key hint has no taxonomy value",
        ["note-info"] = "an informing note has no tone value; Warning, Success and Danger have",
        ["icon-tile-quiet"] = "a quiet tile has no taxonomy value; the toned ones take their tone's",
    };

    /// <summary>Each drawn part the theme holds no single style for, and what the app draws instead.</summary>
    internal static IReadOnlyDictionary<string, string> Missing { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Draws each part into <paramref name="output"/> as <c>&lt;id&gt;.png</c>, at 1x on the window colour.</summary>
    internal static void Draw(string output)
    {
        foreach (var (id, width, height, build) in Parts)
        {
            var part = build();
            using var scope = part as IDisposable;
            var window = Cell(part, width, height);
            window.Show();
            WindowInput.Drain();
            if (Marked(part, _focused) is { } focused)
            {
                focused.Focus(NavigationMethod.Tab);
                if ((focused as TextBox ?? focused.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()) is { } box)
                {
                    if (focused is AutoCompleteBox)
                    {
                        box.Focus(NavigationMethod.Tab);
                    }

                    box.ClearSelection();
                    box.CaretIndex = box.Text?.Length ?? 0;
                    // The caret blinks and is the platform's, so the page hides its own too.
                    box.CaretBrush = Brushes.Transparent;
                }
            }

            if (Marked(part, _pointed) is { } pointed)
            {
                WindowInput.Hover(window, pointed);
            }

            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            WindowInput.Drain();
            using var frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(output, id + ".png"), PngBitmapEncoderOptions.Default);
            window.Close();
        }
    }

    internal static Window Cell(Control part, int width, int height)
    {
        part.HorizontalAlignment = part is Control { Tag: "stretch" } or ListBox or TextBox ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        // A standalone choice keeps its full hit area around the mark.
        part.VerticalAlignment = part is ToggleSwitch or CheckBox or RadioButton ? VerticalAlignment.Center : VerticalAlignment.Top;
        var padding = part switch
        {
            ToggleSwitch or CheckBox or RadioButton => new Thickness(_inset, 0),
            // Reserving a second inset below the menu brings up scroll buttons over the last row.
            MenuFlyoutPresenter => new Thickness(_inset, _inset, _inset, 0),
            _ => new Thickness(_inset),
        };
        return new Window
        {
            Width = width,
            Height = height,
            Content = new Border { Padding = padding, Child = part },
        };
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

    private static TextBox Field(string text, string? placeholder = null, bool error = false)
    {
        var field = new TextBox { Text = text, PlaceholderText = placeholder, Classes = { "field" } };
        field.SetValue(DataValidationErrors.HasErrorsProperty, error);
        return field;
    }

    // The sidebar's place row, its count at the end, in the sidebar's list.
    private static ListBox OptionRow()
    {
        var card = new AgentCardWindow();
        var list = new ListBox
        {
            Classes = { "claim-options" },
            ItemTemplate = card.FindControl<ListBox>("Options")!.ItemTemplate,
            ItemsSource = new[] { new AgentCardOption(new AskRow(new AskedKey("STRIPE_KEY", "Stripe", null, RequestSubject.OfField("password"), new RuledType(FieldType.Secret)), "Stripe", "Personal"), string.Empty) },
            SelectedIndex = 0,
        };
        list.Styles.Add(new StyleInclude(new Uri("avares://keypaste-app/")) { Source = new Uri("avares://keypaste-app/Theme/Patterns/Prompts.axaml") });
        card.Close();
        return list;
    }

    private static ListBox NavRow(string text, string count, bool selected = false)
    {
        var title = Text(text);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 1);
        var counted = Text(count, "place-count");
        Grid.SetColumn(counted, 2);
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children = { new KpIcon { Icon = "layers", Classes = { "place-icon" } }, title, counted },
        };
        return List("nav", content, selected, hovered: false);
    }

    // Items' list row as its list draws an entry: the kind's icon, then the name (ItemListView's EntryRow template).
    private static ListBox ItemRow(string text, bool selected = false, bool hovered = false)
    {
        var title = new MatchText { Whole = text, Classes = { "row-title" } };
        Grid.SetColumn(title, 1);
        var kind = new Panel { Children = { new IconTile { Icon = "database", Classes = { "row-kind" } } } };
        Grid.SetRowSpan(kind, 2);
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children = { kind, title },
        };
        content.Classes.Add("item-row");
        return List("items", content, selected, hovered);
    }

    private static ListBox List(string list, Control content, bool selected, bool hovered)
    {
        var item = new ListBoxItem { Content = content, IsSelected = selected };
        if (hovered)
        {
            Pointed(item);
        }

        var box = new ListBox { Items = { item }, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.Classes.Add(list);
        return box;
    }

    private static BoxedTable Details() => new()
    {
        Tag = "stretch",
        Content = new GroupedRows
        {
            Children =
            {
                new FieldRow { Classes = { "boxed" }, Label = "Location", Content = Text("Folders › Host", "cell") },
                new FieldRow { Classes = { "boxed" }, Label = "Created", Content = Text("12 Aug 2025", "cell") },
            },
        },
    };

    // The item pane holds its field rows in the fields' frame inside the scroller.
    private static ScrollViewer FieldRows(params Control[] rows)
    {
        var grouped = new GroupedRows();
        grouped.Children.AddRange(rows);
        var fields = new Border { Child = grouped };
        fields.Classes.Add("fields");
        var scroller = new ScrollViewer { Content = fields, Tag = "stretch", VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroller.Classes.Add("item-rows");

        // The item pane's own patterns, which EntriesView includes rather than the app, draw a row's editor bare.
        scroller.Styles.Add(new StyleInclude(new Uri("avares://keypaste-app/")) { Source = new Uri("avares://keypaste-app/Theme/Patterns/ItemSheet.axaml") });
        return scroller;
    }

    // A field's row as the item pane builds a username's or a password's: its label, then its value's cell.
    private static FieldRow Row(string label, Control value, bool editing = false)
    {
        var row = new FieldRow { Label = label, Content = value };
        row.Classes.Add("item-field");
        row.Classes.Set("editing", editing);
        return row;
    }

    // Use the pane's Tags row with its own input, commands and project safeguards.
    private sealed class TagSample : Decorator, IDisposable
    {
        private readonly TempVault _file = new();
        private readonly UnlockedScreens _screens;

        internal TagSample()
        {
            _screens = new UnlockedScreens(_file.Path_, TempVault.Password, home: _file.Home);
            var item = _screens.Open(new EntryName(string.Empty, "example"));
            item.EditCommand.Execute(Desktop.ViewModels.Items.NewItemField.Tags);
            item.DraftTag = "work";
            item.AddTagCommand.Execute(null);

            var pane = new EntriesView().FindControl<ContentControl>("EntryPane")!;
            var detail = pane.DataTemplates.Single(template => template.Match(item)).Build(item)!;
            var row = detail.GetLogicalDescendants().OfType<FieldRow>().Single(field => field.Name == "TagsRow");
            ((GroupedRows)row.Parent!).Children.Remove(row);
            row.DataContext = item;
            Focused(row.GetLogicalDescendants().OfType<AutoCompleteBox>().Single());
            Child = FieldRows(row);
            Tag = "stretch";
        }

        public void Dispose()
        {
            _screens.Dispose();
            _file.Dispose();
        }
    }

    // A plain value at rest, selectable, with its hover button Copy.
    private static CopyableValue Plain(string value) => new()
    {
        Words = true,
        Subject = "Username",
        Content = new SelectableValueText { Text = value, Classes = { "value" }, VerticalAlignment = VerticalAlignment.Center },
    };

    // A stored secret at rest: its fixed 12 dots, with its hover buttons Reveal and Copy.
    private static CopyableValue Masked() => new()
    {
        Words = true,
        Masked = true,
        Subject = "Password",
        Content = new RevealedValue { MaskedLength = 12 },
    };

    // A value being edited in place, holding the keyboard, and the line that says why it couldn't be kept when it couldn't.
    private static Control Editor(string value, string? problem)
    {
        var input = Focused(new UsernameBox { Text = value, Classes = { "bare" }, ListsAsTyped = true });
        var row = Row("Username", new FieldCell { Content = input, Classes = { "in-place" } }, editing: true);
        if (problem is null)
        {
            return row;
        }

        row.SetValue(DataValidationErrors.HasErrorsProperty, true);
        return new StackPanel { Children = { row, new ContentControl { Classes = { "item-field-problem" }, Content = problem } } };
    }

    // A menu as a button opens it: its rows, a separator where a row has no words, and each row's class, such as danger, or the pointer on it.
    private static MenuFlyoutPresenter Menu(params (string? Header, string? Look)[] rows)
    {
        // Alone in its cell, it needs none of the room a popup leaves for its shadow.
        var menu = new MenuFlyoutPresenter();
        foreach (var (header, look) in rows)
        {
            if (header is null)
            {
                menu.Items.Add(new Separator());
                continue;
            }

            var item = new MenuItem { Header = header };
            if (look is not null)
            {
                item.Classes.Add(look);
            }

            menu.Items.Add(item);
        }

        return menu;
    }

    // DESIGN's tag, the TagChip part, in its tone.
    private static TagChip Chip(string text, string? tone = null)
    {
        var chip = new TagChip { Content = text };

        if (tone is not null)
        {
            chip.Classes.Add(tone);
        }

        return chip;
    }

    // Marks a part to take keyboard focus once its window shows, which is what draws the theme's focus look.
    private static T Focused<T>(T control) where T : Control
    {
        control.Classes.Add(_focused);
        return control;
    }

    // Marks a part for the pointer to rest on once its window shows, so it draws what hovering draws, as a person's pointer does.
    private static T Pointed<T>(T control) where T : Control
    {
        control.Classes.Add(_pointed);
        return control;
    }

    // The part, or the control inside it, marked to take the keyboard or the pointer.
    private static Control? Marked(Control part, string mark) =>
        part.Classes.Contains(mark) ? part : part.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Classes.Contains(mark));

    private static T Disabled<T>(T control) where T : Control
    {
        control.IsEnabled = false;
        return control;
    }
}
