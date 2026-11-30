using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace WorkingTimeChecker.Gui.ViewModels;

public sealed partial class CredentialSettingsViewModel : ObservableObject
{
    [ObservableProperty]
    private string? appsId;

    [ObservableProperty]
    private string? dnDevId;

    [ObservableProperty]
    private string? geniieId;

    [ObservableProperty]
    private string? rocketChatUserId;

    public event Action? RefreshRequested;
    public event Action? SaveRequested;
    public event Action? CloseRequested;

    [RelayCommand]
    private void Refresh()
    {
        RefreshRequested?.Invoke();
    }

    [RelayCommand]
    private void Save()
    {
        SaveRequested?.Invoke();
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke();
    }
}
