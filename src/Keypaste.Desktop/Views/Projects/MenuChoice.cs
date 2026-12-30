using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One row of the menu a project's name opens: its icon, its name in the monospace and, at the end, a check on the one open.</summary>
internal static class MenuChoice
{
    /// <summary>Makes the row.</summary>
    /// <param name="control">The row's name, which finds it in the menu.</param>
    /// <param name="words">What it is called, sanitized.</param>
    /// <param name="icon">Its kind's icon, or null for none.</param>
    /// <param name="isOpen">Whether it is the one in view.</param>
    /// <param name="open">Opens it.</param>
    /// <param name="state">What is said after its name, or null.</param>
    internal static MenuItem Of(string control, string words, string? icon, bool isOpen, RelayCommand open, Control? state = null)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Classes = { "menu-choice-row" } };
        header.Children.Add(new TextBlock { Text = words, Classes = { "mono" }, TextTrimming = TextTrimming.CharacterEllipsis });

        if (state is not null)
        {
            Grid.SetColumn(state, 1);
            header.Children.Add(state);
        }

        if (isOpen)
        {
            var end = new KpIcon { Classes = { "choice-check" } };
            Grid.SetColumn(end, 2);
            header.Children.Add(end);
        }

        var item = new MenuItem { Name = control, Classes = { "no-keys" }, Header = header, Icon = icon is null ? null : new KpIcon { Icon = icon }, IsChecked = isOpen, Command = open };
        AutomationProperties.SetName(item, words);

        if (isOpen)
        {
            AutomationProperties.SetItemStatus(item, Strings.Chosen);
        }

        return item;
    }
}
