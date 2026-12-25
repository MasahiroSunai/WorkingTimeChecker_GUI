using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Workload;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce CLIの導入状態、Org接続状態、
/// SOQL設定および勤怠明細へのアクセス権限を検証します。
/// </summary>
public sealed class SalesforceCliValidationService
{
    /// <summary>
    /// Salesforce CLI検証に必要な設定を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService _configFileService = new();

    /// <summary>
    /// Salesforce CLIの存在、Org接続状態、勤怠明細へのSOQLアクセスを確認します。
    /// </summary>
    /// <param name="configPath">実行時に使用するconfig.yamlのパスです。</param>
    /// <param name="writeLog">検証状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// writeLogがnullの場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// Salesforce CLIが見つからない場合に発生します。
    /// <exception cref="InvalidDataException">
    /// Salesforce設定またはSOQLの取得結果が不正な場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Salesforce CLIの起動、Org接続、またはSOQL実行に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="TimeoutException">
    /// Salesforce CLIが設定された制限時間内に完了しない場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    public async Task ValidateAsync(string configPath, Action<string> writeLog, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(writeLog);

        cancellationToken.ThrowIfCancellationRequested();

        var targetOrg = ReadRequiredSetting(configPath, "target_org");
        var timeoutSeconds = ReadTimeoutSeconds(configPath);
        var soqlSettings = new SalesforceSoqlSettingsReader().Read(configPath);
        var targetMonthText = _configFileService.ReadScalar(configPath, "system", "target_month");
        var targetMonth = CSharpWebAttendanceDownloadStep.ResolveTargetMonth(targetMonthText);
        var downloadStep = new CSharpWebAttendanceDownloadStep();
        var memberFilePath = downloadStep.ResolveMemberFilePath(configPath);

        if (!File.Exists(memberFilePath))
        {
            throw new FileNotFoundException("社員マスタCSVが見つかりません。", memberFilePath);
        }

        var employeeNumbers = CSharpWorkingTimeCheckerStep
            .ReadCheckMemberNumbers(memberFilePath)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(number => number, StringComparer.Ordinal)
            .ToArray();

        if (employeeNumbers.Length == 0)
        {
            throw new InvalidDataException("SOQLの取得対象社員が0名です。");
        }

        if (employeeNumbers.Any(number => string.IsNullOrWhiteSpace(number) || !number.All(char.IsDigit)))
        {
            throw new InvalidDataException("社員番号に数字以外の文字が含まれています。");
        }

        var sfPath = FindSalesforceCliPath();

        writeLog($"[OK] Salesforce CLI: {sfPath}");
        writeLog($"[OK] Salesforce接続先: {targetOrg}");
        writeLog($"[OK] Salesforce API Version: {soqlSettings.ApiVersion}");
        writeLog($"[OK] 対象年月: {targetMonth:yyyy/MM}");
        writeLog($"[OK] SOQL取得対象社員数: {employeeNumbers.Length}");

