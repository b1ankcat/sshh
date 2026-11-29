using System.Windows;
using SshTunnels.ViewModels;

namespace SshTunnels.Views;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public SettingsWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
    }

    private void OnDoneClick(object sender, RoutedEventArgs e)
    {
        _viewModel.SaveNow();
        Close();
    }
}
