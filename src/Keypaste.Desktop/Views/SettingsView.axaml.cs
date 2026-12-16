using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);

        var current = this.FindControl<MaskedInput>("CurrentPassword")!;
        current.CharacterTyped += (_, c) => Access?.TypeCurrent(c);
        current.BackspacePressed += (_, _) => Access?.BackspaceCurrent();
        current.ClearRequested += (_, _) => Access?.ClearCurrent();
        current.Pasting = () => Access?.PasteCurrentAsync() ?? Task.CompletedTask;

        var created = this.FindControl<MaskedInput>("AccessNewPassword")!;
        created.CharacterTyped += (_, c) => Access?.TypeNew(c);
        created.BackspacePressed += (_, _) => Access?.BackspaceNew();
        created.ClearRequested += (_, _) => Access?.ClearNew();
        created.Submitted += (_, _) => this.FindControl<MaskedInput>("AccessConfirmPassword")?.Focus();
        created.Pasting = () => Access?.PasteNewAsync() ?? Task.CompletedTask;

        var confirm = this.FindControl<MaskedInput>("AccessConfirmPassword")!;
        confirm.CharacterTyped += (_, c) => Access?.TypeConfirm(c);
        confirm.BackspacePressed += (_, _) => Access?.BackspaceConfirm();
        confirm.ClearRequested += (_, _) => Access?.ClearConfirm();
        confirm.Pasting = () => Access?.PasteConfirmAsync() ?? Task.CompletedTask;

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
    }

    private void ShowZoom() => _textSize.SelectedItem = _textSizes.FirstOrDefault(choice => choice.Percent == InterfaceZoom.Percent);

    private VaultAccessViewModel? Access => (DataContext as SettingsViewModel)?.Access;
}

/// <summary>One of Text size's choices: a zoom step and its words.</summary>
internal sealed record TextSizeChoice(int Percent, string Label)
{
    public override string ToString() => Label;
}