        await ValidateOrgConnectionAsync(sfPath, targetOrg, timeoutSeconds, writeLog, cancellationToken);
        await ValidateSoqlAccessAsync(sfPath, targetOrg, timeoutSeconds, soqlSettings, employeeNumbers, targetMonth, writeLog, cancellationToken);
    }

    private string ReadRequiredSetting(string configPath, string key)
    {
        var value = _configFileService.ReadScalar(configPath, "salesforce", key);

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"config.yamlにsalesforce.{key}が設定されていません。");
        }

        return value.Trim();
    }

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

    private static async Task ValidateOrgConnectionAsync(string sfPath, string targetOrg, int timeoutSeconds, Action<string> writeLog, CancellationToken cancellationToken)
    {
        writeLog(">> Salesforce接続状態を確認します");

        var result =
            await RunSalesforceCliAsync(
                sfPath,
                [
                    "org",
                    "display",
                    "--target-org",
                    targetOrg,
                    "--json",
                ],
                timeoutSeconds,
                cancellationToken);

        ValidateCliResponse(result, "Salesforce接続確認");

        writeLog("[OK] Salesforce接続状態: Connected");
    }

    /// <summary>
    /// 外部設定のSOQLを実行し、勤怠明細へのアクセスと
    /// CSV変換に必要な項目を確認します。
    /// </summary>
    private static async Task ValidateSoqlAccessAsync(
        string sfPath,
        string targetOrg,
        int timeoutSeconds,
        SalesforceSoqlSettings settings,
        IReadOnlyList<string> employeeNumbers,
        DateTime targetMonth,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        writeLog(">> Salesforce SOQL設定を確認します");

        var provider = new SalesforceSoqlProvider(
            (arguments, timeout, token) => RunSalesforceCliAsync(sfPath, arguments, timeout, token),
            settings);

        // 通常実行と同じSOQLを生成し、
        // 検証時は最大1件だけ取得します。
        var query = provider.BuildQuery(employeeNumbers, targetMonth) + " LIMIT 1";
        var queryPath = Path.Combine(Path.GetTempPath(), $"WorkingTimeChecker_ValidateSOQL_{Guid.NewGuid():N}.soql");
        var temporaryCsvPath = Path.Combine(Path.GetTempPath(), $"WorkingTimeChecker_ValidateCSV_{Guid.NewGuid():N}.csv");

        try
        {
            await File.WriteAllTextAsync(queryPath, query, new UTF8Encoding(false), cancellationToken);

            var arguments = new List<string>
            {
                "data", "query",
                "--target-org", targetOrg,
                "--file", queryPath,
                "--json"
            };

            if (!string.Equals(settings.ApiVersion, "auto", StringComparison.OrdinalIgnoreCase))
            {
                arguments.Add("--api-version");
                arguments.Add(settings.ApiVersion);
            }

            var result = await RunSalesforceCliAsync(sfPath, arguments, timeoutSeconds, cancellationToken);

            ValidateCliResponse(result, "Salesforce SOQLアクセス確認");

            var convertedCount = SalesforceSoqlCsvConverter.Convert(result, targetMonth, temporaryCsvPath, settings);

            writeLog("[OK] Salesforce SOQLアクセス確認完了");

            if (convertedCount > 0)
            {
                writeLog("[OK] SOQL項目マッピング確認完了");
                writeLog("[OK] CSV変換確認完了");
            }
            else
            {
                writeLog("[WARN] 対象月の勤怠明細が0件のため、項目マッピングと実データの変換は未確認です。");
            }
        }
        finally
        {
            if (File.Exists(queryPath))
                File.Delete(queryPath);

            if (File.Exists(temporaryCsvPath))
                File.Delete(temporaryCsvPath);
        }
    }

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

        var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeoutTokenSource.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutTokenSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcess(process);
            throw new TimeoutException($"Salesforce CLIがタイムアウトしました。制限時間: {timeoutSeconds}秒");
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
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

        return standardOutput;
    }

    private static void ValidateCliResponse(string json, string operationName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException($"{operationName}で応答を取得できませんでした。");
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var cliStatus = TryGetInt32(root, "status");
        var httpStatus = default(int?);
        var errorDetails = string.Empty;

        if (root.TryGetProperty("result", out var result))
        {
            httpStatus = TryGetInt32(result, "statusCode");
            if (result.TryGetProperty("body", out var body))
            {
                errorDetails = body.ToString();
            }
        }

        if (cliStatus is not null && cliStatus != 0)
        {
            throw new InvalidOperationException(
                $"{operationName}に失敗しました。" +
                Environment.NewLine +
                $"CLI status: {cliStatus}" +
                Environment.NewLine +
                errorDetails);
        }

        if (httpStatus is >= 400)
        {
            throw new InvalidOperationException(
                $"{operationName}に失敗しました。" +
                Environment.NewLine +
                $"HTTP status: {httpStatus}" +
                Environment.NewLine +
                errorDetails);
        }
    }

    private static int? TryGetInt32(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var numberValue))
        {
            return numberValue;
        }

        if (property.ValueKind == JsonValueKind.String && int.TryParse(property.GetString(), out var stringValue))
        {
            return stringValue;
        }

        return null;
    }

    private static string FindSalesforceCliPath()
    {
        var candidates =
            new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "sf", "bin", "sf.cmd"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sf", "bin", "sf.cmd"),
            };

        var existingPath = candidates.FirstOrDefault(File.Exists);

        if (existingPath is not null)
        {
            return existingPath;
        }

        throw new FileNotFoundException(
            "Salesforce CLIが見つかりません。" +
            Environment.NewLine +
            "Salesforce CLIをインストールし、アプリを再起動してください。");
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
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
