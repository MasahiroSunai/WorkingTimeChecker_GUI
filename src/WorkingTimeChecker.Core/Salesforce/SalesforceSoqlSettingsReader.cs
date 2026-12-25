using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace WorkingTimeChecker.Core.Salesforce;

/// <summary>
/// Salesforce SOQL専用設定を読み込み、検証します。
/// </summary>
internal sealed class SalesforceSoqlSettingsReader
{
    private const string SettingsFileName = "salesforce-soql.yaml";

    private static readonly string[] RequiredFieldKeys =
    [
        "id",
        "employee_number",
        "employee_name",
        "work_date",
        "work_name",
        "working_minutes",
        "note",
        "work_start_date",
        "work_end_date"
    ];

    /// <summary>
    /// config.yamlと同じフォルダーにあるSOQL設定を読み込みます。
    /// </summary>
    public SalesforceSoqlSettings Read(string configPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);

        var directory = Path.GetDirectoryName(Path.GetFullPath(configPath))
            ?? throw new InvalidOperationException("設定フォルダーを取得できません。");

        var settingsPath = Path.Combine(directory, SettingsFileName);

        if (!File.Exists(settingsPath))
        {
            throw new FileNotFoundException("Salesforce SOQL設定ファイルが見つかりません。", settingsPath);
        }

        using var reader = new StreamReader(settingsPath, Encoding.UTF8);
        var yaml = new YamlStream();
        yaml.Load(reader);

        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new InvalidDataException("SOQL設定ファイルの形式が不正です。");
        }

        var apiVersion = ReadScalar(root, "api_version");

        if (!string.Equals(apiVersion, "auto", StringComparison.OrdinalIgnoreCase) &&
            !Regex.IsMatch(apiVersion, @"^[0-9]+\.[0-9]+$"))
        {
            throw new InvalidDataException("api_versionはautoまたは68.0などの形式で指定してください。");
        }

        var attendance = ReadMapping(root, "attendance");
        var query = ReadScalar(attendance, "query");
        var mappingNode = ReadMapping(attendance, "field_mapping");
        var fieldMapping = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var key in RequiredFieldKeys)
        {
            fieldMapping.Add(key, ReadScalar(mappingNode, key));
        }

        if (!query.Contains("{EMPLOYEE_IDS}", StringComparison.Ordinal) ||
            !query.Contains("{MONTH_START}", StringComparison.Ordinal) ||
            !query.Contains("{NEXT_MONTH_START}", StringComparison.Ordinal))
        {
            throw new InvalidDataException("SOQLに必要なプレースホルダーがありません。");
        }

        return new SalesforceSoqlSettings(apiVersion, query, fieldMapping);
    }

    private static string ReadScalar(YamlMappingNode parent, string key)
    {
        if (!parent.Children.TryGetValue(new YamlScalarNode(key), out var node) ||
            node is not YamlScalarNode scalar ||
            string.IsNullOrWhiteSpace(scalar.Value))
        {
            throw new InvalidDataException($"SOQL設定が未設定または不正です: {key}");
        }

        return scalar.Value.Trim();
    }

    private static YamlMappingNode ReadMapping(YamlMappingNode parent, string key)
    {
        if (!parent.Children.TryGetValue(new YamlScalarNode(key), out var node) ||
            node is not YamlMappingNode mapping)
        {
            throw new InvalidDataException($"SOQL設定の構造が不正です: {key}");
        }

        return mapping;
    }
}
