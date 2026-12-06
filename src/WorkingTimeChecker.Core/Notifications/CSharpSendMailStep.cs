using System.Runtime.Versioning;
using WorkingTimeChecker.Core.Application;
using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Notifications;

/// <summary>
/// WorkingTimeCheckerステップが保存した差異HTMLレポートを、
/// Microsoft Outlookを使用してメール送信します。
/// </summary>
/// <remarks>
/// Windowsと、COM自動化が利用可能なOutlookが必要です。
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class CSharpSendMailStep
{
    /// <summary>
    /// 対象年月とメール宛先を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService
        _configFileService =
            new();

    /// <summary>
    /// 対象年月の差異HTMLレポートを読み込み、設定された宛先へ送信します。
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
    /// 対象年月またはメール宛先の設定が不正な場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 対象年月の差異HTMLレポートが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Microsoft Outlookを起動または生成できない場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    public async Task<int> RunAsync(
        string configPath,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            configPath);

        ArgumentNullException.ThrowIfNull(
            writeLog);

        cancellationToken
            .ThrowIfCancellationRequested();

        var targetMonth =
            ResolveTargetMonth(
                _configFileService.ReadScalar(
                    configPath,
                    "system",
                    "target_month"));

        var toAddress =
            _configFileService.ReadScalar(
                configPath,
                "system",
                "toAddress");

        if (string.IsNullOrWhiteSpace(
                toAddress))
        {
            throw new InvalidDataException(
                "system.toAddressが設定されていません。");
        }

        var reportPath =
            ApplicationPaths.GetReportHtmlPath(
                targetMonth.Year,
                targetMonth.Month);

        if (!File.Exists(
                reportPath))
        {
            throw new FileNotFoundException(
                "送信用の差異HTMLレポートがありません。" +
                Environment.NewLine +
                "先にWorkingTimeCheckerを実行してください。",
                reportPath);
        }

        var htmlBody =
            await File.ReadAllTextAsync(
                reportPath,
                cancellationToken);

        var subject = "【自動送信】【PXT連絡】工数表⇔Web勤怠相違";

        writeLog(
            ">> メールを送信します: " +
            toAddress);

        SendOutlookMail(
            toAddress,
            subject,
            htmlBody);

        writeLog(
            "[OK] メール送信完了");

        return 0;
    }

    private static DateTime ResolveTargetMonth(
        string? value)
    {
        if (string.IsNullOrWhiteSpace(
                value) ||
            string.Equals(
                value,
                "auto",
                StringComparison.OrdinalIgnoreCase))
        {
            var now =
                DateTime.Now;

            return new DateTime(
                now.Year,
                now.Month,
                1);
        }

        var formats =
            new[]
            {
                "yyyy-MM",
                "yyyy-M",
                "yyyy/MM",
                "yyyy/M",
            };

        if (DateTime.TryParseExact(
                value,
                formats,
                System.Globalization
                    .CultureInfo
                    .InvariantCulture,
                System.Globalization
                    .DateTimeStyles
                    .None,
                out var targetMonth))
        {
            return new DateTime(
                targetMonth.Year,
                targetMonth.Month,
                1);
        }

        throw new InvalidDataException(
            "system.target_monthの形式が不正です。");
    }

    /// <summary>
    /// Outlook COMを使用してHTML形式のメールを即時送信します。
    /// </summary>
    /// <remarks>
    /// 下書き表示は行わず、MailItem.Sendを呼び出します。
    /// 使用したCOMオブジェクトは処理後に解放します。
    /// </remarks>
    private static void SendOutlookMail(
        string toAddress,
        string subject,
        string htmlBody)
    {
        var outlookType =
            Type.GetTypeFromProgID(
                "Outlook.Application")
            ?? throw new InvalidOperationException(
                "Microsoft Outlookを起動できません。");

        dynamic outlook =
            Activator.CreateInstance(
                outlookType)
            ?? throw new InvalidOperationException(
                "Microsoft Outlookを生成できません。");

        dynamic mail =
            outlook.CreateItem(0);

        try
        {
            mail.To =
                toAddress;

            mail.Subject =
                subject;

            mail.HTMLBody =
                htmlBody;

            mail.Send();
        }
        finally
        {
            if (mail is not null)
            {
                System.Runtime.InteropServices
                    .Marshal
                    .FinalReleaseComObject(
                        mail);
            }

            if (outlook is not null)
            {
                System.Runtime.InteropServices
                    .Marshal
                    .FinalReleaseComObject(
                        outlook);
            }
        }
    }
}
