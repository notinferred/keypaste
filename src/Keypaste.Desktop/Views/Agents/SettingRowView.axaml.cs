using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>One row of an agent's settings: a button that opens the menu of its choices, or does what the row does where it has none, and one that opens the rows inside it.</summary>
internal sealed partial class SettingRowView : UserControl
{
    private readonly Button _button;
    private readonly ButtonMenu _menu;
    private AgentSettingRow? _row;

    public SettingRowView()
    {
        AvaloniaXamlLoader.Load(this);
        _button = this.FindControl<Button>("Setting")!;
        _menu = (ButtonMenu)_button.Flyout!;

        // Before the menu reads them, so what a change comes to is worked out for the one row that is asked.
        _menu.Opening += (_, _) => (_menu.ItemsSource, _menu.Says) = (_row?.Choices, _row?.MenuName);
        DataContextChanged += (_, _) =>
        {
            _row?.PropertyChanged -= OnRowChanged;
            _row = DataContext as AgentSettingRow;
            _row?.PropertyChanged += OnRowChanged;
            Offer();
        };
    }

    /// <summary>Takes the keyboard on the row's answer, or in its menu.</summary>
    /// <param name="opensMenu">Whether to open the menu, where it has one.</param>
    internal void TakeKeyboard(bool opensMenu)
    {
        _button.Focus(NavigationMethod.Tab);

        if (opensMenu)
        {
            _button.Flyout?.ShowAt(_button);
        }
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Offer();

    // A button with a menu opens it on any press, also an empty one.
    private void Offer()
    {
        var answers = _row is { HasSigns: true };
        _menu.FlyoutPresenterClasses.Set("answers", answers);
        _menu.Gap = (double)Application.Current!.FindResource(answers ? "KpAccessAnswersMenuGap" : "KpAccessMenuGap")!;
        _button.Flyout = _row is { HasMenu: true } ? _menu : null;
    }
}
