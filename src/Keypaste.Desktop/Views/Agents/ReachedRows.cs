using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>Has a page bring the person to the rows its model marked, once it is drawn: a page opened for them is made only afterwards.</summary>
internal static class ReachedRows
{
    /// <param name="page">The page's view.</param>
    /// <param name="bringIn">Brings the person to what the model reached, if anything.</param>
    internal static void Follow(Control page, Action bringIn)
    {
        INotifyPropertyChanged? model = null;
        page.Loaded += (_, _) => Queue();
        page.DataContextChanged += (_, _) =>
        {
            model?.PropertyChanged -= OnChanged;
            model = page.DataContext as INotifyPropertyChanged;
            model?.PropertyChanged += OnChanged;
            Queue();
        };

        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AgentAccessViewModel.Reached))
            {
                Queue();
            }
        }

        // After the page is first drawn: until then a long table has only part of its height, and the next layout would scroll back.
        void Queue() => Dispatcher.UIThread.Post(
            () =>
            {
                if (page.IsEffectivelyVisible && page.IsLoaded)
                {
                    bringIn();
                }
            },
            DispatcherPriority.Background);
    }
}
