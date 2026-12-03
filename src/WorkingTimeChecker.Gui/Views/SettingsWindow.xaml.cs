using System.Windows;
using WorkingTimeChecker.Gui.ViewModels;

namespace WorkingTimeChecker.Gui;

public partial class SettingsWindow : Window
{
    private readonly SettingsWindowViewModel _viewModel;

    public bool SettingsSaved => _viewModel.SettingsSaved;

    public SettingsWindow(string configPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        InitializeComponent();

        _viewModel = new SettingsWindowViewModel(configPath);
        _viewModel.CloseRequested += Close;
        DataContext = _viewModel;
    }
}
