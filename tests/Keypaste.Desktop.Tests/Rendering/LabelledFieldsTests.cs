using Avalonia.Automation;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The labelled-fields check: a choice at the end of a boxed table's row, past a description, is labelled when its row's label is linked to
/// it as its name or by LabeledBy, as is a number past its slider in a grid's row, and unlabelled when the row's label is only near it in the row, or when no label is anywhere near.
/// </summary>
[Trait("Level", "UI")]
public sealed class LabelledFieldsTests
{
    private const string _name = "Remind me before an item expires";

    [Fact]
    public Task A_choice_named_by_its_rows_label_past_a_description_is_labelled() => HeadlessSession.On(() =>
        Assert.Empty(Problems(Row(choice => AutomationProperties.SetName(choice, _name)))));

    [Fact]
    public Task A_choice_labelled_by_a_label_in_its_row_past_a_description_is_labelled() => HeadlessSession.On(() =>
    {
        var linked = new TextBlock { Text = "Days before", Classes = { "label" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        Assert.Empty(Problems(Row(choice => AutomationProperties.SetLabeledBy(choice, linked), linked)));
    });

    [Fact]
    public Task A_choice_whose_rows_label_is_not_linked_to_it_is_not_labelled() => HeadlessSession.On(() =>
    {
        var problems = Problems(Row(choice => AutomationProperties.SetName(choice, "Days")));

        Assert.Equal(["the field Days has no label above it or beside it"], problems);
    });

    [Fact]
    public Task A_label_in_its_row_that_is_not_linked_to_the_field_does_not_label_it() => HeadlessSession.On(() =>
    {
        var other = new TextBlock { Text = "Days before", Classes = { "label" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        Assert.Equal(["the field Days has no label above it or beside it"], Problems(Row(choice => AutomationProperties.SetName(choice, "Days"), other)));
    });

    /// <summary>A sheet's boxed row's label names the choice at the row's end only by its own words, and never one in the next row.</summary>
    [Theory]
    [InlineData("Expires", "Views", false)]
    [InlineData("Days", "Views", true)]
    [InlineData("Views", "Expires", true)]
    [InlineData(null, "Views", true)]
    public Task A_sheets_row_labels_the_choice_at_its_end_only_by_its_own_words(string? first, string second, bool unlabelled) => HeadlessSession.On(() =>
    {
        static FieldRow SheetRow(string label, string? name)
        {
            var choice = new ComboBox { Width = 120, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
            AutomationProperties.SetName(choice, name);
            return new FieldRow { Classes = { "boxed" }, Label = label, Content = choice };
        }

        var rows = new GroupedRows { Children = { SheetRow("Expires", first), SheetRow("Views", second) } };
        var problems = Problems(new Window { Width = 800, Height = 200, Content = new BoxedTable { Content = rows } });

        Assert.Equal(unlabelled, problems.Contains($"the field {first ?? nameof(ComboBox)} has no label above it or beside it"));
    });

    /// <summary>A number past its slider is labelled by the grid row's label only as its name, and never by a label in another row.</summary>
    [Theory]
    [InlineData("Length", 0, false)]
    [InlineData("Words", 0, true)]
    [InlineData(null, 0, true)]
    [InlineData("Length", 1, true)]
    public Task A_number_past_its_slider_is_labelled_only_by_its_own_name_in_its_row(string? name, int labelRow, bool unlabelled) => HeadlessSession.On(() =>
    {
        var label = new TextBlock { Text = "Length", Classes = { "label" } };
        var slider = new Slider();
        var number = new NumericUpDown { Width = 80 };
        AutomationProperties.SetName(number, name);
        Grid.SetRow(label, labelRow);
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(number, 2);
        var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto"), RowDefinitions = new("40,40"), Children = { label, slider, number } };

        Assert.Equal(
            unlabelled ? [$"the field {name ?? nameof(NumericUpDown)} has no label above it or beside it"] : [],
            Problems(new Window { Width = 400, Height = 200, Content = grid }));
    });

    /// <summary>A name typed where it reads needs no label drawn, and still needs one said.</summary>
    [Theory]
    [InlineData("Project name", 0)]
    [InlineData(null, 1)]
    public Task A_name_edited_in_place_is_labelled_only_when_a_screen_reader_is_told_what_it_is(string? name, int problems) => HeadlessSession.On(() =>
    {
        var box = new TextBox { Text = "billing" };
        AutomationProperties.SetName(box, name);

        Assert.Equal(problems, Problems(new Window { Content = new Border { Classes = { "name-line" }, Child = box } }).Count);
    });

    [Fact]
    public Task A_choice_with_no_label_near_and_none_linked_is_not_labelled() => HeadlessSession.On(() =>
    {
        var choice = new ComboBox { Width = 120 };
        AutomationProperties.SetName(choice, _name);
        var window = new Window { Width = 800, Height = 200, Content = new StackPanel { Children = { new TextBlock { Text = "Lists the item in Security" }, choice } } };

        try
        {
            window.Show();
            WindowInput.Drain();
            Assert.Equal([$"the field {_name} has no label above it or beside it"], LabelledFields.Problems(window).ToList());
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public Task A_cards_question_labels_only_the_field_linked_to_it(bool isLinked, int problems) => HeadlessSession.On(() =>
    {
        var question = new TextBlock { Classes = { "agent-card-question" }, Text = "Add STRIPE_KEY" };
        var field = new TextBox { Width = 200 };
        AutomationProperties.SetName(field, _name);

        if (isLinked)
        {
            AutomationProperties.SetLabeledBy(field, question);
        }

        Assert.Equal(problems, Problems(new Window { Width = 400, Height = 200, Content = new StackPanel { Children = { question, field } } }).Count);
    });

    [Fact]
    public Task A_choice_right_after_its_rows_label_stays_labelled_unlinked() => HeadlessSession.On(() =>
    {
        var choice = new ComboBox { Width = 120 };
        AutomationProperties.SetName(choice, "Days");
        var row = new FieldRow { Classes = { "boxed" }, Label = _name, Content = choice, Width = 760 };
        var window = new Window { Width = 800, Height = 200, Content = new BoxedTable { Content = row } };

        try
        {
            window.Show();
            WindowInput.Drain();
            Assert.Empty(LabelledFields.Problems(window));
        }
        finally
        {
            window.Close();
        }
    });

    // A boxed table's row: its label, a description in the value column, and the choice at the row's end.
    private static Window Row(Action<ComboBox> link, TextBlock? inRow = null)
    {
        var choice = new ComboBox { Width = 120 };
        link(choice);
        var description = new StackPanel { Children = { new TextBlock { Text = "Lists the item in Security" } } };

        if (inRow is not null)
        {
            description.Children.Add(inRow);
        }

        var row = new FieldRow { Classes = { "boxed" }, Label = _name, Content = description, Actions = choice, Width = 760 };
        return new Window { Width = 800, Height = 200, Content = new BoxedTable { Content = row } };
    }

    private static List<string> Problems(Window window)
    {
        try
        {
            window.Show();
            WindowInput.Drain();
            return [.. LabelledFields.Problems(window)];
        }
        finally
        {
            window.Close();
        }
    }
}
