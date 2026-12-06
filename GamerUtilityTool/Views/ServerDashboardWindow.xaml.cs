using System.Windows;
using System.Windows.Input;

namespace GamerUtilityTool.Views;

/// <summary>The lean Server-Mode dashboard window. Tray-first: close hides, not exits.</summary>
public partial class ServerDashboardWindow : Window
{
    public ServerDashboardWindow() => InitializeComponent();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();
}
