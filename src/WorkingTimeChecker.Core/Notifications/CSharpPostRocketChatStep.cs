using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Notifications;

public sealed class CSharpPostRocketChatStep
{
    private readonly ConfigFileService _configFileService = new();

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
        var certDir = _configFileService.ReadScalar(configPath, "confluence", "dndev", "cert_dir");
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
        await PostMessageAsync(rcUrl!, rcRoom!, userId, token, certDir, message, cancellationToken);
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

    private static async Task PostMessageAsync(
        string serverUrl,
        string roomName,
        string userId,
        string token,
        string? certDir,
        string message,
        CancellationToken cancellationToken)
    {
        using var handler = new HttpClientHandler();
        handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;

        if (!string.IsNullOrWhiteSpace(certDir))
        {
            var certPath = Path.Combine(certDir, "client.cert");
            var keyPath = Path.Combine(certDir, "client.key");
            if (File.Exists(certPath) && File.Exists(keyPath))
            {
                var clientCert = X509Certificate2.CreateFromPemFile(certPath, keyPath);
                handler.ClientCertificates.Add(clientCert);
            }
        }

        using var client = new HttpClient(handler);
        client.BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/");
        client.DefaultRequestHeaders.Add("X-User-Id", userId);
        client.DefaultRequestHeaders.Add("X-Auth-Token", token);

        var payload = new { channel = roomName, text = message };
        var response = await client.PostAsJsonAsync("api/v1/chat.postMessage", payload, cancellationToken);
        response.EnsureSuccessStatusCode();

        var resultJson = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        if (resultJson.TryGetProperty("success", out var success) && !success.GetBoolean())
        {
            throw new InvalidOperationException($"Rocket.Chat 送信エラー: {resultJson}");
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
        return DateTime.TryParseExact(targetMonthText, acceptedFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? new DateTime(d.Year, d.Month, 1)
            : DateTime.Now;
    }
}
