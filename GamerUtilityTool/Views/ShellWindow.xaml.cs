using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace GamerUtilityTool.Views;

/// <summary>
/// The new Krypt-style shell window (sidebar + page content). Built parallel to
/// <see cref="MainWindow"/>; DataContext is a ShellViewModel set by the composition
/// root. Like the rest of the app it is tray-first, so the close button only hides.
/// </summary>
public partial class ShellWindow : Window
{
    public ShellWindow()
    {
        InitializeComponent();
        // Drive the shell's live work from window visibility: a hidden window does
        // nothing (timers stopped, telemetry released) so it never costs performance.
        IsVisibleChanged += (_, _) =>
        {
            (DataContext as ViewModels.ShellViewModel)?.SetActive(IsVisible);
            // Back to the tray: drop the cached views of pages not on screen, so the
            // hidden dashboard doesn't hold every visited page in RAM.
            if (!IsVisible) Pages.TrimCache();
        };
        // Easter egg: Ctrl+F11 reveals the hidden Server Mode entry.
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            (DataContext as ViewModels.ShellViewModel)?.RevealServerMode();
            e.Handled = true;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    // Tray app: closing just hides the window; the process keeps running.
    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    private void Github_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/EpicSkydex") { UseShellExecute = true });
        }
        catch (Exception ex) { Trace.WriteLine($"[Shell] GitHub open failed: {ex.Message}"); }
    }
}
