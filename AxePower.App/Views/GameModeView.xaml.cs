using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AxePower.App.Views;

public partial class GameModeView : UserControl
{
    public GameModeView()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && DataContext is ViewModels.GameModeViewModel { IsAnySectionMaximized: true } vm)
            {
                vm.CloseMaximizedPanelCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    private void LiveTelemetry_Click(object sender, RoutedEventArgs e)
    {
        Services.SystemToolLauncher.OpenTaskManagerPerformance();
    }

    private void DeviceManager_Click(object sender, RoutedEventArgs e)
    {
        Services.SystemToolLauncher.OpenDeviceManager();
    }

    private void MaximizedBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender) && DataContext is ViewModels.GameModeViewModel vm)
            vm.CloseMaximizedPanelCommand.Execute(null);
    }

    private void LibraryScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer scv)
        {
            if ((e.Delta < 0 && scv.VerticalOffset >= scv.ScrollableHeight) ||
                (e.Delta > 0 && scv.VerticalOffset <= 0) ||
                scv.ScrollableHeight <= 0)
            {
                e.Handled = true;
                var eventArg = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = sender
                };
                var parent = (UIElement?)scv.Parent;
                parent?.RaiseEvent(eventArg);
            }
        }
    }
}
