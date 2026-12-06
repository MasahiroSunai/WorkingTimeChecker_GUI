using System.Windows;
using System.Windows.Controls;
using WorkingTimeChecker.Core.Application;
using WorkingTimeChecker.Gui.ViewModels;

namespace WorkingTimeChecker.Gui;

/// <summary>
/// 処理ステップの選択、実行、キャンセル、
/// 実行ログの確認を行うメイン画面です。
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    /// <summary>
    /// Runtime情報と起動ログを使用してメイン画面を初期化します。
    /// </summary>
    /// <param name="configCopied">
    /// 初期設定ファイルをコピーした場合はtrueです。
    /// </param>
    /// <param name="runtimeInstallResult">Runtimeの導入結果です。</param>
    /// <param name="startupMessages">起動処理中に記録されたメッセージです。</param>
    /// <exception cref="ArgumentNullException">
    /// runtimeInstallResultまたはstartupMessagesがnullの場合に発生します。
    /// </exception>
    public MainWindow(bool configCopied, RuntimeInstallResult runtimeInstallResult, IReadOnlyList<string> startupMessages)
    {
        ArgumentNullException.ThrowIfNull(runtimeInstallResult);
        ArgumentNullException.ThrowIfNull(startupMessages);

        InitializeComponent();

        _viewModel = new MainWindowViewModel();
        _viewModel.Initialize(runtimeInstallResult, configCopied, startupMessages);
        DataContext = _viewModel;

        Closing += MainWindow_Closing;
    }

    private void LogTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        LogTextBox.ScrollToEnd();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRunning)
        {
            MessageBox.Show(
                this,
                "処理の実行中は設定を変更できません。",
                "実行中",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var window = new SettingsWindow(ApplicationPaths.ConfigFilePath) { Owner = this };
        window.ShowDialog();

        if (window.SettingsSaved)
        {
            _viewModel.ReloadSettings();
            _viewModel.LogText += $"[{DateTime.Now:HH:mm:ss}] [OK] アプリ設定を保存して再読み込みしました。{Environment.NewLine}";
        }
    }

    private void CredentialSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRunning)
        {
            MessageBox.Show(
                this,
                "処理の実行中は認証情報を変更できません。",
                "実行中",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var window = new CredentialSettingsWindow { Owner = this };
        window.ShowDialog();
        _viewModel.LogText += $"[{DateTime.Now:HH:mm:ss}] [INFO] 認証情報の登録状態を更新しました。{Environment.NewLine}";
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_viewModel.IsRunning) return;

        var result = MessageBox.Show(
            this,
            "処理を実行中です。" + Environment.NewLine + "処理を中止して画面を閉じますか？",
            "終了確認",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        _viewModel.CleanupOnExit();
    }
}
