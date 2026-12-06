using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WorkingTimeChecker.Core.Security;

namespace WorkingTimeChecker.Core.Confluence;

/// <summary>
/// Basic認証と必要に応じたクライアント証明書を使用して、
/// Confluence REST APIのページ・添付操作を行います。
/// </summary>
public sealed class ConfluenceApiClient : IDisposable
{
    /// <summary>
    /// Confluence REST APIへのHTTP要求に使用するクライアントです。
    /// </summary>
    private readonly HttpClient _httpClient;

    /// <summary>
    /// 相対APIパスと添付ダウンロードURLの解決に使用するベースURIです。
    /// </summary>
    private readonly Uri _baseUri;

    /// <summary>
    /// Windows証明書ストアから取得したクライアント証明書です。
    /// 証明書不要の場合はnullです。
    /// </summary>
    private readonly X509Certificate2? _certificate;

    /// <summary>
    /// Confluence Storage Formatをエスケープしすぎずに
    /// JSONへシリアライズするための設定です。
    /// </summary>
    private static readonly JsonSerializerOptions ConfluenceJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Confluence APIクライアントを初期化します。
    /// </summary>
    /// <remarks>
    /// certificateSubjectNameが指定された場合は、現在のユーザーの
    /// 個人証明書ストアから有効な秘密鍵付き証明書を取得します。
    /// </remarks>
    /// <param name="baseUrl">
    /// ConfluenceのベースURLです。
    /// </param>
    /// <param name="username">
    /// Basic認証に使用するユーザー名です。
    /// </param>
    /// <param name="password">
    /// Basic認証に使用するパスワードです。
    /// </param>
    /// <param name="certificateSubjectName">
    /// クライアント証明書のサブジェクト名です。
    /// 証明書を使用しない場合はnullです。
    /// </param>
    /// <param name="writeLog">
    /// 証明書の使用状態を出力するログ処理です。
    /// </param>
    /// <exception cref="ArgumentException">
    /// ConfluenceのベースURLが空の場合に発生します。
    /// </exception>
    /// <exception cref="UriFormatException">
    /// ベースURLが絶対URIとして解釈できない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// 指定されたクライアント証明書を取得できない場合に発生します。
    /// </exception>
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
            // Windows証明書ストア (CurrentUser\My) からサブジェクト名完全一致/部分一致で
            // 有効期限が最も新しい秘密鍵付き証明書を自動バインドします。
            _certificate = ClientCertificateLoader.LoadRequired(certificateSubjectName);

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
    /// 指定ページの添付ファイル一覧を取得し、指定フォルダーへ保存します。
    /// </summary>
    /// <remarks>
    /// 各ファイルは.download一時ファイルへ保存してから正式名へ置換します。
    /// 失敗時は一時ファイルを削除します。
    /// 最大1000件の添付を取得します。
    /// </remarks>
    /// <param name="pageId">添付ファイルを取得するページIDです。</param>
    /// <param name="destinationDirectory">添付ファイルの保存先です。</param>
    /// <param name="writeLog">進捗を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <exception cref="HttpRequestException">
    /// 添付一覧または添付ファイルの取得に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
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
    /// <param name="pageId">取得するページIDです。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <returns>
    /// ページタイトル、Storage Format本文、現在のバージョン番号です。
    /// </returns>
    /// <exception cref="HttpRequestException">
    /// Confluence APIへの要求に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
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
    /// 指定ページのStorage Format本文を新しいバージョンとして更新します。
    /// </summary>
    /// <remarks>
    /// 現在のバージョンに1を加え、minor editとして更新します。
    /// </remarks>
    /// <param name="pageId">更新するページIDです。</param>
    /// <param name="title">更新後のページタイトルです。</param>
    /// <param name="storageBody">更新後のStorage Format本文です。</param>
    /// <param name="currentVersion">更新前のページバージョンです。</param>
    /// <param name="versionComment">更新履歴へ記録するコメントです。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <exception cref="HttpRequestException">
    /// Confluence APIへの要求に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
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
    /// 指定ページへファイルを添付します。
    /// </summary>
    /// <param name="pageId">添付先のページIDです。</param>
    /// <param name="filePath">添付するファイルのパスです。</param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <remarks>
    /// 同名添付の有無をファイル名で検索し、
    /// 未登録なら新規添付、登録済みなら添付データ更新APIを使用します。
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// ページIDまたはファイルパスが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 添付するファイルが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="HttpRequestException">
    /// 添付検索またはアップロードに失敗した場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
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

    /// <summary>
    /// HTTPクライアントと、読み込んだクライアント証明書を破棄します。
    /// </summary>
    public void Dispose()
    {
        _httpClient.Dispose();
        _certificate?.Dispose();
    }
}
