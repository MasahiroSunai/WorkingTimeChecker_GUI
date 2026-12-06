using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using WorkingTimeChecker.Core.Application;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Salesforce;
using WorkingTimeChecker.Gui.Services;

namespace WorkingTimeChecker.Gui.ViewModels;

/// <summary>
/// メイン画面のステップ選択、設定検証、CLI実行、
/// キャンセル、ログ表示を管理します。
/// </summary>
public partial class MainWindowViewModel : ObservableObject
{
    private static readonly string[] StepOrder = [
        "ConfluenceDownload",
        "ExcelMacro",
        "WebAttendanceDownload",
        "WorkingTimeChecker",
        "SendMail",
        "CopyConfluence",
        "PostRocketChat"
    ];

    private readonly ConfigFileService _configFileService = new();
    private readonly SalesforceCliValidationService _salesforceCliValidationService =
        new();
    private readonly IDialogService _dialogService;
    private CancellationTokenSource? _cancellationTokenSource;
    private Process? _runningProcess;

    private string _publishDirectory = string.Empty;
    private string _executablePath = string.Empty;
    private string _configPath = string.Empty;
    private string _logDirectory = string.Empty;

    #region Observable Properties (状態・表示)

    [ObservableProperty]
    private string currentStep = "待機中";

    [ObservableProperty]
    private string targetMonth = "-";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRunning))]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    [NotifyCanExecuteChangedFor(nameof(RunSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    [NotifyCanExecuteChangedFor(nameof(RunSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(ValidateCommand))]
    private bool hasConfigurationError;

    [ObservableProperty]
    private string logText = string.Empty;

    [ObservableProperty]
    private string executablePath = string.Empty;

    [ObservableProperty]
    private string runtimeVersion = "-";

    [ObservableProperty]
    private string executionModeText = "確認中";

    /// <summary>処理を実行していない場合はtrueです。</summary>
    public bool IsNotRunning => !IsRunning;

    /// <summary>設定が有効で、処理を開始できる場合はtrueです。</summary>
    public bool CanRun => IsNotRunning && !HasConfigurationError;

    #endregion

    #region Observable Properties (各ステップの選択状態)

    [ObservableProperty]
    private bool isConfluenceDownloadSelected = true;

    [ObservableProperty]
    private bool isExcelMacroSelected = true;

    [ObservableProperty]
    private bool isWebAttendanceDownloadSelected = true;

    [ObservableProperty]
    private bool isWorkingTimeCheckerSelected = true;

    [ObservableProperty]
    private bool isSendMailSelected = true;

    [ObservableProperty]
    private bool isCopyConfluenceSelected = true;

    [ObservableProperty]
    private bool isPostRocketChatSelected = true;

    #endregion

    /// <summary>
    /// 指定されたダイアログサービスを使用して
    /// メイン画面のViewModelを初期化します。
    /// </summary>
    /// <param name="dialogService">
    /// ダイアログ表示サービスです。
    /// nullの場合は<see cref="WindowsDialogService"/>を使用します。
    /// </param>
    public MainWindowViewModel(IDialogService? dialogService = null)
    {
        _dialogService = dialogService ?? new WindowsDialogService();
    }

    /// <summary>
    /// 導入済みRuntimeとアプリケーションパスを設定し、
    /// 画面表示用の設定と起動ログを読み込みます。
    /// </summary>
    /// <param name="runtimeInstallResult">Runtimeの導入結果です。</param>
    /// <param name="configCopied">
    /// 初期設定ファイルをコピーした場合はtrueです。
    /// </param>
    /// <param name="startupMessages">起動処理中に記録されたメッセージです。</param>
    /// <exception cref="ArgumentNullException">
    /// runtimeInstallResultまたはstartupMessagesがnullの場合に発生します。
    /// </exception>
    public void Initialize(RuntimeInstallResult runtimeInstallResult, bool configCopied, IReadOnlyList<string> startupMessages)
    {
        ArgumentNullException.ThrowIfNull(runtimeInstallResult);
        ArgumentNullException.ThrowIfNull(startupMessages);

        ExecutablePath = runtimeInstallResult.CliExecutablePath;
        RuntimeVersion = runtimeInstallResult.RuntimeVersion;
        _executablePath = runtimeInstallResult.CliExecutablePath;
        _publishDirectory = Path.GetDirectoryName(_executablePath) ?? string.Empty;
        _configPath = ApplicationPaths.ConfigFilePath;
        _logDirectory = ApplicationPaths.LogDirectory;

        ReloadSettings();

        foreach (var message in startupMessages)
        {
            AppendLog(message);
        }

        AppendLog(configCopied
            ? "[OK] 初期設定をLocalAppDataへコピーしました。"
            : "[OK] LocalAppDataの既存設定を使用します。");

        var runtimeStatusText = runtimeInstallResult.Status switch
        {
            RuntimeInstallStatus.Installed => "初回インストール",
            RuntimeInstallStatus.Updated => "更新",
            RuntimeInstallStatus.AlreadyInstalled => "導入済みRuntimeを使用",
            _ => runtimeInstallResult.Status.ToString(),
        };

        AppendLog($"[OK] Runtimeバージョン: {runtimeInstallResult.RuntimeVersion}");
        AppendLog($"[OK] Runtime状態: {runtimeStatusText}");
        AppendLog($"[OK] CLI: {runtimeInstallResult.CliExecutablePath}");
        AppendLog($"[OK] 設定ファイル: {ApplicationPaths.ConfigFilePath}");
        AppendLog($"[OK] ログフォルダー: {ApplicationPaths.LogDirectory}");
    }

    #region Commands

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ValidateAsync()
    {
        SetRunningState(true);

        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            AppendLog("===== 設定検証開始 =====");

            var excelExitCode =
                await RunSingleProcessAsync(
                    [
                        "--only",
                        "ExcelMacro",
                        "--validate",
                    ],
                    "Excel設定検証",
                    _cancellationTokenSource.Token);

            if (excelExitCode != 0)
            {
                throw new InvalidOperationException($"Excel設定検証が失敗しました。終了コード: {excelExitCode}");
            }

            _cancellationTokenSource.Token.ThrowIfCancellationRequested();

            CurrentStep = "検証中: Salesforce";

            await _salesforceCliValidationService.ValidateAsync(_configPath, AppendLog, _cancellationTokenSource.Token);

            CurrentStep = "正常終了";
            AppendLog("===== [OK] 設定検証が完了しました =====");
            _dialogService.ShowInformation("Excel設定とSalesforce接続を確認しました。", "設定検証完了");
        }
        catch (OperationCanceledException)
        {
            CurrentStep = "キャンセル";
            AppendLog("[WARN] 設定検証をキャンセルしました。");
        }
        catch (Exception exception)
        {
            CurrentStep = "失敗";
            AppendLog($"[NG] {exception.Message}");
            _dialogService.ShowError(exception.Message, "設定検証エラー");
        }
        finally
        {
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            SetRunningState(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunSelectedAsync()
    {
        var selectedSteps = GetSelectedSteps();
        if (selectedSteps.Count == 0)
        {
            _dialogService.ShowInformation(
                "実行する処理を1つ以上選択してください。",
                "ステップ未選択");
            return;
        }

        var confirmed = _dialogService.ShowWarningConfirmation(
            BuildExecutionConfirmation(selectedSteps),
            "選択処理の実行確認");

        if (!confirmed) return;

        SetRunningState(true);
        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            foreach (var step in selectedSteps)
            {
                _cancellationTokenSource.Token.ThrowIfCancellationRequested();
                var exitCode = await RunSingleProcessAsync(["--only", step], step, _cancellationTokenSource.Token);
                if (exitCode != 0)
                {
                    throw new InvalidOperationException($"{step}が失敗しました。終了コード: {exitCode}");
                }
            }

            CurrentStep = "正常終了";
            AppendLog("===== [OK] 選択した処理が完了しました =====");
            _dialogService.ShowInformation(
                "選択した処理が正常に完了しました。",
                "実行完了");
        }
        catch (OperationCanceledException)
        {
            CurrentStep = "キャンセル";
            AppendLog("[WARN] 実行をキャンセルしました。");
        }
        catch (Exception ex)
        {
            CurrentStep = "失敗";
            AppendLog($"[NG] {ex.Message}");
            _dialogService.ShowError(ex.Message, "実行エラー");
        }
        finally
        {
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            SetRunningState(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAllAsync()
    {
        var confirmed = _dialogService.ShowWarningConfirmation(
            BuildExecutionConfirmation(StepOrder),
            "全処理の実行確認");

        if (!confirmed) return;

        await RunCliAsync(["--all"], "すべての処理");
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel()
    {
        if (_cancellationTokenSource is null) return;

        var confirmed = _dialogService.ShowWarningConfirmation(
            "実行中の処理をキャンセルしますか？",
            "キャンセル確認");

        if (!confirmed) return;

        AppendLog("[WARN] キャンセルを要求しました。");
        _cancellationTokenSource.Cancel();

        if (_runningProcess is not null)
        {
            TryKillProcess(_runningProcess);
        }
    }

    /// <summary>
    /// config.yamlを再読み込みし、対象年月と実行モードを更新します。
    /// </summary>
    /// <remarks>
    /// 読込みに失敗した場合、例外は呼び出し元へ送出せず、
    /// 設定エラー状態、ログ、エラーダイアログへ反映します。
    /// </remarks>
    [RelayCommand(CanExecute = nameof(IsNotRunning))]
    public void ReloadSettings()
    {
        try
        {
            if (!File.Exists(_executablePath))
            {
                throw new FileNotFoundException("Release版CLIが見つかりません。", _executablePath);
            }

            if (!File.Exists(_configPath))
            {
                throw new FileNotFoundException("config.yamlが見つかりません。", _configPath);
            }

            var dryRunText = _configFileService.ReadScalar(_configPath, "system", "dry_run");
            var targetMonthRaw = _configFileService.ReadScalar(_configPath, "system", "target_month");

            if (!bool.TryParse(dryRunText, out var dryRun))
            {
                throw new InvalidDataException("system.dry_run は true または false を指定してください。");
            }

            TargetMonth = FormatTargetMonth(targetMonthRaw);
            ExecutionModeText = dryRun ? "テスト実行" : "本番実行";
            HasConfigurationError = false;
            AppendLog("[OK] 設定を読み込みました。");
        }
        catch (Exception ex)
        {
            HasConfigurationError = true;
            TargetMonth = "取得失敗";
            ExecutionModeText = "設定エラー";
            AppendLog($"[NG] {ex.Message}");
            _dialogService.ShowError(ex.Message, "設定読み込みエラー");
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotRunning))]
    private void ClearLog()
    {
        LogText = string.Empty;
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_logDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_logDirectory}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _dialogService.ShowError(ex.Message, "ログフォルダーを開けません");
        }
    }

    #endregion

    #region Private Execution Helpers

    private async Task RunCliAsync(IReadOnlyList<string> arguments, string displayName)
    {
        SetRunningState(true);
        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            var exitCode = await RunSingleProcessAsync(arguments, displayName, _cancellationTokenSource.Token);
            if (exitCode != 0)
            {
                throw new InvalidOperationException($"{displayName}が失敗しました。終了コード: {exitCode}");
            }

            CurrentStep = "正常終了";
            AppendLog("===== [OK] 実行が完了しました =====");
            _dialogService.ShowInformation($"{displayName}が正常に完了しました。", "実行完了");
        }
        catch (OperationCanceledException)
        {
            CurrentStep = "キャンセル";
            AppendLog("[WARN] 実行をキャンセルしました。");
        }
        catch (Exception ex)
        {
            CurrentStep = "失敗";
            AppendLog($"[NG] {ex.Message}");
            _dialogService.ShowError(ex.Message, "実行エラー");
        }
        finally
        {
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            SetRunningState(false);
        }
    }

    private async Task<int> RunSingleProcessAsync(IReadOnlyList<string> arguments, string displayName, CancellationToken cancellationToken)
    {
        if (!File.Exists(_executablePath))
        {
            throw new FileNotFoundException("Release版CLIが見つかりません。", _executablePath);
        }

        CurrentStep = $"実行中: {displayName}";
        AppendLog(string.Empty);
        AppendLog($"===== 実行開始: {displayName} =====");

        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            WorkingDirectory = _publishDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(_configPath);
        startInfo.ArgumentList.Add("--log-directory");
        startInfo.ArgumentList.Add(_logDirectory);

        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true,
        };

        _runningProcess = process;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("CLIを起動できませんでした。");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                throw;
            }

            return process.ExitCode;
        }
        finally
        {
            if (ReferenceEquals(_runningProcess, process))
            {
                _runningProcess = null;
            }
        }
    }

    private List<string> GetSelectedSteps()
    {
        var list = new List<string>();
        if (IsConfluenceDownloadSelected) list.Add("ConfluenceDownload");
        if (IsExcelMacroSelected) list.Add("ExcelMacro");
        if (IsWebAttendanceDownloadSelected) list.Add("WebAttendanceDownload");
        if (IsWorkingTimeCheckerSelected) list.Add("WorkingTimeChecker");
        if (IsSendMailSelected) list.Add("SendMail");
        if (IsCopyConfluenceSelected) list.Add("CopyConfluence");
        if (IsPostRocketChatSelected) list.Add("PostRocketChat");
        return list;
    }

    private string BuildExecutionConfirmation(IEnumerable<string> steps)
    {
        var stepText = string.Join(Environment.NewLine, steps.Select(s => "・" + GetStepDisplayName(s)));
        return $"次の処理を実行します。{Environment.NewLine}{Environment.NewLine}{stepText}{Environment.NewLine}{Environment.NewLine}実行モード: {ExecutionModeText}{Environment.NewLine}{Environment.NewLine}よろしいですか？";
    }

    private static string GetStepDisplayName(string step) => step switch
    {
        "ConfluenceDownload" => "Confluence添付ファイル取得",
        "ExcelMacro" => "工数表集計（C#）",
        "WebAttendanceDownload" => "Web勤怠取得",
        "WorkingTimeChecker" => "工数・勤怠比較",
        "SendMail" => "差異結果メール送信",
        "CopyConfluence" => "Confluenceコピー",
        "PostRocketChat" => "Rocket.Chat通知",
        _ => step,
    };

    private void SetRunningState(bool running)
    {
        IsRunning = running;
        if (!running && CurrentStep.StartsWith("実行中:", StringComparison.Ordinal))
        {
            CurrentStep = "待機中";
        }
    }

    private void AppendLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        Application.Current?.Dispatcher?.Invoke(() =>
        {
            LogText += $"[{timestamp}] {message}{Environment.NewLine}";
        });
    }

    /// <summary>
    /// アプリケーション終了時に実行中のCLIをキャンセルし、
    /// 必要に応じてプロセスツリーを終了します。
    /// </summary>
    public void CleanupOnExit()
    {
        _cancellationTokenSource?.Cancel();
        if (_runningProcess is not null)
        {
            TryKillProcess(_runningProcess);
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static string FormatTargetMonth(string? targetMonth)
    {
        if (string.IsNullOrWhiteSpace(targetMonth) || string.Equals(targetMonth, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return $"{DateTime.Now.Year}年{DateTime.Now.Month:00}月 （自動）";
        }

        var acceptedFormats = new[] { "yyyy-MM", "yyyy-M", "yyyy/MM", "yyyy/M" };
        if (DateTime.TryParseExact(targetMonth, acceptedFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedMonth))
        {
            return $"{parsedMonth.Year}年{parsedMonth.Month:00}月";
        }
        throw new InvalidDataException("system.target_month は YYYY/MM、YYYY-MM、または auto の形式で指定してください。");
    }

    #endregion
}
