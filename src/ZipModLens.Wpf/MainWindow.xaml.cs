using System.Windows;
using ZipModLens.Wpf.ViewModels;

namespace ZipModLens.Wpf;

/// <summary>
/// Main application window hosting the MVVM shell and scan views.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        Closed += (_, _) => _viewModel.Dispose();
    }
}
