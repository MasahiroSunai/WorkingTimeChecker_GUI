using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce CLIの導入状態、Org接続状態、
/// レポート参照権限を検証します。
/// </summary>
public sealed class SalesforceCliValidationService
{
    /// <summary>
    /// Salesforce CLI検証に必要な設定を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService
        _configFileService =
            new();

    /// <summary>
    /// Salesforce CLIの存在、Org接続状態、指定レポートへのアクセスを確認します。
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
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Salesforce設定またはレポートIDが不正な場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Salesforce CLIの起動、Org接続、またはレポートアクセス確認に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="TimeoutException">
    /// Salesforce CLIが設定された制限時間内に完了しない場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    public async Task ValidateAsync(
        string configPath,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            configPath);

        ArgumentNullException.ThrowIfNull(
            writeLog);

        cancellationToken
            .ThrowIfCancellationRequested();

        var targetOrg =
            ReadRequiredSetting(
                configPath,
                "target_org");

        var reportId =
            ReadRequiredSetting(
                configPath,
                "report_id");

        var timeoutSeconds =
            ReadTimeoutSeconds(
                configPath);

        ValidateReportId(
            reportId);

        var sfPath =
            FindSalesforceCliPath();

        writeLog(
            "[OK] Salesforce CLI: " +
            sfPath);

        writeLog(
            "[OK] Salesforce接続先: " +
            targetOrg);

        await ValidateOrgConnectionAsync(
            sfPath,
            targetOrg,
            timeoutSeconds,
            writeLog,
            cancellationToken);

        await ValidateReportAccessAsync(
            sfPath,
            targetOrg,
            reportId,
            timeoutSeconds,
            writeLog,
            cancellationToken);
    }

    private string ReadRequiredSetting(
        string configPath,
        string key)
    {
        var value =
            _configFileService.ReadScalar(
                configPath,
                "salesforce",
                key);

        if (string.IsNullOrWhiteSpace(
                value))
        {
            throw new InvalidDataException(
                "config.yamlにsalesforce." +
                key +
                "が設定されていません。");
        }

        return value.Trim();
    }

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

    private static void ValidateReportId(
        string reportId)
    {
        if ((reportId.Length != 15 &&
             reportId.Length != 18) ||
            !reportId.All(
                character =>
                    char.IsLetterOrDigit(
                        character)))
        {
            throw new InvalidDataException(
                "salesforce.report_idは" +
                "15桁または18桁の英数字で指定してください。");
        }
    }

    private static async Task ValidateOrgConnectionAsync(
        string sfPath,
        string targetOrg,
        int timeoutSeconds,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        writeLog(
            ">> Salesforce接続状態を確認します");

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

        ValidateCliResponse(
            result,
            "Salesforce接続確認");

        writeLog(
            "[OK] Salesforce接続状態: Connected");
    }

    private static async Task ValidateReportAccessAsync(
        string sfPath,
        string targetOrg,
        string reportId,
        int timeoutSeconds,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        writeLog(
            ">> Salesforceレポートへのアクセスを確認します");

        var endpoint =
            "/services/data/v68.0/" +
            "analytics/reports/" +
            reportId +
            "?includeDetails=false";

        var result =
            await RunSalesforceCliAsync(
                sfPath,
                [
                    "api",
                    "request",
                    "rest",
                    endpoint,
                    "--target-org",
                    targetOrg,
                    "--method",
                    "GET",
                    "--json",
                ],
                timeoutSeconds,
                cancellationToken);

        ValidateCliResponse(
            result,
            "Salesforceレポートアクセス確認");

        writeLog(
            "[OK] Salesforceレポートアクセス: " +
            reportId);
    }

    private static async Task<string>
    RunSalesforceCliAsync(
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
                .ReadToEndAsync(
                    cancellationToken);

        var standardErrorTask =
            process.StandardError
                .ReadToEndAsync(
                    cancellationToken);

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
            when (!cancellationToken
                .IsCancellationRequested)
        {
            TryKillProcess(
                process);

            throw new TimeoutException(
                "Salesforce CLIがタイムアウトしました。" +
                $"制限時間: {timeoutSeconds}秒");
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(
                process);

            throw;
        }

        var standardOutput =
            await standardOutputTask;

        var standardError =
            await standardErrorTask;

        if (process.ExitCode != 0 &&
            string.IsNullOrWhiteSpace(
                standardOutput))
        {
            throw new InvalidOperationException(
                "Salesforce CLIの実行に失敗しました。" +
                Environment.NewLine +
                standardError.Trim());
        }

        return standardOutput;
    }

    private static void ValidateCliResponse(
        string json,
        string operationName)
    {
        if (string.IsNullOrWhiteSpace(
                json))
        {
            throw new InvalidOperationException(
                operationName +
                "で応答を取得できませんでした。");
        }

        using var document =
            JsonDocument.Parse(
                json);

        var root =
            document.RootElement;

        var cliStatus =
            TryGetInt32(
                root,
                "status");

        var httpStatus =
            default(int?);

        var errorDetails =
            string.Empty;

        if (root.TryGetProperty(
                "result",
                out var result))
        {
            httpStatus =
                TryGetInt32(
                    result,
                    "statusCode");

            if (result.TryGetProperty(
                    "body",
                    out var body))
            {
                errorDetails =
                    body.ToString();
            }
        }

        if (cliStatus is not null &&
            cliStatus != 0)
        {
            throw new InvalidOperationException(
                operationName +
                "に失敗しました。" +
                Environment.NewLine +
                $"CLI status: {cliStatus}" +
                Environment.NewLine +
                errorDetails);
        }

        if (httpStatus is >= 400)
        {
            throw new InvalidOperationException(
                operationName +
                "に失敗しました。" +
                Environment.NewLine +
                $"HTTP status: {httpStatus}" +
                Environment.NewLine +
                errorDetails);
        }
    }

    private static int? TryGetInt32(
        JsonElement element,
        string propertyName)
    {
        if (!element.TryGetProperty(
                propertyName,
                out var property))
        {
            return null;
        }

        if (property.ValueKind ==
            JsonValueKind.Number &&
            property.TryGetInt32(
                out var numberValue))
        {
            return numberValue;
        }

        if (property.ValueKind ==
            JsonValueKind.String &&
            int.TryParse(
                property.GetString(),
                out var stringValue))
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

        var existingPath =
            candidates.FirstOrDefault(
                File.Exists);

        if (existingPath is not null)
        {
            return existingPath;
        }

        throw new FileNotFoundException(
            "Salesforce CLIが見つかりません。" +
            Environment.NewLine +
            "Salesforce CLIをインストールし、" +
            "アプリを再起動してください。");
    }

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
        }
        catch (System.ComponentModel
            .Win32Exception)
        {
        }
    }
}
