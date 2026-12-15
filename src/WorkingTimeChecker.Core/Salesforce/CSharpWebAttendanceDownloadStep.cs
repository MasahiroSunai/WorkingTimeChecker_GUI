using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Workload;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce CLIを使用して勤怠レポートの明細を取得し、
/// CP932形式のCSVへ変換します。
/// </summary>
public sealed class CSharpWebAttendanceDownloadStep
{
    /// <summary>
    /// Salesforceレポートを1回で取得する社員数です。
    /// </summary>
    private const int EmployeeBatchSize = 10;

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
    public async Task<int> RunAsync(string configPath, Action<string> writeLog, CancellationToken cancellationToken, bool validateOnly)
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

        var memberFilePath = ResolveMemberFilePath(configPath);

        if (!File.Exists(memberFilePath))
        {
            throw new FileNotFoundException("社員マスタCSVが見つかりません。", memberFilePath);
        }

        var employeeNumbers = CSharpWorkingTimeCheckerStep.ReadCheckMemberNumbers(memberFilePath);
        writeLog($"[OK] Salesforce取得対象社員数: {employeeNumbers.Count}");

        var reportResponses = new List<string>();
        var employeeBatches = employeeNumbers.Chunk(EmployeeBatchSize).ToArray();
        writeLog($"[INFO] Salesforce分割取得: {employeeBatches.Length}回");

