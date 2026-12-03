namespace WorkingTimeChecker.Core.Configuration;

/// <summary>
/// YAML形式のアプリ設定を読み書きします。
/// </summary>
public sealed class ConfigFileService
{
    /// <summary>
    /// 設定ファイルの全行を読み込みます。
    /// </summary>
    public IReadOnlyList<string> ReadAllLines(
        string configFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configFilePath);
        if (!File.Exists(configFilePath))
        {
            throw new FileNotFoundException("config.yamlが見つかりません。", configFilePath);
        }
        return File.ReadAllLines(configFilePath);
    }

    /// <summary>
    /// 2階層のYAML値を取得します (例: system -> target_month)。
    /// </summary>
    public string? ReadScalar(
        string configFilePath,
        string sectionName,
        string keyName)
    {
        var lines = ReadAllLines(configFilePath);
        return FindYamlValue(lines, sectionName, keyName);
    }

    /// <summary>
    /// 3階層のYAML値を取得します (例: confluence -> dndev -> url)。
    /// </summary>
    public string? ReadScalar(
        string configFilePath,
        string sectionName,
        string subSectionName,
        string keyName)
    {
        var lines = ReadAllLines(configFilePath);
        return FindNestedYamlValue(lines, sectionName, subSectionName, keyName);
    }

    /// <summary>
    /// 設定内容を一時ファイル経由で保存します。
    /// </summary>
    public void WriteAllText(
        string configFilePath,
        string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configFilePath);
        ArgumentNullException.ThrowIfNull(content);

        var directory = Path.GetDirectoryName(configFilePath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("設定ファイルの保存先フォルダーを取得できません。");
        }

        Directory.CreateDirectory(directory);
        var temporaryFilePath = configFilePath + ".tmp";
        try
        {
            File.WriteAllText(
                temporaryFilePath,
                content,
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporaryFilePath, configFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryFilePath))
            {
                File.Delete(temporaryFilePath);
            }
        }
    }

    private static string? FindYamlValue(
        IReadOnlyList<string> lines,
        string sectionName,
        string keyName)
    {
        var inTargetSection = false;
        var sectionIndent = -1;

        foreach (var sourceLine in lines)
        {
            var line = RemoveYamlComment(sourceLine);
            if (string.IsNullOrWhiteSpace(line)) continue;

            var trimmedLine = line.Trim();
            var indent = line.Length - line.TrimStart().Length;

            if (trimmedLine.Equals(sectionName + ":", StringComparison.Ordinal))
            {
                inTargetSection = true;
                sectionIndent = indent;
                continue;
            }

            if (!inTargetSection) continue;
            if (indent <= sectionIndent) return null;

            var valuePrefix = keyName + ":";
            if (!trimmedLine.StartsWith(valuePrefix, StringComparison.Ordinal)) continue;

            var value = trimmedLine[valuePrefix.Length..].Trim();
            return UnquoteYamlValue(value);
        }
        return null;
    }

    private static string? FindNestedYamlValue(
        IReadOnlyList<string> lines,
        string sectionName,
        string subSectionName,
        string keyName)
    {
        var inTargetSection = false;
        var sectionIndent = -1;
        var inSubSection = false;
        var subSectionIndent = -1;

        foreach (var sourceLine in lines)
        {
            var line = RemoveYamlComment(sourceLine);
            if (string.IsNullOrWhiteSpace(line)) continue;

            var trimmedLine = line.Trim();
            var indent = line.Length - line.TrimStart().Length;

            if (!inTargetSection)
            {
                if (trimmedLine.Equals(sectionName + ":", StringComparison.Ordinal))
                {
                    inTargetSection = true;
                    sectionIndent = indent;
                }
                continue;
            }

            if (indent <= sectionIndent)
            {
                // 親セクションを抜けた
                return null;
            }

            if (!inSubSection)
            {
                if (trimmedLine.Equals(subSectionName + ":", StringComparison.Ordinal))
                {
                    inSubSection = true;
                    subSectionIndent = indent;
                }
                continue;
            }

            if (indent <= subSectionIndent)
            {
                // サブセクションを抜けた
                return null;
            }

            var valuePrefix = keyName + ":";
            if (!trimmedLine.StartsWith(valuePrefix, StringComparison.Ordinal)) continue;

            var value = trimmedLine[valuePrefix.Length..].Trim();
            return UnquoteYamlValue(value);
        }
        return null;
    }

    private static string RemoveYamlComment(string line)
    {
        var isInsideSingleQuote = false;
        var isInsideDoubleQuote = false;

        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '\'' && !isInsideDoubleQuote)
            {
                isInsideSingleQuote = !isInsideSingleQuote;
                continue;
            }
            if (character == '"' && !isInsideSingleQuote)
            {
                isInsideDoubleQuote = !isInsideDoubleQuote;
                continue;
            }
            if (character == '#' && !isInsideSingleQuote && !isInsideDoubleQuote)
            {
                return line[..index];
            }
        }
        return line;
    }

    private static string UnquoteYamlValue(string value)
    {
        if (value.Length < 2) return value;

        var hasDoubleQuotes = value.StartsWith('"') && value.EndsWith('"');
        var hasSingleQuotes = value.StartsWith('\'') && value.EndsWith('\'');

        if (hasDoubleQuotes || hasSingleQuotes)
        {
            return value[1..^1];
        }
        return value;
    }
}
