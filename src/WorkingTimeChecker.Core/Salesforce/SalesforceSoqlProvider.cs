using System.Globalization;
using System.Text.Json;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce CLIのSOQLを使用してWeb勤怠明細を取得します。
/// </summary>
/// <remarks>
/// 取得対象は指定月の1か月分です。
/// 社員番号は社員マスタから取得した比較対象者を使用します。
/// </remarks>
internal sealed class SalesforceSoqlProvider
{
    /// <summary>
    /// Salesforce CLIを実行する処理です。
    /// </summary>
    private readonly Func<IReadOnlyList<string>, int, CancellationToken, Task<string>> _runCliAsync;

    /// <summary>
    /// SOQL取得に使用する外部設定です。
    /// </summary>
    private readonly SalesforceSoqlSettings _settings;


    /// <summary>
    /// SOQL取得Providerを初期化します。
    /// </summary>
    /// <param name="runCliAsync">Salesforce CLIを実行する処理です。</param>
    /// <param name="settings">SOQL取得に使用する外部設定です。</param>
    public SalesforceSoqlProvider(Func<IReadOnlyList<string>, int, CancellationToken, Task<string>> runCliAsync, SalesforceSoqlSettings settings)
    {
        _runCliAsync = runCliAsync ?? throw new ArgumentNullException(nameof(runCliAsync));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>
    /// 指定社員の対象月の勤怠明細を取得し、Web勤怠CSVへ変換します。
    /// </summary>
    /// <param name="targetOrg">Salesforceの接続先Orgです。</param>
    /// <param name="employeeNumbers">取得対象の社員番号一覧です。</param>
    /// <param name="targetMonth">取得対象月です。</param>
    /// <param name="outputCsvPath">CSV出力先です。</param>
    /// <param name="timeoutSeconds">Salesforce CLIの制限時間です。</param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <returns>CSVへ出力した明細件数です。</returns>
    public async Task<int> DownloadAsync(
        string targetOrg,
        IReadOnlyList<string> employeeNumbers,
        DateTime targetMonth,
        string outputCsvPath,
        int timeoutSeconds,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetOrg);
        ArgumentNullException.ThrowIfNull(employeeNumbers);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputCsvPath);
        ArgumentNullException.ThrowIfNull(writeLog);

        cancellationToken.ThrowIfCancellationRequested();

        var numbers = employeeNumbers.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        if (numbers.Length == 0)
            throw new InvalidDataException("SOQLの取得対象社員が0名です。");

        if (numbers.Any(number => string.IsNullOrWhiteSpace(number) || !number.All(char.IsDigit)))
            throw new InvalidDataException("社員番号に数字以外の文字が含まれています。");

        var query = BuildQuery(numbers, targetMonth);

        writeLog($">> Salesforce SOQL取得開始: {targetMonth:yyyy/MM}");
        writeLog($"[INFO] 取得対象社員数: {numbers.Length}");

        string jsonResponse;
        var queryPath = Path.Combine(Path.GetTempPath(), $"WorkingTimeChecker_SOQL_{Guid.NewGuid():N}.soql");

        try
        {
            await File.WriteAllTextAsync(queryPath, query, cancellationToken);

            var arguments = new List<string>
            {
                "data", "query",
                "--target-org", targetOrg,
                "--file", queryPath,
                "--json"
            };

            if (!string.Equals(_settings.ApiVersion, "auto", StringComparison.OrdinalIgnoreCase))
            {
                arguments.Add("--api-version");
                arguments.Add(_settings.ApiVersion);
            }

            writeLog($"[INFO] Salesforce API Version: {_settings.ApiVersion}");
            jsonResponse = await _runCliAsync(arguments, timeoutSeconds, cancellationToken);
        }
        finally
        {
            if (File.Exists(queryPath)) File.Delete(queryPath);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var recordCount = ValidateResponse(jsonResponse);

        writeLog($"[OK] Salesforce SOQL取得件数: {recordCount}");

        writeLog(">> SOQL取得結果をWeb勤怠CSVへ変換します");

        var convertedCount = SalesforceSoqlCsvConverter.Convert(jsonResponse, targetMonth, outputCsvPath, _settings);

        if (convertedCount != recordCount)
            throw new InvalidDataException($"SOQL取得件数とCSV変換件数が一致しません: {recordCount} / {convertedCount}");

        writeLog($"[OK] Web勤怠CSV変換完了: {convertedCount}件");
        writeLog($"[OK] 出力先: {outputCsvPath}");

        return convertedCount;
    }

