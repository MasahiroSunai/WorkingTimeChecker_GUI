using WorkingTimeChecker.Core.Confluence;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Notifications;
using WorkingTimeChecker.Core.Salesforce;
using WorkingTimeChecker.Core.Workload;

namespace WorkingTimeChecker.Core.Execution;

public sealed class JobRunner
{
    private static readonly IReadOnlyList<string> StepNames = [
        "ConfluenceDownload",
        "ExcelMacro",
        "WebAttendanceDownload",
        "WorkingTimeChecker",
        "SendMail",
        "CopyConfluence",
        "PostRocketChat"
    ];

    public async Task<int> RunOnlyAsync(
        string stepName,
        Action<string> writeLog,
        CancellationToken cancellationToken = default,
        bool validateOnly = false)
    {
        return await RunStepByNameAsync(stepName, writeLog, cancellationToken, validateOnly);
    }

    public async Task<int> RunRangeAsync(
        string? fromStepName,
        string? toStepName,
        Action<string> writeLog,
        CancellationToken cancellationToken = default)
    {
        var startIndex = 0;
        var endIndex = StepNames.Count - 1;

        if (!string.IsNullOrWhiteSpace(fromStepName)) startIndex = FindStepIndex(fromStepName);
        if (!string.IsNullOrWhiteSpace(toStepName)) endIndex = FindStepIndex(toStepName);

        if (startIndex > endIndex)
        {
            throw new ArgumentException($"開始ステップが終了ステップより後です: {fromStepName} → {toStepName}");
        }

        for (var i = startIndex; i <= endIndex; i++)
        {
            var exitCode = await RunStepByNameAsync(StepNames[i], writeLog, cancellationToken);
            if (exitCode != 0)
            {
                writeLog("後続ステップは実行しません。");
                return exitCode;
            }
        }
        return 0;
    }

    public static IReadOnlyList<string> GetStepNames() => StepNames;

    private static int FindStepIndex(string stepName)
    {
        for (var i = 0; i < StepNames.Count; i++)
        {
            if (StepNames[i].Equals(stepName, StringComparison.OrdinalIgnoreCase)) return i;
        }
        throw new ArgumentException($"存在しないステップです: {stepName}");
    }

    private static async Task<int> RunStepByNameAsync(
        string stepName,
        Action<string> writeLog,
        CancellationToken cancellationToken,
        bool validateOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        writeLog($"===== ステップ開始: {stepName} =====");

        var configPath = RuntimePathOptions.ConfigPath;
        int exitCode = stepName.ToLowerInvariant() switch
        {
            "confluencedownload" => await new CSharpConfluenceDownloadStep().RunAsync(configPath, writeLog, cancellationToken),
            "excelmacro" => await new CSharpExcelAggregationStep().RunAsync(configPath, writeLog, cancellationToken, validateOnly),
            "webattendancedownload" => await new CSharpWebAttendanceDownloadStep().RunAsync(configPath, writeLog, cancellationToken, validateOnly),
            "workingtimechecker" => await new CSharpWorkingTimeCheckerStep().RunAsync(configPath, writeLog, cancellationToken),
            "sendmail" => await new CSharpSendMailStep().RunAsync(configPath, writeLog, cancellationToken),
            "copyconfluence" => await new CSharpCopyConfluenceStep().RunAsync(configPath, writeLog, cancellationToken),
            "postrocketchat" => await new CSharpPostRocketChatStep().RunAsync(configPath, writeLog, cancellationToken),
            _ => throw new ArgumentException($"未対応のステップです: {stepName}")
        };

        if (exitCode != 0)
        {
            writeLog($"[NG] ステップ失敗: {stepName} 終了コード={exitCode}");
            return exitCode;
        }

        writeLog($"[OK] ステップ完了: {stepName}");
        return 0;
    }
}
