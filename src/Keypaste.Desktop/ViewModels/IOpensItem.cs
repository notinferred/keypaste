namespace Keypaste.Desktop.ViewModels;

/// <summary>A Security row whose press opens its item.</summary>
internal interface IOpensItem
{
    /// <summary>Shows the row's item in Items, which pressing the row does.</summary>
    RelayCommand OpenCommand { get; }
}
