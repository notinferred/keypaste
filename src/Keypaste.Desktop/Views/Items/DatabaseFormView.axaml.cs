using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.Views.Items;

/// <summary>A database's connection as New and Edit fill it in (<see cref="DatabaseForm"/>). A host or port is judged once its box is left.</summary>
internal sealed partial class DatabaseFormView : UserControl
{
    /// <summary>Whether a line of New's list is Another database, which stands apart from those keypaste knows.</summary>
    public static readonly IValueConverter IsAnother = new FuncValueConverter<string?, bool>(name => name == Strings.AnotherDatabase);

    public DatabaseFormView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<TextBox>("DatabaseHost")!.LostFocus += (_, _) => (DataContext as DatabaseForm)?.HostLeft();
        this.FindControl<TextBox>("DatabasePort")!.LostFocus += (_, _) => (DataContext as DatabaseForm)?.PortLeft();
        this.FindControl<MaskedInput>("DatabaseOptions")!.LostFocus += (_, _) => (DataContext as DatabaseForm)?.OptionsLeft();
        this.FindControl<ItemsControl>("DatabaseChoiceList")!.KeyDown += MoveInChoices;
    }

    // Arrows go up and down the list, and a letter to the next name that starts with it, as in a menu.
    private void MoveInChoices(object? sender, KeyEventArgs e)
    {
        List<Button> choices = [.. ((ItemsControl)sender!).GetVisualDescendants().OfType<Button>()];
        var at = choices.FindIndex(choice => choice.IsFocused);
        var next = e.Key switch
        {
            Key.Down => at + 1,
            Key.Up => at - 1,
            >= Key.A and <= Key.Z => Enumerable.Range(1, choices.Count).Select(step => (at + step) % choices.Count).FirstOrDefault(to => ((string)choices[to].CommandParameter!).StartsWith(e.Key.ToString(), StringComparison.OrdinalIgnoreCase), at),
            _ => at,
        };

        if (next != at && next >= 0 && next < choices.Count)
        {
            choices[next].Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    /// <summary>Gives the keyboard to the first database of New's list.</summary>
    internal void FocusChoices() => this.FindControl<ItemsControl>("DatabaseChoiceList")!.GetVisualDescendants().OfType<Button>().FirstOrDefault(choice => choice.IsEffectivelyVisible)?.Focus(NavigationMethod.Tab);

    /// <summary>Gives the keyboard to the row Save refused.</summary>
    internal void Focus(DatabaseProblem problem)
    {
        if (problem == DatabaseProblem.OtherSsl)
        {
            this.FindControl<MaskedInput>("DatabaseOptions")?.Editor?.Focus();
            return;
        }

        this.FindControl<TextBox>(problem == DatabaseProblem.Port ? "DatabasePort" : "DatabaseHost")?.Focus();
    }
}
