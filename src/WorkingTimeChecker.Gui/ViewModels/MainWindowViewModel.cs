using CommunityToolkit.Mvvm.ComponentModel;

namespace WorkingTimeChecker.Gui.ViewModels;

public partial class MainWindowViewModel
    : ObservableObject
{
    [ObservableProperty]
    private string currentStep = "待機中";

    [ObservableProperty]
    private string targetMonth = "-";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRunning))]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    private bool isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    private bool hasConfigurationError;

    [ObservableProperty]
    private string logText = string.Empty;

    [ObservableProperty]
    private string executablePath = string.Empty;

    [ObservableProperty]
    private string runtimeVersion = "-";

    [ObservableProperty]
    private string executionModeText = "確認中";

    public bool IsNotRunning =>
        !IsRunning;

    public bool CanRun =>
        IsNotRunning &&
        !HasConfigurationError;
}
