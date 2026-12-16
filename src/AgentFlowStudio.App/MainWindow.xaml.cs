using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AgentFlowStudio.App.ViewModels;

namespace AgentFlowStudio.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb)
        {
            tb.ScrollToEnd();
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.SavePersistedSettings();
    }
}
