using WorkingTimeChecker.Core.Confluence;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Notifications;
using WorkingTimeChecker.Core.Salesforce;
using WorkingTimeChecker.Core.Workload;

namespace WorkingTimeChecker.Core.Execution;

/// <summary>
/// WorkingTimeCheckerの処理ステップ一覧と実行順序を管理します。
/// </summary>
public sealed class JobRunner
{
    /// <summary>
    /// CLIとGUIで使用するステップ名を、全処理時の実行順に保持します。
    /// </summary>
    /// <remarks>
    /// WorkingTimeCheckerがHTMLを生成した後にSendMailを実行し、
    /// dndev更新後にCopyConfluenceを実行します。
    /// </remarks>
    private static readonly IReadOnlyList<string> StepNames = [
        "ConfluenceDownload",
        "ExcelMacro",
        "WebAttendanceDownload",
        "WorkingTimeChecker",
        "SendMail",
        "CopyConfluence",
        "PostRocketChat"
    ];

    /// <summary>
    /// 指定した1ステップのみを実行します。
    /// </summary>
    /// <param name="stepName">実行するステップ名です。</param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <param name="validateOnly">
    /// 対応ステップで設定検証のみを行う場合はtrueです。
    /// </param>
    /// <returns>ステップの終了コードです。</returns>
    /// <exception cref="ArgumentException">
    /// stepNameが未対応のステップ名の場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// Windows以外でSendMailステップを実行した場合に発生します。
    /// </exception>
    public async Task<int> RunOnlyAsync(
        string stepName,
        Action<string> writeLog,
        CancellationToken cancellationToken = default,
        bool validateOnly = false)
    {
        return await RunStepByNameAsync(stepName, writeLog, cancellationToken, validateOnly);
    }

    /// <summary>
    /// 指定された開始ステップから終了ステップまでを定義順に実行します。
    /// </summary>
    /// <remarks>
    /// いずれかのステップが0以外を返した場合、後続ステップは実行しません。
    /// </remarks>
    /// <param name="fromStepName">
    /// 開始ステップ名です。nullまたは空の場合は先頭から実行します。
    /// </param>
    /// <param name="toStepName">
    /// 終了ステップ名です。nullまたは空の場合は最後まで実行します。
    /// </param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <returns>全ステップ成功時は0、それ以外は失敗した終了コードです。</returns>
    /// <exception cref="ArgumentException">
    /// 指定したステップが存在しない、または開始ステップが終了ステップより後の場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// 実行範囲にSendMailが含まれ、Windows以外で実行した場合に発生します。
    /// </exception>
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

    /// <summary>
    /// 実行可能なステップ名を実行順で取得します。
    /// </summary>
    /// <returns>実行順に並んだステップ名の読取り専用一覧です。</returns>
    public static IReadOnlyList<string> GetStepNames() => StepNames;

    /// <summary>
    /// 指定したステップ名の実行順番号を取得します。
    /// </summary>
    /// <param name="stepName">検索するステップ名です。</param>
    /// <returns>0始まりのステップ番号です。</returns>
    /// <exception cref="ArgumentException">
    /// 指定したステップが定義されていない場合に発生します。
    /// </exception>
    private static int FindStepIndex(string stepName)
    {
        for (var i = 0; i < StepNames.Count; i++)
        {
            if (StepNames[i].Equals(stepName, StringComparison.OrdinalIgnoreCase)) return i;
        }
        throw new ArgumentException($"存在しないステップです: {stepName}");
    }

    /// <summary>
    /// 指定されたステップに対応する処理クラスを生成して実行します。
    /// </summary>
    /// <param name="stepName">実行するステップ名です。</param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">処理のキャンセルトークンです。</param>
    /// <param name="validateOnly">
    /// 対応ステップで本処理を行わず、設定検証のみを行う場合はtrueです。
    /// </param>
    /// <returns>ステップの終了コードです。</returns>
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
            "sendmail" => await RunSendMailStepAsync(configPath, writeLog, cancellationToken),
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

    /// <summary>
    /// SendMailステップを実行します。
    /// </summary>
    /// <param name="configPath">実行時に使用するconfig.yamlのパスです。</param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <param name="cancellationToken">キャンセルトークンです。</param>
    /// <returns>正常終了時は0です。</returns>
    /// <exception cref="PlatformNotSupportedException">Windows以外のOSで実行された場合に発生します。</exception>
    private static async Task<int> RunSendMailStepAsync(string configPath, Action<string> writeLog, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("メール送信ステップはWindowsでのみ実行できます。");
        }

        return await new CSharpSendMailStep().RunAsync(configPath, writeLog, cancellationToken);
    }
}
