using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RSS_II_RGB.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    // Raised for a change of the content or of the window's size as well.
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
        => MoreBelow.IsVisible = Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y > 8;

    private void OnMoreBelow(object? sender, RoutedEventArgs e)
        => Scroller.Offset = new Vector(Scroller.Offset.X, Scroller.Offset.Y + Scroller.Viewport.Height * 0.8);

    private void OnOpenZoneEditor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var editor = new ZoneEditorWindow { DataContext = new ZoneEditorViewModel(vm.Controller, vm.Settings) };
            editor.Show(this);
        }
    }

    private async void OnImportGif(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            await vm.ImportGifAsync(this); // never throws
        }
    }
}
