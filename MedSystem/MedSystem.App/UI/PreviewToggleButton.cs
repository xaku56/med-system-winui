using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace MedSystem.App.UI;

public sealed class PreviewToggleButton : ToggleButton
{
    private MainWindow? _window;

    public PreviewToggleButton()
    {
        Content = new SymbolIcon(Symbol.OpenPane);
        CornerRadius = new CornerRadius(4);
        Padding = new Thickness(9, 5, 9, 5);
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(this, "Правая панель предпросмотра");
        ToolTipService.SetToolTip(this, "Предпросмотр");
        Loaded += PreviewToggle_Loaded;
        Unloaded += PreviewToggle_Unloaded;
        Click += (_, _) =>
        {
            if (_window is { } window)
            {
                window.SetPreviewOpen(IsChecked == true);
                Sync(window.IsPreviewOpen);
            }
        };
    }

    private void PreviewToggle_Loaded(object sender, RoutedEventArgs args)
    {
        if (_window == null && App.CurrentWindow is MainWindow window)
        {
            _window = window;
            window.PreviewVisibilityChanged += Sync;
            Sync(window.IsPreviewOpen);
        }
    }

    private void PreviewToggle_Unloaded(object sender, RoutedEventArgs args)
    {
        if (_window is { } window)
            window.PreviewVisibilityChanged -= Sync;
        _window = null;
    }

    private void Sync(bool isOpen) => IsChecked = isOpen;
}
