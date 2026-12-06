using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace GamerUtilityTool.Views;

/// <summary>
/// Dashboard window. Because the app is tray-first, the X button only HIDES the
/// window — the process keeps running in the background. Custom chrome (the
/// window is borderless) is handled by the title-bar event hooks below.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e)
        => Hide();

    /// <summary>Intercept the close so we hide to tray instead of terminating.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }
}