    /// <summary>
    /// 指定社員・対象月の勤怠明細を取得するSOQLを生成します。
    /// </summary>
    /// <param name="employeeNumbers">取得対象社員番号です。</param>
    /// <param name="targetMonth">取得対象月です。</param>
    /// <returns>Salesforce CLIへ渡すSOQLです。</returns>
    internal string BuildQuery(IReadOnlyList<string> employeeNumbers, DateTime targetMonth)
    {
        var firstDay = new DateTime(targetMonth.Year, targetMonth.Month, 1);
        var nextMonth = firstDay.AddMonths(1);
        var lastDay = nextMonth.AddDays(-1);
        var culture = CultureInfo.InvariantCulture;
        var employeeFilter = string.Join(",", employeeNumbers.Select(number => $"'{number}'"));

        var query = _settings.Query
            .Replace("{YYYY}", firstDay.ToString("yyyy", culture), StringComparison.Ordinal)
            .Replace("{YY}", firstDay.ToString("yy", culture), StringComparison.Ordinal)
            .Replace("{MM}", firstDay.ToString("MM", culture), StringComparison.Ordinal)
            .Replace("{M}", firstDay.Month.ToString(culture), StringComparison.Ordinal)
            .Replace("{YYYY-MM}", firstDay.ToString("yyyy-MM", culture), StringComparison.Ordinal)
            .Replace("{target_month}", firstDay.ToString("yyyy-MM", culture), StringComparison.Ordinal)
            .Replace("{MONTH_START}", firstDay.ToString("yyyy-MM-dd", culture), StringComparison.Ordinal)
            .Replace("{MONTH_END}", lastDay.ToString("yyyy-MM-dd", culture), StringComparison.Ordinal)
            .Replace("{NEXT_MONTH_START}", nextMonth.ToString("yyyy-MM-dd", culture), StringComparison.Ordinal)
            .Replace("{EMPLOYEE_IDS}", employeeFilter, StringComparison.Ordinal);

        if (query.Contains('{') || query.Contains('}'))
        {
            throw new InvalidDataException("SOQLに未置換のプレースホルダーがあります。");
        }

        return query;
    }

    /// <summary>
    /// SOQLの取得結果が正常かつ全件取得済みであることを検証します。
    /// </summary>
    /// <param name="jsonResponse">Salesforce CLIのJSON応答です。</param>
    /// <returns>取得した明細件数です。</returns>
    private static int ValidateResponse(string jsonResponse)
    {
        using var document = JsonDocument.Parse(jsonResponse);
        var root = document.RootElement;

        if (root.TryGetProperty("status", out var status) && status.GetInt32() != 0)
            throw new InvalidDataException("Salesforce SOQLの実行に失敗しました。");

        var result = root.TryGetProperty("result", out var wrappedResult) ? wrappedResult : root;

        if (!result.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("Salesforce SOQLの取得結果が不完全です。");

        if (!result.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Salesforce SOQLの明細データが不正です。");

        var recordCount = records.GetArrayLength();

        if (result.TryGetProperty("totalSize", out var totalSize) && totalSize.GetInt32() != recordCount)
            throw new InvalidDataException($"Salesforce SOQLの取得件数が一致しません: {totalSize.GetInt32()} / {recordCount}");

        return recordCount;
    }
}
