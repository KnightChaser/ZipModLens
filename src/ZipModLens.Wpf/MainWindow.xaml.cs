using System.Windows;
using ZipModLens.Wpf.ViewModels;

namespace ZipModLens.Wpf;

/// <summary>
/// Main application window hosting the MVVM shell and scan views.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }
}
