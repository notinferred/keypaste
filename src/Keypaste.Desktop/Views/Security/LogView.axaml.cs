using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Security;

/// <summary>
/// The activity log's view.
/// </summary>
/// <remarks>
/// Everything this screen does — reading the log, checking the chain, deciding what to say about a
/// file that is not there — belongs to <see cref="ViewModels.Security.LogViewModel"/>, which is where it can be
/// tested without a display.
/// </remarks>
internal sealed partial class LogView : UserControl
{
    public LogView() => AvaloniaXamlLoader.Load(this);
}
