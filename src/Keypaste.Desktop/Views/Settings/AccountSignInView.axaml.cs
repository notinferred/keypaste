using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Settings;

/// <summary>Signing in to a keypaste account, in the Share sheet and in Settings › Account.</summary>
internal sealed partial class AccountSignInView : UserControl
{
    public AccountSignInView() => AvaloniaXamlLoader.Load(this);
}
