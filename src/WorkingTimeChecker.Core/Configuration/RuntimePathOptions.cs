namespace WorkingTimeChecker.Core.Configuration;

/// <summary>
/// CLIが使用する実行時パスを管理します。
/// </summary>
public static class RuntimePathOptions
{
    /// <summary>
    /// コマンドラインで指定されたconfig.yamlの上書きパスです。
    /// </summary>
    private static string? _configPathOverride;

    /// <summary>
    /// コマンドラインで指定されたログフォルダーの上書きパスです。
    /// </summary>
    private static string? _logDirectoryOverride;

    /// <summary>
    /// 既定のconfigフォルダーを含むアプリケーション基準フォルダーを取得します。
    /// </summary>
    public static string ApplicationDirectory =>
        FindApplicationDirectory();

    /// <summary>
    /// 従来の設定フォルダーです。
    /// </summary>
    public static string ConfigDirectory =>
        Path.Combine(
            ApplicationDirectory,
            "config");

    /// <summary>
    /// 実行時に使用するconfig.yamlです。
    /// --configが指定された場合は指定値を使用します。
    /// </summary>
    public static string ConfigPath =>
        _configPathOverride
        ?? Path.Combine(
            ConfigDirectory,
            "config.yaml");

    /// <summary>
    /// 実行時に使用するログフォルダーです。
    /// --log-directoryが指定された場合は指定値を使用します。
    /// </summary>
    public static string LogDirectory =>
        _logDirectoryOverride
        ?? Path.Combine(
            ApplicationDirectory,
            "logs");

    /// <summary>
    /// CLI実行時に使用する設定ファイルとログフォルダーを上書きします。
    /// </summary>
    /// <param name="configPath">
    /// config.yamlの上書きパスです。
    /// </param>
    /// <param name="logDirectory">
    /// ログフォルダーの上書きパスです。
    /// </param>
    public static void Configure(
        string? configPath,
        string? logDirectory)
    {
        _configPathOverride = configPath;
        _logDirectoryOverride = logDirectory;
    }

    private static string FindApplicationDirectory()
    {
        var executableDirectory =
            new DirectoryInfo(
                AppContext.BaseDirectory);

        var foundDirectory =
            FindConfigDirectory(
                executableDirectory);

        if (foundDirectory is not null)
        {
            return foundDirectory;
        }

        var currentDirectory =
            new DirectoryInfo(
                Directory.GetCurrentDirectory());

        foundDirectory =
            FindConfigDirectory(
                currentDirectory);

        if (foundDirectory is not null)
        {
            return foundDirectory;
        }

        throw new DirectoryNotFoundException(
            "WorkingTimeCheckerの設定フォルダーが" +
            "見つかりません。" +
            Environment.NewLine +
            "config.yamlを--configで指定するか、" +
            "exeと同じフォルダーに" +
            "config\\config.yamlを配置してください。");
    }

    private static string? FindConfigDirectory(
        DirectoryInfo? startDirectory)
    {
        var directory =
            startDirectory;

        while (directory is not null)
        {
            var configPath =
                Path.Combine(
                    directory.FullName,
                    "config",
                    "config.yaml");

            if (File.Exists(configPath))
            {
                return directory.FullName;
            }

            directory =
                directory.Parent;
        }

        return null;
    }
}
