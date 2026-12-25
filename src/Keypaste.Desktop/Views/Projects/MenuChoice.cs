using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One row of the menu a project's or a stage's name opens: its icon, its name in the monospace and, at the end, a check on the one open or what is particular to it.</summary>
internal static class MenuChoice
{
    /// <summary>Makes the row.</summary>
    /// <param name="control">The row's name, which finds it in the menu.</param>
    /// <param name="words">What it is called, sanitized.</param>
    /// <param name="icon">Its kind's icon.</param>
    /// <param name="isOpen">Whether it is the one in view.</param>
    /// <param name="open">Opens it.</param>
    /// <param name="state">What a row not in view says at its end, or empty.</param>
    internal static MenuItem Of(string control, string words, string icon, bool isOpen, RelayCommand open, string state = "")
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Classes = { "menu-choice-row" } };
        header.Children.Add(new TextBlock { Text = words, Classes = { "mono" }, TextTrimming = TextTrimming.CharacterEllipsis });
        Control? end = isOpen ? new KpIcon { Classes = { "choice-check" } } : state.Length > 0 ? new TextBlock { Text = state, Classes = { "state" } } : null;

        if (end is not null)
        {
            Grid.SetColumn(end, 1);
            header.Children.Add(end);
        }

        var item = new MenuItem { Name = control, Classes = { "no-keys" }, Header = header, Icon = new KpIcon { Icon = icon }, IsChecked = isOpen, Command = open };
        AutomationProperties.SetName(item, state.Length > 0 ? $"{words}, {state}" : words);

        if (isOpen)
        {
            AutomationProperties.SetItemStatus(item, Strings.Chosen);
        }

        return item;
    }
}
