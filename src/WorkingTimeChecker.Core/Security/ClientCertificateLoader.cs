using System.Security.Cryptography.X509Certificates;

namespace WorkingTimeChecker.Core.Security;

/// <summary>
/// 現在のWindowsユーザーの個人証明書ストアから、
/// 有効な秘密鍵付きクライアント証明書を取得します。
/// </summary>
public static class ClientCertificateLoader
{
    /// <summary>
    /// 現在のユーザーの個人証明書ストア (CurrentUser\My) から、有効期限内で秘密鍵を保持するクライアント証明書を取得します。
    /// 同名証明書が複数存在する場合は、有効期限終了日 (NotAfter) が最も新しいものを優先します。
    /// </summary>
    /// <param name="subjectName">検索対象のサブジェクト名（CN等に含まれる文字列）。</param>
    /// <returns>有効な秘密鍵付きクライアント証明書。</returns>
    /// <exception cref="InvalidOperationException">条件を満たす証明書が存在しない場合に発生します。</exception>
    /// <exception cref="ArgumentException">subjectNameが空の場合に発生します。</exception>
    public static X509Certificate2 LoadRequired(string subjectName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            subjectName);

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

        if (certificate is null)
        {
            throw new InvalidOperationException(
                "Windows証明書ストアに、有効な秘密鍵付き" +
                "クライアント証明書が見つかりません。" +
                Environment.NewLine +
                $"証明書名: {subjectName}" +
                Environment.NewLine +
                "保存先: 現在のユーザー / 個人");
        }

        return certificate;
    }
}
