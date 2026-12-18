using Avalonia.Automation;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The labelled-fields check: a choice at the end of a boxed table's row, past a description, is labelled when its row's label is linked to
/// it as its name or by LabeledBy, and unlabelled when the row's label is only near it in the row, or when no label is anywhere near.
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

    [Fact]
    public Task A_choice_right_after_its_rows_label_stays_labelled_unlinked() => HeadlessSession.On(() =>
    {
        var choice = new ComboBox { Width = 120 };
        AutomationProperties.SetName(choice, "Days");
        var row = new FieldRow { Classes = { "boxed" }, Label = _name, Content = choice, Width = 760 };
        var window = new Window { Width = 800, Height = 200, Content = new Border { Classes = { "boxed-table" }, Child = row } };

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
        return new Window { Width = 800, Height = 200, Content = new Border { Classes = { "boxed-table" }, Child = row } };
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
