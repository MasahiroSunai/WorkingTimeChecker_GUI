using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Confluence;

public sealed class CSharpCopyConfluenceStep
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

        var dndevUrl = _configFileService.ReadScalar(configPath, "confluence", "dndev", "url");
        var dndevPageId = _configFileService.ReadScalar(configPath, "confluence", "dndev", "upload_page_id");
        var dndevCertificateSubjectName = _configFileService.ReadScalar(configPath, "confluence", "dndev", "certificate_subject_name");

        var geniieUrl = _configFileService.ReadScalar(configPath, "confluence", "geniie", "url");
        var geniiePageId = _configFileService.ReadScalar(configPath, "confluence", "geniie", "upload_page_id");

        var dryRun = bool.TryParse(_configFileService.ReadScalar(configPath, "system", "dry_run"), out var d) && d;

        var dndevUser = Environment.GetEnvironmentVariable("DNDEV_AWS_ID");
        var dndevPass = Environment.GetEnvironmentVariable("DNDEV_AWS_PASSWORD");
        var geniieUser = Environment.GetEnvironmentVariable("GENIIE_ID");
        var geniiePass = Environment.GetEnvironmentVariable("GENIIE_PASSWORD");

        if (string.IsNullOrWhiteSpace(dndevUser) || string.IsNullOrWhiteSpace(dndevPass) ||
            string.IsNullOrWhiteSpace(geniieUser) || string.IsNullOrWhiteSpace(geniiePass))
        {
            throw new InvalidOperationException("Confluenceの認証情報が環境変数に設定されていません。");
        }

        writeLog($">> コピー元(dndev) ページ {dndevPageId} の本文を取得します");
        using var srcClient = new ConfluenceApiClient(dndevUrl!, dndevUser, dndevPass, dndevCertificateSubjectName, writeLog);
        var (srcTitle, srcBody, _) = await srcClient.GetPageAsync(dndevPageId!, cancellationToken);

        writeLog($">> コピー先(geniie) ページ {geniiePageId} の現在の状態を確認します");
        using var dstClient = new ConfluenceApiClient(geniieUrl!, geniieUser, geniiePass, null, writeLog);
        var (_, dstBody, dstVersion) = await dstClient.GetPageAsync(geniiePageId!, cancellationToken);

        if (string.Equals(srcBody, dstBody, StringComparison.Ordinal))
        {
            writeLog("[OK] ページ内容は同一のため、コピーをスキップしました");
            return 0;
        }

        if (dryRun)
        {
            writeLog($"[INFO] Dry run モード: {dndevPageId} → {geniiePageId} のコピーをスキップしました");
            writeLog($"タイトル: {srcTitle}");
            return 0;
        }

        writeLog($">> コピー先(geniie) ページ {geniiePageId} を更新します");
        await dstClient.UpdatePageAsync(
            pageId: geniiePageId!,
            title: srcTitle,
            storageBody: srcBody,
            currentVersion: dstVersion,
            versionComment: $"Copied from dndev page {dndevPageId}",
            cancellationToken: cancellationToken);

        writeLog($"[OK] {dndevPageId} → {geniiePageId} コピー完了");
        return 0;
    }
}
