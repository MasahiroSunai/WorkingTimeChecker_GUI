using System.Security.Cryptography.X509Certificates;

namespace WorkingTimeChecker.Core.Security;

/// <summary>
/// 現在のWindowsユーザーの個人証明書ストアから、
/// 有効な秘密鍵付きクライアント証明書を取得します。
/// </summary>
public static class ClientCertificateLoader
{
    /// <summary>
    /// 指定されたサブジェクト名に一致するクライアント証明書を取得します。
    /// 複数存在する場合は、有効期限が最も新しい証明書を使用します。
    /// </summary>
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
