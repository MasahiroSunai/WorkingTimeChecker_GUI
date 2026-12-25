using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce SOQLの勤怠明細を既存のWeb勤怠CSV形式へ変換します。
/// </summary>
internal static class SalesforceSoqlCsvConverter
{
    private static readonly string[] Headers =
    [
        "社員番号",
        "社員名称: 社員名",
        "勤務日",
        "ワーク番号: ワーク名",
        "ワーク番号: ワーク開始予定日",
        "ワーク番号: ワーク完了予定日",
        "備考",
        "時間・分"
    ];

    /// <summary>
    /// SOQL応答を既存のWeb勤怠CSV形式へ変換します。
    /// </summary>
    /// <param name="jsonResponse">Salesforce CLIのJSON応答です。</param>
    /// <param name="targetMonth">取得対象月です。</param>
    /// <param name="outputCsvPath">CSV出力先です。</param>
    /// <param name="settings">SOQL取得に使用する外部設定です。</param>
    /// <returns>出力した勤怠明細件数です。</returns>
    public static int Convert(string jsonResponse, DateTime targetMonth, string outputCsvPath, SalesforceSoqlSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonResponse);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputCsvPath);
        ArgumentNullException.ThrowIfNull(settings);

        using var document = JsonDocument.Parse(jsonResponse);
        var root = document.RootElement;

        var result = root.TryGetProperty("result", out var wrappedResult) ? wrappedResult : root;

        if (root.TryGetProperty("status", out var status) && status.GetInt32() != 0)
            throw new InvalidDataException("SOQLの実行結果が正常ではありません。");

        if (!result.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("SOQLの取得結果が不完全です。");

        var records = result.GetProperty("records");

        if (records.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("SOQLの明細データが不正です。");

        var firstDay = new DateTime(targetMonth.Year, targetMonth.Month, 1);
        var nextMonth = firstDay.AddMonths(1);

        var rows = new List<string[]>();
        var recordIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var record in records.EnumerateArray())
        {
            var id = GetString(record, settings.GetField("id"));

            if (string.IsNullOrWhiteSpace(id) || !recordIds.Add(id))
                throw new InvalidDataException($"SOQLの明細IDが不正または重複しています: {id}");

            var employeeNumber = GetString(record, settings.GetField("employee_number"));
            var workDateText = GetString(record, settings.GetField("work_date"));
            var workName = GetString(record, settings.GetField("work_name"));
            var note = GetString(record, settings.GetField("note"));

            if (!DateTime.TryParseExact(workDateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var workDate))
                throw new InvalidDataException($"勤務日が不正です: {workDateText}");

            if (workDate < firstDay || workDate >= nextMonth)
                throw new InvalidDataException($"対象月以外の勤怠明細が含まれています: {workDateText}");

            var employeeNameText = GetString(record, settings.GetField("employee_name"));
            var separatorIndex = employeeNameText.IndexOf('_');

            if (separatorIndex < 0)
                throw new InvalidDataException($"社員番号_社員名の形式が不正です: {employeeNameText}");

            var numberFromName = employeeNameText.Substring(0, separatorIndex);
            var employeeName = employeeNameText.Substring(separatorIndex + 1);

            if (!string.Equals(numberFromName, employeeNumber, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(employeeName))
            {
                throw new InvalidDataException($"社員番号と社員氏名の情報が不正です: {employeeNameText}");
            }

            var minutesElement = GetFieldElement(record, settings.GetField("working_minutes"));

            if (minutesElement.ValueKind != JsonValueKind.Number ||
                !minutesElement.TryGetDecimal(out var minutes) || minutes < 0)
                throw new InvalidDataException($"工数が不正です: {id}");

            var startDate = GetString(record, settings.GetField("work_start_date"));
            var endDate = GetString(record, settings.GetField("work_end_date"));

            var values = Enumerable.Repeat("-", Headers.Length).ToArray();

            SetValue(values, "社員番号", employeeNumber);
            SetValue(values, "社員名称: 社員名", employeeName);
            SetValue(values, "勤務日", workDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture));
            SetValue(values, "ワーク番号: ワーク名", workName);
            SetValue(values, "ワーク番号: ワーク開始予定日", FormatDate(startDate));
            SetValue(values, "ワーク番号: ワーク完了予定日", FormatDate(endDate));
            SetValue(values, "備考", string.IsNullOrEmpty(note) ? "-" : note);
            SetValue(values, "時間・分", minutes.ToString(CultureInfo.InvariantCulture));

            rows.Add(values);
        }

        WriteCsv(rows, outputCsvPath);
        return rows.Count;
    }

    /// <summary>
    /// ドット区切りの項目名からJSONの値を取得します。
    /// </summary>
    private static JsonElement GetFieldElement(JsonElement record, string fieldPath)
    {
        var current = record;

        foreach (var propertyName in fieldPath.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(propertyName, out var value))
            {
                throw new InvalidDataException($"SOQLの取得結果に項目がありません: {fieldPath}");
            }

            current = value;
        }

        return current;
    }

    /// <summary>
    /// JSONから文字列を取得します。nullは空文字列として扱います。
    /// </summary>
    private static string GetString(JsonElement record, string fieldPath)
    {
        var value = GetFieldElement(record, fieldPath);

        if (value.ValueKind == JsonValueKind.Null)
            return "";

        return value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : value.ToString();
    }

    /// <summary>
    /// Salesforceの日付文字列をCSV形式へ変換します。
    /// </summary>
    private static string FormatDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "-";

        if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            throw new InvalidDataException($"ワーク予定日が不正です: {value}");

        return date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 列名から出力位置を特定して値を設定します。
    /// </summary>
    private static void SetValue(string[] values, string columnName, string value)
    {
        var index = Array.IndexOf(Headers, columnName);

        if (index < 0)
            throw new InvalidOperationException($"CSV列が定義されていません: {columnName}");

        values[index] = value;
    }

    /// <summary>
    /// CSVの特殊文字をエスケープします。
    /// </summary>
    private static string EscapeCsvField(string value)
    {
        if (!value.Contains(',') && !value.Contains('"') &&
            !value.Contains('\r') && !value.Contains('\n'))
            return value;

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// CP932形式のCSVを一時ファイルへ作成し、正常終了後に出力先へ反映します。
    /// </summary>
    private static void WriteCsv(IReadOnlyList<string[]> rows, string outputCsvPath)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var encoding = Encoding.GetEncoding(932);
        var fullPath = Path.GetFullPath(outputCsvPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("CSV出力先フォルダーが不正です。");

        Directory.CreateDirectory(directory);

        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using (var writer = new StreamWriter(temporaryPath, false, encoding))
            {
                writer.WriteLine(string.Join(",", Headers.Select(EscapeCsvField)));

                foreach (var row in rows)
                    writer.WriteLine(string.Join(",", row.Select(EscapeCsvField)));
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
