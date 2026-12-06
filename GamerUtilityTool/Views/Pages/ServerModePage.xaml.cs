using System.Windows;
using System.Windows.Controls;
using GamerUtilityTool.ViewModels;

namespace GamerUtilityTool.Views.Pages;

public partial class ServerModePage : UserControl
{
    public ServerModePage() => InitializeComponent();

    private void Enable_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServerModeViewModel vm) return;

        MessageBoxResult r = MessageBox.Show(
            "Switch to Dedicated Server Mode?\n\nThe app restarts into the lean server profile. " +
            "Everything it changes is backed up and fully reverted when you exit server mode.",
            "Server Mode", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

        if (r == MessageBoxResult.Yes) vm.Enable();
    }
}
