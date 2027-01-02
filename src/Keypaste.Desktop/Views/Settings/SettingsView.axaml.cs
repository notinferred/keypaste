using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Sheets;

namespace Keypaste.Desktop.Views.Settings;

internal sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);

        var created = this.FindControl<MaskedInput>("AccessNewPassword")!;
        created.Submitted += (_, _) => this.FindControl<MaskedInput>("AccessConfirmPassword")?.Focus();

        // Text size is the interface's zoom, which View › Zoom in and Zoom out also set and the window keeps.
        _textSize = this.FindControl<ComboBox>("TextSize")!;
        _textSize.ItemsSource = _textSizes;
        _textSize.SelectionChanged += (_, _) =>
        {
            if (_textSize.SelectedItem is TextSizeChoice choice && choice.Percent != InterfaceZoom.Percent)
            {
                InterfaceZoom.Set(choice.Percent);
            }
        };
        ShowZoom();

        Reads("ReadTerms", () => LegalText.Terms);
        Reads("ReadPrivacy", () => LegalText.Privacy);
        Reads("ReadLicences", () => LegalText.Licences);
    }

    private readonly LegalTextOpener _texts = new();

    private void Reads(string row, Func<LegalText> text)
    {
        var button = this.FindControl<Button>(row)!;
        button.Click += (_, _) => _texts.Open(button, text());
    }

    // Removing a row takes the keyboard's place with it, so the next site's Remove gets it, or the last one's.
    private void OnRemovingNeverSave(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsKeyboardFocusWithin: true } button || !button.Classes.Contains(":focus-visible"))
        {
            return;
        }

        var list = this.FindControl<ItemsControl>("NeverSaveList")!;
        var place = list.Items.IndexOf(button.DataContext);
        Dispatcher.UIThread.Post(
            () => list.ContainerFromIndex(Math.Min(place, list.ItemCount - 1))?.GetVisualDescendants().OfType<Button>().FirstOrDefault()?.Focus(NavigationMethod.Tab),
            DispatcherPriority.Background);
    }

    // Reset goes once nothing differs, so the first limit gets the keyboard it held.
    private void OnResettingRequestLimits(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsKeyboardFocusWithin: true } button)
        {
            var isShown = button.Classes.Contains(":focus-visible");
            this.FindControl<ItemsControl>("RequestLimitRows")!.GetVisualDescendants().OfType<ComboBox>().First().Focus(isShown ? NavigationMethod.Tab : NavigationMethod.Pointer);
        }
    }

    /// <summary>Text size's choices: every zoom step, the first named Default; read each time a screen opens, so it shows the language in force.</summary>
    private readonly IReadOnlyList<TextSizeChoice> _textSizes = TextSizes();

    internal static IReadOnlyList<TextSizeChoice> TextSizes() =>
        [.. InterfaceZoom.Steps.Select(percent => new TextSizeChoice(
            percent,
            percent == WindowLayout.ActualSizePercent ? Keypaste.Desktop.Resources.Strings.TextSizeDefault : (percent / 100d).ToString("P0", CultureInfo.CurrentCulture)))];

    private readonly ComboBox _textSize;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        InterfaceZoom.Changed += ShowZoom;
        ShowZoom();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        InterfaceZoom.Changed -= ShowZoom;
        base.OnDetachedFromVisualTree(e);
        _texts.Close();
    }

    private void ShowZoom() => _textSize.SelectedItem = _textSizes.FirstOrDefault(choice => choice.Percent == InterfaceZoom.Percent);

    // Change's menu: the keys offered, and Off, each choosing itself, the keys in force marked; read as it opens, so it lists what the shortcut offers now.
    private void OnSearchShortcutMenuOpening(object? sender, EventArgs e)
    {
        if (sender is MenuFlyout menu && DataContext is SettingsViewModel settings)
        {
            menu.ItemsSource = settings.SearchShortcutChoices.Select(choice => new MenuItem
            {
                Header = choice.Label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = Equals(choice, settings.SearchShortcutChoice),
                Command = settings.ChooseSearchShortcutCommand,
                CommandParameter = choice,
            }).ToList();
        }
    }
}
