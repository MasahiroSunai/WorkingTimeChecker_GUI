namespace WorkingTimeChecker.Core.Configuration;

/// <summary>
/// WorkingTimeCheckerの既定形式に従い、config.yamlの
/// スカラー値の読み取りとファイル全体の保存を行います。
/// </summary>
/// <remarks>
/// 配列、複雑なYAML構文、アンカーなどを扱う汎用YAMLパーサーではありません。
/// </remarks>
public sealed class ConfigFileService
{
    /// <summary>
    /// 設定ファイルの全行を読み込みます。
    /// </summary>
    /// <param name="configFilePath">読み込む設定ファイルのパスです。</param>
    /// <returns>設定ファイルの全行です。</returns>
    /// <exception cref="ArgumentException">
    /// 設定ファイルのパスが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 設定ファイルが存在しない場合に発生します。
    /// </exception>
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
    /// <param name="configFilePath">読み込む設定ファイルのパスです。</param>
    /// <param name="sectionName">親セクション名です。</param>
    /// <param name="keyName">取得するキー名です。</param>
    /// <returns>値が存在する場合は文字列、それ以外はnullです。</returns>
    /// <exception cref="ArgumentException">
    /// 設定ファイルのパスが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 設定ファイルが存在しない場合に発生します。
    /// </exception>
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
    /// <param name="configFilePath">読み込む設定ファイルのパスです。</param>
    /// <param name="sectionName">親セクション名です。</param>
    /// <param name="subSectionName">子セクション名です。</param>
    /// <param name="keyName">取得するキー名です。</param>
    /// <returns>値が存在する場合は文字列、それ以外はnullです。</returns>
    /// <exception cref="ArgumentException">
    /// 設定ファイルのパスが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 設定ファイルが存在しない場合に発生します。
    /// </exception>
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
    /// 設定内容をUTF-8の一時ファイルへ書き込み、
    /// 正式なconfig.yamlへ置換します。
    /// </summary>
    /// <param name="configFilePath">保存先の設定ファイルパスです。</param>
    /// <param name="content">保存する設定ファイルの全文です。</param>
    /// <exception cref="ArgumentException">
    /// 設定ファイルのパスが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// 保存内容がnullの場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// 保存先フォルダーを取得できない場合に発生します。
    /// </exception>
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
