using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace WorkingTimeChecker.Gui.ViewModels;

/// <summary>
/// 認証情報設定画面の入力値と操作要求を管理します。
/// </summary>
public sealed partial class CredentialSettingsViewModel : ObservableObject
{
    [ObservableProperty]
    private string? dnDevId;

    [ObservableProperty]
    private string? geniieId;

    [ObservableProperty]
    private string? rocketChatUserId;

    /// <summary>登録状態の再取得が要求されたときに発生します。</summary>
    public event Action? RefreshRequested;

    /// <summary>入力された認証情報の保存が要求されたときに発生します。</summary>
    public event Action? SaveRequested;

    /// <summary>画面を閉じることが要求されたときに発生します。</summary>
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
