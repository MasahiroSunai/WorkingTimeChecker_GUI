using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using WorkingTimeChecker.Core.Application;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Gui.Services;

namespace WorkingTimeChecker.Gui.ViewModels;

/// <summary>
/// config.yamlの読込み、入力検証、バックアップ、保存、
/// Salesforce CLI接続操作を管理します。
/// </summary>
public partial class SettingsWindowViewModel : ObservableObject
{
    private const string DryRunKey = "system.dry_run";
    private static readonly Regex SettingLinePattern = new(
        @"^(?<indent>\s*)(?<key>[^:#]+):(?<rest>.*)$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> BooleanKeys = new(StringComparer.Ordinal)
    {
        "system.send_mail",
    };

    private static readonly HashSet<string> IntegerKeys = new(StringComparer.Ordinal)
    {
        "salesforce.timeout_seconds",
    };

    private static readonly Dictionary<string, string> DisplayLabels = new(StringComparer.Ordinal)
    {
        ["system.encoding"] = "文字コード",
        ["system.timezone"] = "タイムゾーン",
        ["system.toAddress"] = "メール送信先",
        ["system.target_month"] = "対象年月",
        ["system.dry_run"] = "実行モード",
        ["system.send_mail"] = "メール送信",
        ["confluence.dndev.url"] = "dndev URL",
        ["confluence.dndev.download_page_id"] = "dndev 取得ページID",
        ["confluence.dndev.upload_page_id"] = "dndev 更新ページID",
        ["confluence.dndev.certificate_subject_name"] = "dndev クライアント証明書名",
        ["confluence.geniie.url"] = "geniie URL",
        ["confluence.geniie.download_page_id"] = "geniie 取得ページID",
        ["confluence.geniie.upload_page_id"] = "geniie 更新ページID",
        ["salesforce.target_org"] = "Salesforce接続先エイリアス",
        ["salesforce.instance_url"] = "SalesforceログインURL",
        ["salesforce.report_id"] = "SalesforceレポートID",
        ["salesforce.timeout_seconds"] = "Salesforceタイムアウト秒",
        ["paths.workload_download_dir"] = "工数表ダウンロード先",
        ["paths.workload_aggregate_file"] = "工数集計ファイル",
        ["paths.web_attendance_file"] = "Web勤怠CSV",
        ["paths.member_file"] = "メンバーファイル",
        ["paths.work_map_file"] = "工数マッピングファイル",
        ["rocketchat.url"] = "Rocket.Chat URL",
        ["rocketchat.room"] = "通知先ルーム",
    };

    private readonly string _configPath;
    private readonly ConfigFileService _configFileService = new();
    private readonly ConfigBackupService _configBackupService = new();
    private readonly ConfigValidationService _configValidationService;
    private readonly IDialogService _dialogService;

    private readonly Dictionary<string, SettingItemViewModel> _itemMap = new(StringComparer.Ordinal);

    /// <summary>基本設定項目を取得します。</summary>
    public ObservableCollection<SettingItemViewModel> SystemSettings { get; } = [];

    /// <summary>ファイルパス設定項目を取得します。</summary>
    public ObservableCollection<SettingItemViewModel> PathsSettings { get; } = [];

    /// <summary>Confluence設定項目を取得します。</summary>
    public ObservableCollection<SettingItemViewModel> ConfluenceSettings { get; } = [];

    /// <summary>Web勤怠および通知サービスの設定項目を取得します。</summary>
    public ObservableCollection<SettingItemViewModel> ServiceSettings { get; } = [];

    /// <summary>設定が正常に保存された場合はtrueです。</summary>
    public bool SettingsSaved { get; private set; }

    /// <summary>画面を閉じる要求が発生したときに通知します。</summary>
    public event Action? CloseRequested;

    [ObservableProperty]
    private string salesforceStatusText = "未確認";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunSalesforceOperation))]
    private bool isSalesforceOperationRunning;

    [ObservableProperty]
    private string messageText = string.Empty;

    [ObservableProperty]
    private bool canSave = true;

    /// <summary>
    /// Salesforce CLI接続操作が実行可能な場合はtrueです。
    /// </summary>
    public bool CanRunSalesforceOperation => !IsSalesforceOperationRunning;

    /// <summary>
    /// 指定されたconfig.yamlを読み込み、設定編集画面を初期化します。
    /// </summary>
    /// <param name="configPath">編集するconfig.yamlのパスです。</param>
    /// <param name="dialogService">
    /// ダイアログ表示サービスです。
    /// nullの場合は<see cref="WindowsDialogService"/>を使用します。
    /// </param>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// config.yamlが存在しない場合に発生します。
    /// </exception>
    public SettingsWindowViewModel(string configPath, IDialogService? dialogService = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        _configPath = Path.GetFullPath(configPath);
        _dialogService = dialogService ?? new WindowsDialogService();
        _configValidationService = new ConfigValidationService(_configFileService);

        LoadSettings();
    }

    /// <summary>
    /// config.yamlを再読み込みし、画面上の設定項目を更新します。
    /// </summary>
    /// <remarks>
    /// 読込みに失敗した場合、保存を無効化して
    /// エラーダイアログを表示します。
    /// </remarks>
    [RelayCommand]
    public void ReloadSettings()
    {
        try
        {
            LoadSettings();
            CanSave = true;
            MessageText = "設定を再読み込みしました。";
        }
        catch (Exception ex)
        {
            CanSave = false;
            MessageText = "設定を読み込めませんでした。";
            _dialogService.ShowError(ex.Message, "設定読み込みエラー");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunSalesforceOperation))]
    private async Task CheckSalesforceConnectionAsync()
    {
        if (!_itemMap.TryGetValue("salesforce.target_org", out var targetOrgItem))
        {
            MessageText = "salesforce.target_orgがありません。";
            return;
        }

        var targetOrg = targetOrgItem.StringValue.Trim();

        if (string.IsNullOrWhiteSpace(targetOrg))
        {
            MessageText = "Salesforce接続先を入力してください。";
            return;
        }

        IsSalesforceOperationRunning = true;

        SalesforceStatusText = "接続を確認しています...";

        try
        {
            var result =
                await RunSalesforceCliAsync(
                    [
                        "org",
                    "display",
                    "--target-org",
                    targetOrg,
                    "--json",
                    ]);

            SalesforceStatusText = "接続済み";
            MessageText = "Salesforceへの接続を確認しました。";
        }
        catch (Exception exception)
        {
            SalesforceStatusText = "未接続";
            MessageText = $"Salesforce接続エラー: {exception.Message}";
        }
        finally
        {
            IsSalesforceOperationRunning = false;
            CheckSalesforceConnectionCommand.NotifyCanExecuteChanged();
            LoginSalesforceCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunSalesforceOperation))]
    private async Task LoginSalesforceAsync()
    {
        if (!_itemMap.TryGetValue("salesforce.target_org", out var targetOrgItem) ||
            !_itemMap.TryGetValue("salesforce.instance_url", out var instanceUrlItem))
        {
            MessageText = "Salesforce設定項目がありません。";
            return;
        }

        var targetOrg = targetOrgItem.StringValue.Trim();
        var instanceUrl = instanceUrlItem.StringValue.Trim();

        if (string.IsNullOrWhiteSpace(targetOrg))
        {
            SalesforceStatusText = "設定エラー";
            MessageText = "Salesforce接続先を入力してください。";
            return;
        }

        if (!Uri.TryCreate(instanceUrl, UriKind.Absolute, out var instanceUri) ||
            !string.Equals(instanceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            SalesforceStatusText = "設定エラー";
            MessageText = "SalesforceログインURLはHTTPS形式で入力してください。";
            return;
        }

        IsSalesforceOperationRunning = true;
        SalesforceStatusText = "ブラウザーでログインしてください...";

        try
        {
            await RunSalesforceCliAsync(
            [
                "org",
                "login",
                "web",
                "--alias",
                targetOrg,
                "--instance-url",
                instanceUrl,
            ]);

            SalesforceStatusText = "接続済み";
            MessageText = "Salesforceへのログインが完了しました。";
        }
        catch (Exception exception)
        {
            SalesforceStatusText = "ログイン失敗";
            MessageText = $"Salesforceログインエラー: {exception.Message}";
        }
        finally
        {
            IsSalesforceOperationRunning = false;
            CheckSalesforceConnectionCommand.NotifyCanExecuteChanged();
            LoginSalesforceCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        string? temporaryPath = null;
        try
        {
            ValidateInputValues();

            var originalLines = File.ReadAllLines(_configPath, Encoding.UTF8);
            var updatedLines = UpdateLines(originalLines);
            temporaryPath = _configPath + ".tmp";
            File.WriteAllLines(temporaryPath, updatedLines, new UTF8Encoding(false));

            var validationResult = _configValidationService.ValidateFile(temporaryPath);
            if (!validationResult.IsValid)
            {
                throw new InvalidDataException(string.Join(Environment.NewLine, validationResult.Errors));
            }

            var backupPath = _configBackupService.CreateBackup(_configPath, ApplicationPaths.ConfigBackupDirectory);
            File.Copy(temporaryPath, _configPath, overwrite: true);
            SettingsSaved = true;

            MessageText = $"設定を保存しました。バックアップ: {Path.GetFileName(backupPath)}";
            _dialogService.ShowInformation(
                $"config.yamlを保存しました。{Environment.NewLine}{Environment.NewLine}バックアップ:{Environment.NewLine}{backupPath}",
                "保存完了");
        }
        catch (Exception ex)
        {
            MessageText = "設定の保存に失敗しました。";
            _dialogService.ShowError(ex.Message, "設定保存エラー");
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath);
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke();
    }

    private static async Task<string> RunSalesforceCliAsync(IReadOnlyList<string> arguments)
    {
        var sfPath = FindSalesforceCliPath();

        var startInfo =
            new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add(sfPath);

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process
        {
            StartInfo = startInfo,
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("Salesforce CLIを起動できませんでした。");
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        var standardOutput = await standardOutputTask;
        var standardError = await standardErrorTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(
                    standardError)
                    ? standardOutput
                    : standardError);
        }

        return standardOutput;
    }

    private static string FindSalesforceCliPath()
    {
        var candidates =
            new[]
            {
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder
                        .ProgramFiles),
                "sf",
                "bin",
                "sf.cmd"),

            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder
                        .LocalApplicationData),
                "sf",
                "bin",
                "sf.cmd"),
            };

        var existingPath = candidates.FirstOrDefault(File.Exists);
        if (existingPath is not null)
        {
            return existingPath;
        }

        throw new FileNotFoundException(
            "Salesforce CLIが見つかりません。" +
            Environment.NewLine +
            "Salesforce CLIをインストールしてから" +
            "再実行してください。");
    }

    private void LoadSettings()
    {
        if (!File.Exists(_configPath))
        {
            throw new FileNotFoundException("config.yamlが見つかりません。", _configPath);
        }

        _itemMap.Clear();
        SystemSettings.Clear();
        PathsSettings.Clear();
        ConfluenceSettings.Clear();
        ServiceSettings.Clear();

        var settings = ParseSettings(File.ReadAllLines(_configPath, Encoding.UTF8));
        foreach (var (key, value) in settings)
        {
            var displayName = DisplayLabels.TryGetValue(key, out var label) ? label : key;
            var editorType =
                string.Equals(
                    key,
                    DryRunKey,
                    StringComparison.Ordinal)
                    ? SettingEditorType.ExecutionMode
                    : BooleanKeys.Contains(key)
                        ? SettingEditorType.Boolean
                        : IntegerKeys.Contains(key)
                            ? SettingEditorType.Integer
                            : SettingEditorType.Text;

            var item = new SettingItemViewModel(key, displayName, value, editorType);
            _itemMap[key] = item;

            if (key.StartsWith("system.", StringComparison.Ordinal))
                SystemSettings.Add(item);
            else if (key.StartsWith("paths.", StringComparison.Ordinal))
                PathsSettings.Add(item);
            else if (key.StartsWith("confluence.", StringComparison.Ordinal))
                ConfluenceSettings.Add(item);
            else
                ServiceSettings.Add(item);
        }

        MessageText = $"設定ファイル: {_configPath}";
    }

    private void ValidateInputValues()
    {
        if (!_itemMap.TryGetValue("system.target_month", out var targetMonthItem))
        {
            throw new InvalidDataException("system.target_month が設定項目に存在しません。");
        }

        if (!_itemMap.TryGetValue("salesforce.timeout_seconds", out var timeoutItem))
        {
            throw new InvalidDataException("salesforce.timeout_seconds が設定項目に存在しません。");
        }

        if (!int.TryParse(timeoutItem.StringValue.Trim(), out var timeoutSeconds) ||
            timeoutSeconds < 10 ||
            timeoutSeconds > 600)
        {
            throw new InvalidDataException(
                "Salesforceタイムアウト秒は" +
                "10～600の整数で入力してください。");
        }

        var targetMonth = targetMonthItem.StringValue.Trim();
        var acceptedFormats = new[] { "yyyy-MM", "yyyy-M", "yyyy/MM", "yyyy/M" };
        var isAuto = string.Equals(targetMonth, "auto", StringComparison.OrdinalIgnoreCase);
        var isValidMonth = DateTime.TryParseExact(targetMonth, acceptedFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _);

        if (!isAuto && !isValidMonth)
        {
            throw new InvalidDataException("対象年月はYYYY/MM、YYYY-MM、またはautoの形式で入力してください。");
        }

        foreach (var urlKey in new[] { "confluence.dndev.url", "confluence.geniie.url", "salesforce.instance_url", "rocketchat.url" })
        {
            if (_itemMap.TryGetValue(urlKey, out var urlItem))
            {
                var value = urlItem.StringValue.Trim();
                if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new InvalidDataException($"{urlItem.DisplayName}のURL形式が不正です。");
                }
            }
        }

        foreach (var item in _itemMap.Values)
        {
            if (item.EditorType == SettingEditorType.Boolean || item.EditorType == SettingEditorType.ExecutionMode)
                continue;

            if (string.IsNullOrWhiteSpace(item.StringValue))
            {
                throw new InvalidDataException($"{item.DisplayName}が空です。");
            }
        }
    }

    private string[] UpdateLines(IReadOnlyList<string> originalLines)
    {
        var result = originalLines.ToArray();
        var sectionKeys = new Dictionary<int, string>();

        for (var index = 0; index < result.Length; index++)
        {
            var line = result[index];
            var match = SettingLinePattern.Match(line);
            if (!match.Success) continue;

            var indentText = match.Groups["indent"].Value;
            var level = indentText.Length / 2;
            var key = match.Groups["key"].Value.Trim();
            var rest = match.Groups["rest"].Value.Trim();

            var obsoleteLevels = sectionKeys.Keys.Where(k => k >= level).ToArray();
            foreach (var lvl in obsoleteLevels) sectionKeys.Remove(lvl);

            if (string.IsNullOrEmpty(rest))
            {
                sectionKeys[level] = key;
                continue;
            }

            var pathParts = sectionKeys.Where(p => p.Key < level).OrderBy(p => p.Key).Select(p => p.Value).Append(key);
            var fullKey = string.Join(".", pathParts);

            if (_itemMap.TryGetValue(fullKey, out var item))
            {
                result[index] = indentText + key + ": " + item.GetFormattedYamlValue();
            }
        }

        return result;
    }

    private static Dictionary<string, string> ParseSettings(IReadOnlyList<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var sectionKeys = new Dictionary<int, string>();

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#') || line.TrimStart().StartsWith('-'))
                continue;

            var match = SettingLinePattern.Match(line);
            if (!match.Success) continue;

            var indent = match.Groups["indent"].Value.Length;
            var level = indent / 2;
            var key = match.Groups["key"].Value.Trim();
            var rest = match.Groups["rest"].Value.Trim();

            var obsoleteLevels = sectionKeys.Keys.Where(k => k >= level).ToArray();
            foreach (var lvl in obsoleteLevels) sectionKeys.Remove(lvl);

            if (string.IsNullOrEmpty(rest))
            {
                sectionKeys[level] = key;
                continue;
            }

            var pathParts = sectionKeys.Where(p => p.Key < level).OrderBy(p => p.Key).Select(p => p.Value).Append(key);
            var fullKey = string.Join(".", pathParts);

            result[fullKey] = RemoveMatchingQuotes(RemoveInlineComment(rest));
        }

        return result;
    }

    private static string RemoveInlineComment(string value)
    {
        if (value.StartsWith('"') || value.StartsWith('\'')) return value;
        var idx = value.IndexOf(" #", StringComparison.Ordinal);
        return idx >= 0 ? value[..idx].TrimEnd() : value;
    }

    private static string RemoveMatchingQuotes(string value)
    {
        if (value.Length < 2) return value;
        if ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"'))
        {
            var unquoted = value[1..^1];
            return value[0] == '\'' ? unquoted.Replace("''", "'", StringComparison.Ordinal) : unquoted;
        }
        return value;
    }

    private static void DeleteTemporaryFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try { File.Delete(path); } catch { }
    }
}