        for (var batchIndex = 0; batchIndex < employeeBatches.Length; batchIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchEmployeeNumbers = employeeBatches[batchIndex];
            writeLog($">> Salesforceレポート取得 {batchIndex + 1}/{employeeBatches.Length} ({batchEmployeeNumbers.Length}名)");

            var requestJson = BuildReportRequestJson(reportId, batchEmployeeNumbers);
            var requestPath = Path.Combine(Path.GetTempPath(), $"WorkingTimeChecker_Salesforce_{Guid.NewGuid():N}.json");

            try
            {
                await File.WriteAllTextAsync(requestPath, requestJson, new UTF8Encoding(false), cancellationToken);

                var endpoint = $"/services/data/v68.0/analytics/reports/{reportId}?includeDetails=true";

                var jsonResult = await RunSalesforceCliAsync(
                    sfPath,
                    [
                        "api", "request", "rest", endpoint,
                        "--target-org", targetOrg,
                        "--method", "POST",
                        "--header", "Content-Type:application/json",
                        "--body", $"@{requestPath}",
                        "--json",
                    ],
                    timeoutSeconds,
                    cancellationToken);

                ValidateReportResult(jsonResult, batchEmployeeNumbers);

                var rowCount = CountReportRows(jsonResult);
                writeLog($"[OK] Salesforce取得 {batchIndex + 1}/{employeeBatches.Length}: {rowCount}件");

                reportResponses.Add(jsonResult);
            }
            finally
            {
                if (File.Exists(requestPath))
                {
                    File.Delete(requestPath);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        writeLog(">> 分割取得したレポートをCSVへ統合します");

        ConvertReportJsonToCsv(reportResponses, outputPath);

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

    /// <summary>
    /// 社員マスタCSVのパスを設定から解決します。
    /// </summary>
    /// <param name="configPath">config.yamlのパスです。</param>
    /// <returns>社員マスタCSVの絶対パスです。</returns>
    private string ResolveMemberFilePath(string configPath)
    {
        var rawPath = _configFileService.ReadScalar(configPath, "paths", "member_file");
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            throw new InvalidDataException("paths.member_fileが設定されていません。");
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
    /// 指定社員番号のみを取得するSalesforceレポート実行要求を生成します。
    /// </summary>
    /// <param name="reportId">実行するレポートIDです。</param>
    /// <param name="employeeNumbers">取得対象の社員番号一覧です。</param>
    /// <returns>Salesforce Reports APIへ渡すJSONです。</returns>
    private static string BuildReportRequestJson(string reportId, IReadOnlyList<string> employeeNumbers)
    {
        if (employeeNumbers.Count == 0)
        {
            throw new InvalidDataException("Salesforceレポートの取得対象社員が0名です。");
        }

        var request = new
        {
            reportMetadata = new
            {
                id = reportId,
                reportFormat = "TABULAR",
                reportFilters = new object[]
                {
                    new
                    {
                        column = "appsfs__Attendance_Monthly__c.If4_ShainBango__c",
                        @operator = "equals",
                        value = string.Join(",", employeeNumbers)
                    },
                    new
                    {
                        column = "appsfs__Attendance_Daily__c.appsfs__fs_Total_Working_Hours__c",
                        @operator = "greaterThan",
                        value = "0"
                    }
                }
            }
        };

        return JsonSerializer.Serialize(request);
    }

    /// <summary>
    /// Salesforceレポートの取得結果が完全で、
    /// 指定社員のみを含むことを確認します。
    /// </summary>
    private static void ValidateReportResult(string jsonResponse, IReadOnlyList<string> employeeNumbers)
    {
        using var document = JsonDocument.Parse(jsonResponse);
        var root = document.RootElement;

        var body = root.GetProperty("result").GetProperty("body");

        var hasAllData = body.TryGetProperty("allData", out var allData);
        var hasExceededLimit = body.TryGetProperty("hasExceededTabularRowLimit", out var exceededLimit);

        var allDataText = hasAllData ? allData.ToString() : "未設定";
        var exceededLimitText = hasExceededLimit ? exceededLimit.ToString() : "未設定";
        var rowCount = 0;

        if (body.TryGetProperty("factMap", out var factMapForCount))
        {
            foreach (var group in factMapForCount.EnumerateObject())
            {
                if (group.Value.TryGetProperty("rows", out var rows))
                {
                    rowCount += rows.GetArrayLength();
                }
            }
        }

        if (!hasAllData || allData.ValueKind != JsonValueKind.True)
        {
            throw new InvalidDataException(
                "Salesforceレポートの取得結果が不完全です。" +
                Environment.NewLine +
                $"allData: {allDataText}" +
                Environment.NewLine +
                $"hasExceededTabularRowLimit: {exceededLimitText}" +
                Environment.NewLine +
                $"取得明細行数: {rowCount}");
        }

        if (body.TryGetProperty("hasExceededTabularRowLimit", out var exceeded) &&
            exceeded.ValueKind == JsonValueKind.True)
        {
            throw new InvalidDataException("Salesforceレポートの取得件数が上限を超えました。");
        }

        var allowedNumbers = new HashSet<string>(employeeNumbers, StringComparer.OrdinalIgnoreCase);
        var factMap = body.GetProperty("factMap");

        foreach (var group in factMap.EnumerateObject())
        {
            if (!group.Value.TryGetProperty("rows", out var rows))
            {
                continue;
            }

            foreach (var row in rows.EnumerateArray())
            {
                var cells = row.GetProperty("dataCells");
                if (cells.GetArrayLength() == 0)
                {
                    continue;
                }

                var employeeNumber = cells[0].GetProperty("label").GetString();

                if (string.IsNullOrWhiteSpace(employeeNumber) ||
                    !allowedNumbers.Contains(employeeNumber))
                {
                    throw new InvalidDataException($"取得対象外の社員番号が含まれています: {employeeNumber}");
                }
            }
        }
    }

    /// <summary>
    /// Salesforceレポート応答に含まれる明細行数を取得します。
    /// </summary>
    /// <param name="jsonResponse">
    /// Salesforce CLIから取得したJSON応答です。
    /// </param>
    /// <returns>明細行数です。</returns>
    private static int CountReportRows(string jsonResponse)
    {
        using var document = JsonDocument.Parse(jsonResponse);
        var body = document.RootElement.GetProperty("result").GetProperty("body");
        var factMap = body.GetProperty("factMap");
        var rowCount = 0;

        foreach (var group in factMap.EnumerateObject())
        {
            if (group.Value.TryGetProperty("rows", out var rows))
            {
                rowCount += rows.GetArrayLength();
            }
        }

        return rowCount;
    }

    /// <summary>
    /// 分割取得したSalesforceレポートの明細を統合し、
    /// CP932形式のCSVとして保存します。
    /// </summary>
    /// <remarks>
    /// 全グループの列構成と明細を確認してから一時ファイルへ書き込み、
    /// 完了後に正式CSVへ置換します。
    /// </remarks>
    /// <param name="jsonResponses">
    /// SalesforceレポートのJSON応答一覧です。
    /// </param>
    /// <param name="outputCsvPath">
    /// 統合CSVの保存先です。
    /// </param>
    /// <exception cref="InvalidDataException">
    /// レポートの列構成が一致しない、または明細が0件の場合に発生します。
    /// </exception>
    private static void ConvertReportJsonToCsv(IReadOnlyList<string> jsonResponses, string outputCsvPath)
    {
        if (jsonResponses.Count == 0)
        {
            throw new InvalidDataException("Salesforceレポートの取得結果がありません。");
        }

        List<string>? expectedColumns = null;
        List<string>? headers = null;

        var allRows = new List<List<string>>();

        foreach (var jsonResponse in jsonResponses)
        {
            using var document = JsonDocument.Parse(jsonResponse);
            var body = document.RootElement.GetProperty("result").GetProperty("body");

            var detailColumns = body
                .GetProperty("reportMetadata")
                .GetProperty("detailColumns")
                .EnumerateArray()
                .Select(column => column.GetString()!)
                .ToList();

            if (expectedColumns is null)
            {
                expectedColumns = detailColumns;

                var detailColumnInfo = body
                    .GetProperty("reportExtendedMetadata")
                    .GetProperty("detailColumnInfo");

                headers = detailColumns
                    .Select(column =>
                        detailColumnInfo.TryGetProperty(column, out var info) &&
                        info.TryGetProperty("label", out var label) ? label.GetString() ?? column : column)
                    .ToList();
            }
            else if (!expectedColumns.SequenceEqual(detailColumns, StringComparer.Ordinal))
            {
                throw new InvalidDataException("Salesforceレポートの列構成が分割取得の途中で変化しました。");
            }

            var factMap = body.GetProperty("factMap");
            foreach (var group in factMap.EnumerateObject())
            {
                if (!group.Value.TryGetProperty("rows", out var rows))
                {
                    continue;
                }

                foreach (var row in rows.EnumerateArray())
                {
                    var rowValues = row
                        .GetProperty("dataCells")
                        .EnumerateArray()
                        .Select(cell => cell.TryGetProperty("label", out var label) ? label.GetString() ?? string.Empty : string.Empty)
                        .ToList();

                    if (rowValues.Count != detailColumns.Count)
                    {
                        throw new InvalidDataException("Salesforceレポートの明細列数がヘッダー列数と一致しません。");
                    }

                    allRows.Add(rowValues);
                }
            }
        }

        if (allRows.Count == 0)
        {
            throw new InvalidDataException("Salesforceレポートの明細が0件です。");
        }

        var directory = Path.GetDirectoryName(outputCsvPath);

        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("CSVの保存先フォルダーを取得できません。");
        }

        Directory.CreateDirectory(directory);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(932);

        var temporaryPath = outputCsvPath + ".tmp";

        try
        {
            using (var writer = new StreamWriter(temporaryPath, false, encoding))
            {
                writer.WriteLine(string.Join(",", headers!.Select(EscapeCsvField)));

                foreach (var row in allRows)
                {
                    writer.WriteLine(string.Join(",", row.Select(EscapeCsvField)));
                }
            }

            File.Move(temporaryPath, outputCsvPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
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
    private int ReadTimeoutSeconds(string configPath)
    {
        var value = ReadRequiredSetting(configPath, "timeout_seconds");

        if (!int.TryParse(value, out var timeoutSeconds) ||
            timeoutSeconds < 10 ||
            timeoutSeconds > 600)
        {
            throw new InvalidDataException("salesforce.timeout_secondsは10～600の整数を指定してください。");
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
    private static async Task<string> RunSalesforceCliAsync(string sfPath, IReadOnlyList<string> arguments, int timeoutSeconds, CancellationToken cancellationToken)
    {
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

        // 引用符を付けずにArgumentListへ渡します。
        // ProcessStartInfo側が必要な引用符を処理します。
        startInfo.ArgumentList.Add(sfPath);

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo, };

        if (!process.Start())
        {
            throw new InvalidOperationException("Salesforce CLIを起動できませんでした。");
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        using var timeoutTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeoutTokenSource.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutTokenSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcess(process);

            // プロセス終了後に非同期読込みを完了させます。
            await Task.WhenAll(standardOutputTask, standardErrorTask);
            throw new TimeoutException($"Salesforce CLIがタイムアウトしました。 制限時間: {timeoutSeconds}秒");
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            await Task.WhenAll(standardOutputTask, standardErrorTask);
            throw;
        }

        var standardOutput = await standardOutputTask;
        var standardError = await standardErrorTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "Salesforce CLIの実行に失敗しました。" +
                Environment.NewLine +
                $"終了コード: {process.ExitCode}" +
                Environment.NewLine +
                standardError.Trim());
        }

        if (string.IsNullOrWhiteSpace(standardOutput))
        {
            throw new InvalidOperationException("Salesforce CLIから応答を取得できませんでした。");
        }

        return standardOutput;
    }

    /// <summary>
    /// 実行中のプロセスと子プロセスを可能な範囲で終了します。
    /// </summary>
    /// <param name="process">終了するプロセスです。</param>
    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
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
