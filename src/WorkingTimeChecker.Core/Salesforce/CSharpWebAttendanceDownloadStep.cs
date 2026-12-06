using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce CLIを使用して勤怠レポートの明細を取得し、
/// CP932形式のCSVへ変換します。
/// </summary>
public sealed class CSharpWebAttendanceDownloadStep
{
    /// <summary>
    /// Salesforce接続先、レポートID、タイムアウト、出力先を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService _configFileService = new();

    /// <summary>
    /// Web勤怠CSV取得ステップを実行します。
    /// </summary>
    /// <remarks>
    /// validateOnlyがtrueの場合はCSVを生成せず、
    /// Salesforce CLI接続とレポートアクセスだけを確認します。
    /// </remarks>
    /// <param name="configPath">
    /// 実行時に使用するconfig.yamlのパスです。
    /// </param>
    /// <param name="writeLog">
    /// 処理状況を出力するログ処理です。
    /// </param>
    /// <param name="cancellationToken">
    /// 処理のキャンセルトークンです。
    /// </param>
    /// <param name="validateOnly">
    /// 本処理を行わず、設定と接続のみを検証する場合はtrueです。
    /// </param>
    /// <returns>正常終了時は0です。</returns>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// writeLogがnullの場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// Salesforce CLIが見つからない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Salesforce設定、取得結果、またはレポート明細が不正な場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Salesforce CLIを起動できない、または実行に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="TimeoutException">
    /// Salesforce CLIが設定された制限時間内に完了しない場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 呼出し元から処理がキャンセルされた場合に発生します。
    /// </exception>
    public async Task<int> RunAsync(
        string configPath,
        Action<string> writeLog,
        CancellationToken cancellationToken,
        bool validateOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(writeLog);
        cancellationToken.ThrowIfCancellationRequested();

        var targetOrg = ReadRequiredSetting(configPath, "target_org");
        var reportId = ReadRequiredSetting(configPath, "report_id");
        var timeoutSeconds = ReadTimeoutSeconds(configPath);

        var sfPath = FindSalesforceCliPath();
        writeLog($"[OK] Salesforce CLI: {sfPath}");
        writeLog($"[OK] Target Org: {targetOrg}");
        writeLog($"[OK] Report ID: {reportId}");

        if (validateOnly)
        {
            var validator = new SalesforceCliValidationService();
            await validator.ValidateAsync(configPath, writeLog, cancellationToken);
            writeLog("[OK] Salesforce設定検証が完了しました");
            return 0;
        }

        var outputPath = ResolveOutputCsvPath(configPath);
        writeLog($"[OK] Output CSV: {outputPath}");

        writeLog(">> Salesforceレポートを取得します");
        var endpoint = $"/services/data/v68.0/analytics/reports/{reportId}?includeDetails=true";
        var jsonResult = await RunSalesforceCliAsync(
            sfPath,
            [
                "api", "request", "rest", endpoint,
                "--target-org", targetOrg,
                "--method", "GET",
                "--json",
            ],
            timeoutSeconds,
            cancellationToken);

        writeLog(">> レポートJSONをCSV形式に変換します");
        ConvertReportJsonToCsv(jsonResult, outputPath);
        writeLog($"[OK] Web勤怠CSVを保存しました: {outputPath}");

        return 0;
    }

    /// <summary>
    /// config.yaml の設定値と対象年月プレースホルダーを展開し、Web勤怠CSVの出力先絶対パスを解決します。
    /// </summary>
    /// <param name="configPath">設定ファイル(config.yaml)のパス。</param>
    /// <returns>解決されたCSVファイルの絶対パス。</returns>
    /// <exception cref="InvalidDataException">
    /// paths.web_attendance_file が未設定、または対象年月形式が不正な場合に発生します。
    /// </exception>
    private string ResolveOutputCsvPath(string configPath)
    {
        var rawPath = _configFileService.ReadScalar(configPath, "paths", "web_attendance_file");
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            throw new InvalidDataException("config.yamlにpaths.web_attendance_fileが設定されていません。");
        }

        var targetMonthText = _configFileService.ReadScalar(configPath, "system", "target_month");
        var targetMonth = ResolveTargetMonth(targetMonthText);

