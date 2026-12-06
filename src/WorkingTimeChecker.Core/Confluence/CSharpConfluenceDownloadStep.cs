using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Confluence;

/// <summary>
/// dndevおよびgeniieの指定ページから工数表添付をダウンロードします。
/// </summary>
public sealed class CSharpConfluenceDownloadStep
{
    /// <summary>
    /// Confluence接続先、ページID、対象年月、保存先を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService _configFileService = new();

    /// <summary>
    /// Confluence添付取得ステップを実行します。
    /// </summary>
    /// <remarks>
    /// dndevを先に処理し、成功後にgeniieを処理します。
    /// 各サイトの通信は最大3回まで再試行します。
    /// </remarks>
    /// <param name="configPath">
    /// 実行時に使用するconfig.yamlのパスです。
    /// </param>
    /// <param name="writeLog">
    /// 処理状況を出力するログ処理です。
    /// </param>
    /// <param name="cancellationToken">
    /// 処理のキャンセルトークンです。
    /// </param>
    /// <returns>正常終了時は0です。</returns>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// writeLogがnullの場合に発生します。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// 必須設定または対象年月の形式が不正な場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    /// <exception cref="HttpRequestException">
    /// 外部サービスへのHTTP要求に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Confluenceの認証情報が不足している、または
    /// 再試行後も添付ファイルを取得できない場合に発生します。
    /// </exception>
    public async Task<int> RunAsync(
        string configPath,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(writeLog);
        cancellationToken.ThrowIfCancellationRequested();

        var downloadDir = ResolveDownloadDirectory(configPath);
        Directory.CreateDirectory(downloadDir);
        writeLog($"[OK] ダウンロード先フォルダー: {downloadDir}");

        // 1. dndev からのダウンロード
        await DownloadFromSiteAsync(
            siteName: "dndev",
            configPath: configPath,
            usernameEnv: "DNDEV_AWS_ID",
            passwordEnv: "DNDEV_AWS_PASSWORD",
            downloadDir: downloadDir,
            writeLog: writeLog,
            cancellationToken: cancellationToken);

        // 2. geniie からのダウンロード
        await DownloadFromSiteAsync(
            siteName: "geniie",
            configPath: configPath,
            usernameEnv: "GENIIE_ID",
            passwordEnv: "GENIIE_PASSWORD",
            downloadDir: downloadDir,
            writeLog: writeLog,
            cancellationToken: cancellationToken);

        writeLog("===== [OK] Confluence添付ファイルのダウンロード完了 =====");
        return 0;
    }

    private async Task DownloadFromSiteAsync(
        string siteName,
        string configPath,
        string usernameEnv,
        string passwordEnv,
        string downloadDir,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        var url = _configFileService.ReadScalar(configPath, "confluence", siteName, "url");
        var pageId = _configFileService.ReadScalar(configPath, "confluence", siteName, "download_page_id");
        var certificateSubjectName = _configFileService.ReadScalar(configPath, "confluence", siteName, "certificate_subject_name");

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(pageId))
        {
            throw new InvalidDataException($"config.yaml に confluence.{siteName} の url または download_page_id が設定されていません。");
        }

        var username = Environment.GetEnvironmentVariable(usernameEnv);
        var password = Environment.GetEnvironmentVariable(passwordEnv);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException($"環境変数 {usernameEnv} または {passwordEnv} が設定されていません。");
        }

        writeLog($">> Confluence({siteName}) ページ {pageId} の添付ファイル取得を開始します");

        const int maxRetries = 3;
        const int waitSeconds = 10;

        Exception? lastException = null;

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                using var client = new ConfluenceApiClient(url, username, password, certificateSubjectName, writeLog);
                await client.DownloadAttachmentsFromPageAsync(pageId, downloadDir, writeLog, cancellationToken);
                writeLog($"[OK] Confluence({siteName}) 添付ファイル取得完了");
                return;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = exception;
                if (attempt >= maxRetries)
                {
                    break;
                }

                writeLog(
                    $"[WARN] Confluence({siteName}) " +
                    $"ダウンロード失敗 " +
                    $"({attempt}/{maxRetries}): " +
                    BuildExceptionMessage(exception) +
                    $"。{waitSeconds}秒後に再試行します。");

                await Task.Delay(TimeSpan.FromSeconds(waitSeconds), cancellationToken);
            }
        }

        throw new InvalidOperationException(
            $"Confluence({siteName})の" +
            "添付ファイル取得に失敗しました: " +
            BuildExceptionMessage(
                lastException ??
                new InvalidOperationException(
                    "詳細不明")));
    }

    private string ResolveDownloadDirectory(string configPath)
    {
        var rawPath = _configFileService.ReadScalar(configPath, "paths", "workload_download_dir");
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            throw new InvalidDataException("config.yaml に paths.workload_download_dir が設定されていません。");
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

    private static string BuildExceptionMessage(Exception exception)
    {
        var messages = new List<string>();

        for (var current = exception;
             current is not null;
             current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message))
            {
                messages.Add(
                    current.GetType().Name +
                    ": " +
                    current.Message);
            }
        }

        return string.Join(
            " -> ",
            messages);
    }
}
