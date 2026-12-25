namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce SOQL取得に使用する外部設定です。
/// </summary>
internal sealed record SalesforceSoqlSettings(string ApiVersion, string Query, IReadOnlyDictionary<string, string> FieldMapping)
{
    /// <summary>
    /// 指定した内部項目に対応するSalesforce項目名を取得します。
    /// </summary>
    public string GetField(string key)
    {
        if (!FieldMapping.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"SOQLの項目マッピングが未設定です: {key}");
        }

        return value;
    }
}
