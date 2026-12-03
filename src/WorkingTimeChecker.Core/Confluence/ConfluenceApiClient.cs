using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WorkingTimeChecker.Core.Confluence;

public sealed class ConfluenceApiClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;
    private readonly X509Certificate2? _certificate;

    private static readonly JsonSerializerOptions ConfluenceJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public ConfluenceApiClient(
        string baseUrl,
        string username,
        string password,
        string? certificateSubjectName = null,
        Action<string>? writeLog = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("ConfluenceのURLが設定されていません。", nameof(baseUrl));
        }

        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        var handler = new HttpClientHandler();

        if (!string.IsNullOrWhiteSpace(certificateSubjectName))
        {
            _certificate =
                LoadCertificateFromStore(
                    certificateSubjectName);

            if (_certificate is null)
            {
                throw new InvalidOperationException(
                    "Windows証明書ストアに" +
                    "クライアント証明書が見つかりません。" +
                    Environment.NewLine +
                    "証明書名: " +
                    certificateSubjectName +
                    Environment.NewLine +
                    "保存先: 現在のユーザー / 個人");
            }

            if (!_certificate.HasPrivateKey)
            {
                throw new InvalidOperationException(
                    "クライアント証明書に秘密鍵がありません。" +
                    Environment.NewLine +
                    "証明書名: " +
                    certificateSubjectName);
            }

            var now =
                DateTime.Now;

            if (now < _certificate.NotBefore ||
                now > _certificate.NotAfter)
            {
                throw new InvalidOperationException(
                    "クライアント証明書の有効期間外です。" +
                    Environment.NewLine +
                    $"有効開始: {_certificate.NotBefore:yyyy-MM-dd HH:mm:ss}" +
                    Environment.NewLine +
                    $"有効終了: {_certificate.NotAfter:yyyy-MM-dd HH:mm:ss}");
            }

            handler.ClientCertificateOptions =
                ClientCertificateOption.Manual;

            handler.ClientCertificates.Add(
                _certificate);

            writeLog?.Invoke(
                "[OK] 証明書ストアの" +
                "クライアント証明書を使用します: " +
                _certificate.Subject);
        }
        else
        {
            writeLog?.Invoke(
                "[INFO] クライアント証明書なしで接続します");
        }

        _httpClient = new HttpClient(handler)
        {
            BaseAddress = _baseUri,
            Timeout = TimeSpan.FromMinutes(5)
        };

        var authBytes = Encoding.UTF8.GetBytes($"{username}:{password}");
        _httpClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(authBytes));
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>
    /// 指定ページの添付ファイル一覧を取得し、安全にダウンロードします。
    /// </summary>
    public async Task DownloadAttachmentsFromPageAsync(
        string pageId,
        string destinationDirectory,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationDirectory);
        var endpoint = $"rest/api/content/{pageId}/child/attachment?start=0&limit=1000";
        using var response = await _httpClient.GetAsync(endpoint, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"添付ファイル一覧の取得に失敗しました (Status: {(int)response.StatusCode}): {responseBody}");
        }

        using var doc = JsonDocument.Parse(responseBody);
        var results = doc.RootElement.GetProperty("results");

        foreach (var item in results.EnumerateArray())
        {
            var title = item.GetProperty("title").GetString()!;
            var downloadRelativeUrl = item.GetProperty("_links").GetProperty("download").GetString()!;
            var downloadUri = BuildAttachmentDownloadUri(downloadRelativeUrl);

            var safeFileName = Path.GetFileName(title);
            var destinationPath = Path.Combine(destinationDirectory, safeFileName);
            var temporaryPath = destinationPath + ".download";

            writeLog($"  - 添付ダウンロード: {safeFileName}");

            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);

            try
            {
                using var fileResponse = await _httpClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                fileResponse.EnsureSuccessStatusCode();

                {
                    await using var sourceStream = await fileResponse.Content.ReadAsStreamAsync(cancellationToken);
                    await using var destStream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    await sourceStream.CopyToAsync(destStream, cancellationToken);
                    await destStream.FlushAsync(cancellationToken);
                }

                File.Move(temporaryPath, destinationPath, overwrite: true);
            }
            catch
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                throw;
            }
        }
    }

    /// <summary>
    /// ページのタイトルと本文を取得します。
    /// </summary>
    public async Task<(string Title, string StorageBody, int Version)> GetPageAsync(
        string pageId,
        CancellationToken cancellationToken)
    {
        var endpoint = $"rest/api/content/{pageId}?expand=body.storage,version";
        using var response = await _httpClient.GetAsync(endpoint, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"ページ情報の取得に失敗しました: {responseBody}");
        }

        using var doc = JsonDocument.Parse(responseBody);
        var root = doc.RootElement;
        var title = root.GetProperty("title").GetString()!;
        var version = root.GetProperty("version").GetProperty("number").GetInt32();
        var storageBody = root.GetProperty("body").GetProperty("storage").GetProperty("value").GetString()!;

        return (title, storageBody, version);
    }

    /// <summary>
    /// ページ本文を更新します。
    /// </summary>
    public async Task UpdatePageAsync(
        string pageId,
        string title,
        string storageBody,
        int currentVersion,
        string versionComment,
        CancellationToken cancellationToken)
    {
        var endpoint = $"rest/api/content/{pageId}";
        var request = new
        {
            id = pageId,
            type = "page",
            title = title,
            version = new
            {
                number = currentVersion + 1,
                minorEdit = true,
                message = versionComment
            },
            body = new
            {
                storage = new
                {
                    value = storageBody,
                    representation = "storage"
                }
            }
        };

        var requestJson = JsonSerializer.Serialize(request, ConfluenceJsonOptions);
        using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PutAsync(endpoint, content, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"ページの更新に失敗しました: {responseBody}");
        }
    }

    /// <summary>
    /// ページへファイルを添付します。
    /// 同名添付が存在する場合は新しいバージョンとして更新します。
    /// </summary>
    public async Task AttachFileAsync(
        string pageId,
        string filePath,
        Action<string>? writeLog,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            pageId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            filePath);

        if (!File.Exists(
                filePath))
        {
            throw new FileNotFoundException(
                "添付対象ファイルが見つかりません。",
                filePath);
        }

        var fileName =
            Path.GetFileName(
                filePath);

        var attachmentId =
            await FindAttachmentIdAsync(
                pageId,
                fileName,
                cancellationToken);

        var endpoint =
            string.IsNullOrWhiteSpace(
                attachmentId)
                ? $"rest/api/content/{pageId}/child/attachment"
                : $"rest/api/content/{pageId}/child/attachment/" +
                  $"{attachmentId}/data";

        writeLog?.Invoke(
            attachmentId is null
                ? $"[INFO] 新規添付として登録します: {fileName}"
                : $"[INFO] 既存添付の新バージョンとして更新します: {fileName}");

        await UploadAttachmentAsync(
            endpoint,
            filePath,
            fileName,
            attachmentId is not null,
            cancellationToken);
    }

    private async Task<string?> FindAttachmentIdAsync(
        string pageId,
        string fileName,
        CancellationToken cancellationToken)
    {
        var encodedFileName =
            Uri.EscapeDataString(
                fileName);

        var endpoint =
            $"rest/api/content/{pageId}/child/attachment" +
            $"?filename={encodedFileName}" +
            "&limit=1";

        using var response =
            await _httpClient.GetAsync(
                endpoint,
                cancellationToken);

        var responseBody =
            await response.Content
                .ReadAsStringAsync(
                    cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "Confluence添付ファイル検索に失敗しました。" +
                Environment.NewLine +
                $"HTTP status: {(int)response.StatusCode} " +
                response.StatusCode +
                Environment.NewLine +
                responseBody);
        }

        using var document =
            JsonDocument.Parse(
                responseBody);

        if (!document.RootElement.TryGetProperty(
                "results",
                out var results) ||
            results.ValueKind !=
                JsonValueKind.Array)
        {
            return null;
        }

        foreach (var result in
                 results.EnumerateArray())
        {
            if (!result.TryGetProperty(
                    "id",
                    out var idElement))
            {
                continue;
            }

            var id =
                idElement.GetString();

            if (!string.IsNullOrWhiteSpace(
                    id))
            {
                return id;
            }
        }

        return null;
    }

    private async Task UploadAttachmentAsync(
        string endpoint,
        string filePath,
        string fileName,
        bool isUpdate,
        CancellationToken cancellationToken)
    {
        using var form =
            new MultipartFormDataContent();

        await using var fileStream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite |
                FileShare.Delete);

        using var fileContent =
            new StreamContent(
                fileStream);

        fileContent.Headers.ContentType =
            new MediaTypeHeaderValue(
                "application/octet-stream");

        form.Add(
            fileContent,
            "file",
            fileName);

        using var request =
            new HttpRequestMessage(
                HttpMethod.Post,
                endpoint);

        request.Headers.TryAddWithoutValidation(
            "X-Atlassian-Token",
            "nocheck");

        request.Content =
            form;

        using var response =
            await _httpClient.SendAsync(
                request,
                HttpCompletionOption
                    .ResponseHeadersRead,
                cancellationToken);

        var responseBody =
            await response.Content
                .ReadAsStringAsync(
                    cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var operation =
                isUpdate
                    ? "既存添付ファイルの更新"
                    : "新規添付ファイルの登録";

            throw new HttpRequestException(
                $"Confluenceの{operation}に失敗しました。" +
                Environment.NewLine +
                $"ファイル: {fileName}" +
                Environment.NewLine +
                $"HTTP status: {(int)response.StatusCode} " +
                response.StatusCode +
                Environment.NewLine +
                $"Response: {responseBody}");
        }
    }

    private Uri BuildAttachmentDownloadUri(string downloadRelativeUrl)
    {
        if (Uri.TryCreate(downloadRelativeUrl, UriKind.Absolute, out var absoluteUri))
        {
            return absoluteUri;
        }
        var normalized = downloadRelativeUrl.TrimStart('/');
        return new Uri(_baseUri, normalized);
    }

    private static X509Certificate2? LoadCertificateFromStore(string subjectName)
    {
        using var store =
            new X509Store(
                StoreName.My,
                StoreLocation.CurrentUser);

        store.Open(
            OpenFlags.ReadOnly);

        var now =
            DateTime.Now;

        var certificate =
            store.Certificates
                .Find(
                    X509FindType.FindBySubjectName,
                    subjectName,
                    validOnly: false)
                .OfType<X509Certificate2>()
                .Where(
                    item =>
                        item.HasPrivateKey &&
                        item.NotBefore <= now &&
                        item.NotAfter >= now)
                .OrderByDescending(
                    item =>
                        item.NotAfter)
                .FirstOrDefault();

        return certificate is null
            ? null
            : new X509Certificate2(
                certificate);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _certificate?.Dispose();
    }
}