        return Path.GetFullPath(rawPath
            .Replace("{YYYY}", targetMonth.ToString("yyyy"), StringComparison.Ordinal)
            .Replace("{YY}", targetMonth.ToString("yy"), StringComparison.Ordinal)
            .Replace("{MM}", targetMonth.ToString("MM"), StringComparison.Ordinal)
            .Replace("{M}", targetMonth.Month.ToString(), StringComparison.Ordinal)
            .Replace("{target_month}", targetMonth.ToString("yyyy-MM"), StringComparison.Ordinal));
    }

    private static DateTime ResolveTargetMonth(string? targetMonthText)
    {
        if (string.IsNullOrWhiteSpace(targetMonthText) ||
            string.Equals(targetMonthText, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTime.Now;
            return new DateTime(now.Year, now.Month, 1);
        }

        var acceptedFormats = new[] { "yyyy-MM", "yyyy-M", "yyyy/MM", "yyyy/M" };
        if (DateTime.TryParseExact(targetMonthText, acceptedFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var targetMonth))
        {
            return new DateTime(targetMonth.Year, targetMonth.Month, 1);
        }
        throw new InvalidDataException("target_monthの形式が不正です。");
    }

    /// <summary>
    /// Salesforce Analytics Reports APIのJSON応答から明細行を抽出し、
    /// CP932形式のCSVへ保存します。
    /// </summary>
    /// <remarks>
    /// 明細が0件の場合は例外とし、CSVを生成しません。
    /// </remarks>
    private static void ConvertReportJsonToCsv(string jsonResponse, string outputCsvPath)
    {
        using var doc = JsonDocument.Parse(jsonResponse);
        var root = doc.RootElement;
        var result = root.GetProperty("result");
        var body = result.GetProperty("body");

        var detailColumns = body.GetProperty("reportMetadata").GetProperty("detailColumns").EnumerateArray().Select(c => c.GetString()!).ToList();
        var detailColumnInfo = body.GetProperty("reportExtendedMetadata").GetProperty("detailColumnInfo");

        var headers = detailColumns.Select(col =>
            detailColumnInfo.TryGetProperty(col, out var info) && info.TryGetProperty("label", out var label)
                ? label.GetString() ?? col
                : col
        ).ToList();

        var rowsData = new List<List<string>>();
        var factMap = body.GetProperty("factMap");
        foreach (var prop in factMap.EnumerateObject())
        {
            if (prop.Value.TryGetProperty("rows", out var rows))
            {
                foreach (var row in rows.EnumerateArray())
                {
                    var dataCells = row.GetProperty("dataCells").EnumerateArray();
                    var rowValues = dataCells.Select(cell => cell.TryGetProperty("label", out var l) ? (l.GetString() ?? string.Empty) : string.Empty).ToList();
                    rowsData.Add(rowValues);
                }
            }
        }

        if (rowsData.Count == 0)
        {
            throw new InvalidDataException("Salesforceレポートの明細が0件です。");
        }

        var dir = Path.GetDirectoryName(outputCsvPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        // cp932 (Shift-JIS) で書き出し
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var sjis = Encoding.GetEncoding(932);
        using var writer = new StreamWriter(outputCsvPath, false, sjis);

        // ヘッダー書き込み
        writer.WriteLine(string.Join(",", headers.Select(EscapeCsvField)));
        // 明細行書き込み
        foreach (var row in rowsData)
        {
            writer.WriteLine(string.Join(",", row.Select(EscapeCsvField)));
        }
    }

    /// <summary>
    /// CSV出力用にカンマやダブルクォート、改行を含むフィールドをエスケープ処理します。
    /// </summary>
    /// <param name="field">エスケープ対象の文字列。</param>
    /// <returns>エスケープ後のCSVフィールド文字列。</returns>
    private static string EscapeCsvField(string field)
    {
        if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
        {
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        }
        return field;
    }

    private string ReadRequiredSetting(string configPath, string key)
    {
        var val = _configFileService.ReadScalar(configPath, "salesforce", key);
        if (string.IsNullOrWhiteSpace(val)) throw new InvalidDataException($"salesforce.{key}が設定されていません。");
        return val.Trim();
    }

    /// <summary>
    /// Salesforce CLIの制限時間を設定ファイルから読み取ります。
    /// </summary>
    /// <param name="configPath">config.yamlのパスです。</param>
    /// <returns>10秒から600秒までの制限時間です。</returns>
    /// <exception cref="InvalidDataException">
    /// timeout_secondsが10～600の整数でない場合に発生します。
    /// </exception>
    private int ReadTimeoutSeconds(
        string configPath)
    {
        var value =
            ReadRequiredSetting(
                configPath,
                "timeout_seconds");

        if (!int.TryParse(
                value,
                out var timeoutSeconds) ||
            timeoutSeconds < 10 ||
            timeoutSeconds > 600)
        {
            throw new InvalidDataException(
                "salesforce.timeout_secondsは" +
                "10～600の整数を指定してください。");
        }

        return timeoutSeconds;
    }

    private static string FindSalesforceCliPath()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "sf", "bin", "sf.cmd"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sf", "bin", "sf.cmd"),
        };
        return candidates.FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("Salesforce CLI (sf.cmd) が見つかりません。");
    }

    /// <summary>
    /// Salesforce CLIを実行し、標準出力を取得します。
    /// </summary>
    /// <remarks>
    /// 設定された制限時間を超えた場合、Salesforce CLIと
    /// 子プロセスを終了して<see cref="TimeoutException"/>を送出します。
    /// </remarks>
    /// <param name="sfPath">Salesforce CLIの実行ファイルパスです。</param>
    /// <param name="arguments">Salesforce CLIへ渡す引数です。</param>
    /// <param name="timeoutSeconds">処理の制限時間（秒）です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <returns>Salesforce CLIの標準出力です。</returns>
    /// <exception cref="InvalidOperationException">
    /// Salesforce CLIを起動できない、または実行に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="TimeoutException">
    /// Salesforce CLIが制限時間内に完了しない場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 呼出し元から処理がキャンセルされた場合に発生します。
    /// </exception>
    private static async Task<string> RunSalesforceCliAsync(
        string sfPath,
        IReadOnlyList<string> arguments,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var startInfo =
            new ProcessStartInfo
            {
                FileName =
                    Environment.GetEnvironmentVariable(
                        "ComSpec")
                    ?? "cmd.exe",
                UseShellExecute =
                    false,
                RedirectStandardOutput =
                    true,
                RedirectStandardError =
                    true,
                CreateNoWindow =
                    true,
                StandardOutputEncoding =
                    Encoding.UTF8,
                StandardErrorEncoding =
                    Encoding.UTF8,
            };

        startInfo.ArgumentList.Add(
            "/d");
        startInfo.ArgumentList.Add(
            "/c");

        // 引用符を付けずにArgumentListへ渡します。
        // ProcessStartInfo側が必要な引用符を処理します。
        startInfo.ArgumentList.Add(
            sfPath);

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(
                argument);
        }

        using var process =
            new Process
            {
                StartInfo =
                    startInfo,
            };

        if (!process.Start())
        {
            throw new InvalidOperationException(
                "Salesforce CLIを起動できませんでした。");
        }

        var standardOutputTask =
            process.StandardOutput
                .ReadToEndAsync();

        var standardErrorTask =
            process.StandardError
                .ReadToEndAsync();

        using var timeoutTokenSource =
            CancellationTokenSource
                .CreateLinkedTokenSource(
                    cancellationToken);

        timeoutTokenSource.CancelAfter(
            TimeSpan.FromSeconds(
                timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(
                timeoutTokenSource.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcess(
                process);

            // プロセス終了後に非同期読込みを完了させます。
            await Task.WhenAll(
                standardOutputTask,
                standardErrorTask);

            throw new TimeoutException(
                "Salesforce CLIがタイムアウトしました。" +
                $" 制限時間: {timeoutSeconds}秒");
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(
                process);

            await Task.WhenAll(
                standardOutputTask,
                standardErrorTask);

            throw;
        }

        var standardOutput =
            await standardOutputTask;

        var standardError =
            await standardErrorTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "Salesforce CLIの実行に失敗しました。" +
                Environment.NewLine +
                $"終了コード: {process.ExitCode}" +
                Environment.NewLine +
                standardError.Trim());
        }

        if (string.IsNullOrWhiteSpace(
                standardOutput))
        {
            throw new InvalidOperationException(
                "Salesforce CLIから応答を取得できませんでした。");
        }

        return standardOutput;
    }

    /// <summary>
    /// 実行中のプロセスと子プロセスを可能な範囲で終了します。
    /// </summary>
    /// <param name="process">終了するプロセスです。</param>
    private static void TryKillProcess(
        Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(
                    entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 既に終了している場合は処理を継続します。
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 終了権限がない場合は元のキャンセル・タイムアウトを優先します。
        }
    }
}
