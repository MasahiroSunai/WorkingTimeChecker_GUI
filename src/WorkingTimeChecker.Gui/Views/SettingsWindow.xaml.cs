using System.Windows;
using WorkingTimeChecker.Gui.ViewModels;

namespace WorkingTimeChecker.Gui;

/// <summary>
/// config.yamlの設定を編集し、
/// 検証・バックアップ後に保存する画面です。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsWindowViewModel _viewModel;

    /// <summary>
    /// 設定が正常に保存されたかを取得します。
    /// </summary>
    public bool SettingsSaved => _viewModel.SettingsSaved;

    /// <summary>
    /// 指定されたconfig.yamlを編集する設定画面を初期化します。
    /// </summary>
    /// <param name="configPath">編集するconfig.yamlのパスです。</param>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    public SettingsWindow(string configPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        InitializeComponent();

        _viewModel = new SettingsWindowViewModel(configPath);
        _viewModel.CloseRequested += Close;
        DataContext = _viewModel;
    }
}
