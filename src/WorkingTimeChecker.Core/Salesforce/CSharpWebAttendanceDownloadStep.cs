using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Salesforce;

public sealed class CSharpWebAttendanceDownloadStep
{
    private readonly ConfigFileService _configFileService = new();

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

    private int ReadTimeoutSeconds(string configPath)
    {
        var val = ReadRequiredSetting(configPath, "timeout_seconds");
        return int.TryParse(val, out var sec) ? sec : 120;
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

    private static async Task<string> RunSalesforceCliAsync(string sfPath, IReadOnlyList<string> arguments, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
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
        foreach (var arg in arguments) startInfo.ArgumentList.Add(arg);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Salesforce CLIを起動できませんでした。");
        var outTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);
        var stdout = await outTask;
        var stderr = await errTask;

        if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidOperationException($"Salesforce CLI実行失敗: {stderr}");
        }
        return stdout;
    }
}
