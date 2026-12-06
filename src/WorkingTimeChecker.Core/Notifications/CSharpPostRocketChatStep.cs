using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Security;

namespace WorkingTimeChecker.Core.Notifications;

/// <summary>
/// 工数表とWeb勤怠の相違確認完了をRocket.Chatへ通知します。
/// </summary>
/// <remarks>
/// Dry run時は送信せず、送信予定メッセージをログへ出力します。
/// </remarks>
public sealed class CSharpPostRocketChatStep
{
    /// <summary>
    /// Rocket.Chat、Confluence、対象年月の設定を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService _configFileService = new();

    /// <summary>
    /// Rocket.Chat通知ステップを実行します。
    /// </summary>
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
    /// Rocket.ChatのユーザーIDまたは認証トークンが
    /// 環境変数に設定されていない場合に発生します。
    /// </exception>
    public async Task<int> RunAsync(
        string configPath,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(writeLog);
        cancellationToken.ThrowIfCancellationRequested();

        var rcUrl = _configFileService.ReadScalar(configPath, "rocketchat", "url");
        var rcRoom = _configFileService.ReadScalar(configPath, "rocketchat", "room");
        var certificateSubjectName = _configFileService.ReadScalar(configPath, "confluence", "dndev", "certificate_subject_name");
        var dryRun = bool.TryParse(_configFileService.ReadScalar(configPath, "system", "dry_run"), out var d) && d;

        var userId = Environment.GetEnvironmentVariable("ROCKETCHAT_USER_ID");
        var token = Environment.GetEnvironmentVariable("ROCKETCHAT_TOKEN");

        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("ROCKETCHAT_USER_ID または ROCKETCHAT_TOKEN が環境変数に設定されていません。");
        }

        var message = BuildMessage(configPath);

        if (dryRun)
        {
            writeLog("[INFO] Dry run モードのため、Rocket.Chat 投稿をスキップしました。");
            writeLog("--- 投稿予定メッセージ ---");
            writeLog(message);
            return 0;
        }

        writeLog(">> Rocket.Chat へメッセージを送信します");
        await PostMessageAsync(rcUrl!, rcRoom!, userId, token, certificateSubjectName, message, cancellationToken);
        writeLog("[OK] Rocket.Chat への通知が完了しました");
        return 0;
    }

    private string BuildMessage(string configPath)
    {
        var dndevUrl = _configFileService.ReadScalar(configPath, "confluence", "dndev", "url");
        var dndevPageId = _configFileService.ReadScalar(configPath, "confluence", "dndev", "upload_page_id");
        var geniieUrl = _configFileService.ReadScalar(configPath, "confluence", "geniie", "url");
        var geniiePageId = _configFileService.ReadScalar(configPath, "confluence", "geniie", "upload_page_id");

        var targetMonthText = _configFileService.ReadScalar(configPath, "system", "target_month");
        var targetMonth = ResolveTargetMonth(targetMonthText);

        return $"@all\n{targetMonth:yyyy/MM} 工数表⇔Web勤怠相違チェック処理が完了しました。\n" +
               $"Confluenceの該当ページをご確認ください。\n\n" +
               $"dndevWikiURL: {dndevUrl}/pages/viewpage.action?pageId={dndevPageId}\n" +
               $"geniieWikiURL: {geniieUrl}/pages/viewpage.action?pageId={geniiePageId}";
    }

    /// <summary>
    /// Rocket.Chat REST APIのchat.postMessageへメッセージを送信します。
    /// </summary>
    /// <remarks>
    /// 設定されている場合は、Windows証明書ストアの
    /// クライアント証明書を送信時に使用します。
    /// </remarks>
    private static async Task PostMessageAsync(
        string serverUrl,
        string roomName,
        string userId,
        string token,
        string? certificateSubjectName,
        string message,
        CancellationToken cancellationToken)
    {
        using var handler = new HttpClientHandler();

        X509Certificate2? clientCertificate = null;
        if (!string.IsNullOrWhiteSpace(certificateSubjectName))
        {
            // Windows証明書ストア (CurrentUser\My) からサブジェクト名完全一致/部分一致で
            // 有効期限が最も新しい秘密鍵付き証明書を自動バインドします。
            clientCertificate = ClientCertificateLoader.LoadRequired(certificateSubjectName);

            handler.ClientCertificateOptions = ClientCertificateOption.Manual;
            handler.ClientCertificates.Add(clientCertificate);
        }

        try
        {
            using var client =
                new HttpClient(
                    handler);

            client.BaseAddress =
                new Uri(
                    serverUrl.TrimEnd('/') +
                    "/");

            client.DefaultRequestHeaders.Add(
                "X-User-Id",
                userId);

            client.DefaultRequestHeaders.Add(
                "X-Auth-Token",
                token);

            var payload =
                new
                {
                    channel =
                        roomName,

                    text =
                        message,
                };

            using var response =
                await client.PostAsJsonAsync(
                    "api/v1/chat.postMessage",
                    payload,
                    cancellationToken);

            var responseBody =
                await response.Content
                    .ReadAsStringAsync(
                        cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    "Rocket.Chatへの通知に失敗しました。" +
                    Environment.NewLine +
                    $"HTTP status: {(int)response.StatusCode} " +
                    response.StatusCode +
                    Environment.NewLine +
                    responseBody);
            }
        }
        finally
        {
            clientCertificate?.Dispose();
        }
    }

    private static DateTime ResolveTargetMonth(string? targetMonthText)
    {
        if (string.IsNullOrWhiteSpace(targetMonthText) || string.Equals(targetMonthText, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTime.Now;
            return new DateTime(now.Year, now.Month, 1);
        }
        var acceptedFormats = new[] { "yyyy-MM", "yyyy-M", "yyyy/MM", "yyyy/M" };

        if (DateTime.TryParseExact(targetMonthText, acceptedFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
        {
            return new DateTime(d.Year, d.Month, 1);
        }
        else
        {
            throw new InvalidDataException("system.target_monthの形式が不正です。");
        }
    }
}
