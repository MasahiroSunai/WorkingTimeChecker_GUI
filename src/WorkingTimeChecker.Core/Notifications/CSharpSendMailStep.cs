using System.Runtime.Versioning;
using WorkingTimeChecker.Core.Application;
using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Notifications;

[SupportedOSPlatform("windows")]
public sealed class CSharpSendMailStep
{
    private readonly ConfigFileService
        _configFileService =
            new();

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
