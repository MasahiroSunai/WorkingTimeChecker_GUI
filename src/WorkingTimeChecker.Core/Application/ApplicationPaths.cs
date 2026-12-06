using System.Reflection;

namespace WorkingTimeChecker.Core.Application;

/// <summary>
/// WorkingTimeCheckerが使用するアプリケーションデータの
/// 保存先を一元管理します。
/// </summary>
/// <remarks>
/// 設定、ログ、Runtime、状態ファイル、差異HTMLレポートは、
/// LocalAppData内の製品フォルダー配下へ保存します。
/// </remarks>
public static class ApplicationPaths
{
    /// <summary>
    /// Company属性を取得できない場合に使用する会社名です。
    /// </summary>
    private const string DefaultCompanyName =
        "PERSOL_CROSS_TECHNOLOGY";

    /// <summary>
    /// GUI、CLI、Runnerで共通して使用するアプリ名です。
    /// </summary>
    private const string ApplicationDirectoryName =
        "WorkingTimeChecker";

    /// <summary>
    /// アプリケーションデータの保存先に使用する会社名を取得します。
    /// </summary>
    public static string CompanyName =>
        GetCompanyName();

    /// <summary>
    /// WorkingTimeCheckerの設定、ログ、Runtime、状態データを保存する
    /// LocalAppData配下のルートフォルダーを取得します。
    /// </summary>
    public static string ApplicationDataDirectory =>
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            CompanyName,
            ApplicationDirectoryName);

    /// <summary>
    /// 設定ファイルを保存するフォルダーです。
    /// </summary>
    public static string ConfigDirectory =>
        Path.Combine(
            ApplicationDataDirectory,
            "Config");

    /// <summary>
    /// アプリケーション設定ファイルです。
    /// </summary>
    public static string ConfigFilePath =>
        Path.Combine(
            ConfigDirectory,
            "config.yaml");

    /// <summary>
    /// 設定ファイルのバックアップ先です。
    /// </summary>
    public static string ConfigBackupDirectory =>
        Path.Combine(
            ConfigDirectory,
            "Backup");

    /// <summary>
    /// ログファイルを保存するフォルダーです。
    /// </summary>
    public static string LogDirectory =>
        Path.Combine(
            ApplicationDataDirectory,
            "Logs");

    /// <summary>
    /// バージョン別CLI Runtimeを保存するルートフォルダーを取得します。
    /// </summary>
    public static string RuntimeDirectory =>
        Path.Combine(
            ApplicationDataDirectory,
            "Runtime");

    /// <summary>
    /// 有効なRuntime情報、実行状態、差異HTMLレポートなど、
    /// アプリケーション内部の状態データを保存するフォルダーを取得します。
    /// </summary>
    public static string StateDirectory =>
        Path.Combine(
            ApplicationDataDirectory,
            "State");

    /// <summary>
    /// Runtimeの展開など、一時的な処理ファイルを保存するフォルダーを取得します。
    /// </summary>
    public static string TemporaryDirectory =>
        Path.Combine(
            ApplicationDataDirectory,
            "Temp");

    /// <summary>
    /// 現在使用するRuntimeの情報ファイルです。
    /// </summary>
    public static string ActiveRuntimeFilePath =>
        Path.Combine(
            StateDirectory,
            "active-runtime.json");

    /// <summary>
    /// 最後の実行結果を保存するファイルです。
    /// </summary>
    public static string LastExecutionFilePath =>
        Path.Combine(
            StateDirectory,
            "last-execution.json");

    /// <summary>
    /// タスクスケジューラなどから起動する固定パスのRunner実行ファイルを取得します。
    /// </summary>
    public static string RunnerExecutablePath =>
        Path.Combine(
            ApplicationDataDirectory,
            "WorkingTimeChecker.Runner.exe");

    /// <summary>
    /// 工数表とWeb勤怠の差異HTMLレポートを保存するフォルダーを取得します。
    /// </summary>
    public static string ReportDirectory =>
        Path.Combine(
            StateDirectory,
            "Reports");

    /// <summary>
    /// 実行中のアプリケーションに登録されたCompany属性を取得します。
    /// </summary>
    /// <returns>
    /// Windowsのフォルダー名として使用できる会社名です。
    /// </returns>
    private static string GetCompanyName()
    {
        var entryAssembly =
            Assembly.GetEntryAssembly();

        var companyName =
            entryAssembly?
                .GetCustomAttribute<AssemblyCompanyAttribute>()?
                .Company;

        if (string.IsNullOrWhiteSpace(companyName))
        {
            var executingAssembly =
                Assembly.GetExecutingAssembly();

            companyName =
                executingAssembly
                    .GetCustomAttribute<AssemblyCompanyAttribute>()?
                    .Company;
        }

        return GetSafeDirectoryName(
            companyName,
            DefaultCompanyName);
    }

    /// <summary>
    /// Windowsのフォルダー名として使用できる文字列へ変換します。
    /// </summary>
    /// <param name="value">
    /// フォルダー名として使用する文字列です。
    /// </param>
    /// <param name="fallbackValue">
    /// 元の文字列が空の場合に使用する代替名です。
    /// </param>
    /// <returns>
    /// 使用できない文字をアンダースコアへ置き換えた文字列です。
    /// </returns>
    private static string GetSafeDirectoryName(
        string? value,
        string fallbackValue)
    {
        var directoryName =
            string.IsNullOrWhiteSpace(value)
                ? fallbackValue
                : value.Trim();

        foreach (var invalidCharacter in
                 Path.GetInvalidFileNameChars())
        {
            directoryName =
                directoryName.Replace(
                    invalidCharacter,
                    '_');
        }

        return directoryName;
    }

    /// <summary>
    /// 指定年月の差異HTMLレポートの保存先を取得します。
    /// </summary>
    /// <param name="year">対象年です。</param>
    /// <param name="month">対象月です。</param>
    /// <returns>差異HTMLレポートの絶対パスです。</returns>
    /// <remarks>
    /// ファイル名はWorkingTimeChecker_yyyyMM.htmlです。
    /// 同じ年月のレポートは上書きされます。
    /// </remarks>
    public static string GetReportHtmlPath(
        int year,
        int month)
    {
        return Path.Combine(
            ReportDirectory,
            $"WorkingTimeChecker_{year}{month:00}.html");
    }
}
