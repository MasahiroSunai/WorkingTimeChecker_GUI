namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 個人工数表を読み取り、集計ブックへ出力する
/// 一連の処理を管理します。
/// </summary>
public sealed class WorkloadAggregationRunner
{
    /// <summary>集計ブックの設定を読み取るリーダーです。</summary>
    private readonly AggregationSettingsReader _settingsReader;

    /// <summary>各メンバーの個人工数表を読み取るリーダーです。</summary>
    private readonly MemberWorkbookReader _memberReader;

    /// <summary>集計結果を出力ブックへ書き込むライターです。</summary>
    private readonly AggregationWorkbookWriter _workbookWriter;

    /// <summary>
    /// 既定の設定リーダー、個人工数表リーダー、
    /// 集計ブックライターを使用して初期化します。
    /// </summary>
    public WorkloadAggregationRunner()
        : this(
            new AggregationSettingsReader(),
            new MemberWorkbookReader(),
            new AggregationWorkbookWriter()
        )
    {
    }

    /// <summary>
    /// 指定された依存オブジェクトを使用して初期化します。
    /// </summary>
    /// <param name="settingsReader">集計設定のリーダーです。</param>
    /// <param name="memberReader">個人工数表のリーダーです。</param>
    /// <param name="workbookWriter">集計ブックのライターです。</param>
    internal WorkloadAggregationRunner(
        AggregationSettingsReader settingsReader,
        MemberWorkbookReader memberReader,
        AggregationWorkbookWriter workbookWriter)
    {
        _settingsReader =
            settingsReader;

        _memberReader =
            memberReader;

        _workbookWriter =
            workbookWriter;
    }

    /// <summary>
    /// 設定されたメンバーの個人工数表を読み込み、
    /// 集計結果を指定した出力ブックへ書き込みます。
    /// </summary>
    /// <remarks>
    /// 個人工数表が存在しないメンバーはスキップします。
    /// 読込みエラーが1件以上ある場合は、ブックを書き込まず
    /// <see cref="WorkloadAggregationException"/>を送出します。
    /// </remarks>
    /// <param name="sourceWorkbookPath">設定を読み取る元の集計ブックです。</param>
    /// <param name="destinationWorkbookPath">集計結果の出力先です。</param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <returns>処理人数と出力行数を含む集計結果です。</returns>
    /// <exception cref="WorkloadAggregationException">
    /// 1件以上の個人工数表の読込みに失敗した場合に発生します。
    /// </exception>
    public WorkloadAggregationResult Run(
        string sourceWorkbookPath,
        string destinationWorkbookPath,
        Action<string>? writeLog = null)
    {
        writeLog ??=
            _ => { };

        writeLog(
            "C#工数集計処理を開始します。"
        );

        var settings =
            _settingsReader.Read(
                sourceWorkbookPath
            );

        writeLog(
            $"対象年月: " +
            $"{settings.Year}/" +
            $"{settings.Month:00}"
        );

        writeLog(
            $"設定メンバー数: " +
            $"{settings.Members.Count}"
        );

        var workRows =
            new List<AggregatedWorkRow>();

        var overtimeRows =
            new List<AggregatedOvertimeRow>();

        var errors =
            new List<WorkloadAggregationError>();

        var missingFileCount = 0;
        var successMemberCount = 0;

        foreach (var member in settings.Members)
        {
            if (!File.Exists(member.WorkbookPath))
            {
                missingFileCount++;

                // MissingFile はスキップ扱いとし、致命的 errors には追加しない
                writeLog(
                    $"[SKIP] " +
                    $"{member.EmployeeNumber} " +
                    $"{member.FullName}: " +
                    "ファイルなし (スキップ)"
                );
                continue;
            }

            try
            {
                var memberData =
                    ReadMemberWithRetry(
                        member,
                        settings.MonthlySheetName,
                        writeLog
                    );

                foreach (var sourceRow
                         in memberData.WorkRows)
                {
                    workRows.Add(
                        new AggregatedWorkRow(
                            MemberConfigRow:
                                member.RowNumber,
                            EmployeeNumber:
                                member.EmployeeNumber,
                            FullName:
                                member.FullName,
                            SourceWorkbookPath:
                                member.WorkbookPath,
                            SourceRowNumber:
                                sourceRow
                                    .SourceRowNumber,
                            SourceValues:
                                sourceRow.SourceValues,
                            TypedSourceValues:
                                sourceRow
                                    .TypedSourceValues,
                            ProjectName:
                                sourceRow.ProjectName,
                            TaskName:
                                sourceRow.TaskName,
                            Note:
                                sourceRow.Note,
                            TotalHours:
                                sourceRow.TotalHours
                        )
                    );
                }

                overtimeRows.Add(
                    new AggregatedOvertimeRow(
                        MemberConfigRow:
                            member.RowNumber,
                        EmployeeNumber:
                            member.EmployeeNumber,
                        FullName:
                            member.FullName,
                        OvertimeHours:
                            memberData.OvertimeHours,
                        InternalWorkHours:
                            memberData.InternalWorkHours,
                        TravelCost:
                            memberData.TravelCost,
                        PrimaryExternalWork:
                            memberData.PrimaryExternalWork
                    )
                );

                successMemberCount++;

                writeLog(
                    $"[OK] " +
                    $"{member.EmployeeNumber} " +
                    $"{member.FullName}: " +
                    $"工数行={memberData.WorkRows.Count}"
                );
            }
            catch (Exception exception)
            {
                errors.Add(
                    new WorkloadAggregationError(
                        MemberConfigRow:
                            member.RowNumber,
                        EmployeeNumber:
                            member.EmployeeNumber,
                        FullName:
                            member.FullName,
                        WorkbookPath:
                            member.WorkbookPath,
                        ErrorType:
                            exception.GetType().Name,
                        Message:
                            exception.ToString()
                    )
                );

                writeLog(
                    $"[NG] " +
                    $"{member.EmployeeNumber} " +
                    $"{member.FullName}: " +
                    exception.Message
                );
            }
        }

        var data =
            new WorkloadAggregationData(
                Year:
                    settings.Year,
                Month:
                    settings.Month,
                MonthlySheetName:
                    settings.MonthlySheetName,
                WorkRows:
                    workRows,
                OvertimeRows:
                    overtimeRows
            );

        if (errors.Count > 0)
        {
            throw new WorkloadAggregationException(
                message:
                    "個人工数表の読み取りでエラーが発生しました。",
                errors:
                    errors
            );
        }

        writeLog(
            $"工数一覧出力行数: " +
            $"{workRows.Count}"
        );

        writeLog(
            $"残業集計出力行数: " +
            $"{overtimeRows.Count}"
        );

        _workbookWriter.Write(
            sourceWorkbookPath,
            destinationWorkbookPath,
            data
        );

        writeLog(
            "[OK] C#工数集計ブックを作成しました: " +
            destinationWorkbookPath
        );

        return new WorkloadAggregationResult(
            SourceWorkbookPath:
                sourceWorkbookPath,
            DestinationWorkbookPath:
                destinationWorkbookPath,
            Year:
                settings.Year,
            Month:
                settings.Month,
            ConfiguredMemberCount:
                settings.Members.Count,
            SuccessMemberCount:
                successMemberCount,
            MissingFileCount:
                missingFileCount,
            ErrorCount:
                errors.Count,
            WorkRowCount:
                workRows.Count,
            OvertimeRowCount:
                overtimeRows.Count
        );
    }

    private MemberWorkbookData ReadMemberWithRetry(
        AggregationMember member,
        string monthlySheetName,
        Action<string> writeLog)
    {
        const int maximumAttempts = 3;
        const int retryDelayMilliseconds = 2000;

        Exception? lastException =
            null;

        for (var attempt = 1;
             attempt <= maximumAttempts;
             attempt++)
        {
            try
            {
                return _memberReader.Read(
                    member.WorkbookPath,
                    monthlySheetName
                );
            }
            catch (IOException exception)
            {
                lastException =
                    exception;
            }
            catch (InvalidDataException exception)
            {
                lastException =
                    exception;
            }

            if (attempt >= maximumAttempts)
            {
                break;
            }

            writeLog(
                $"[WARN] 再試行します: " +
                $"{member.FullName}, " +
                $"{attempt}/{maximumAttempts}"
            );

            Thread.Sleep(
                retryDelayMilliseconds
            );
        }

        throw new IOException(
            "個人工数表を3回試行しても" +
            "読み取れませんでした: " +
            member.WorkbookPath,
            lastException
        );
    }
}

/// <summary>
/// 工数集計ブックへ書き込む工数明細と残業集計データを表します。
/// </summary>
/// <param name="Year">集計対象年です。</param>
/// <param name="Month">集計対象月です。</param>
/// <param name="MonthlySheetName">読込み対象の月度シート名です。</param>
/// <param name="WorkRows">工数一覧表へ書き込む明細です。</param>
/// <param name="OvertimeRows">
/// 残業・社内工数時間シートへ書き込む明細です。
/// </param>
public sealed record WorkloadAggregationData(
    int Year,
    int Month,
    string MonthlySheetName,
    IReadOnlyList<AggregatedWorkRow> WorkRows,
    IReadOnlyList<AggregatedOvertimeRow> OvertimeRows
);

/// <summary>
/// 工数一覧表へ出力する1件の集計済み工数明細を表します。
/// </summary>
/// <param name="MemberConfigRow">設定シート上のメンバー行番号です。</param>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="SourceWorkbookPath">読込み元の個人工数表パスです。</param>
/// <param name="SourceRowNumber">個人工数表上のプロジェクト行番号です。</param>
/// <param name="SourceValues">転記元セルの文字列値です。</param>
/// <param name="TypedSourceValues">転記元セルの型情報付き値です。</param>
/// <param name="ProjectName">プロジェクト名です。</param>
/// <param name="TaskName">タスク名です。</param>
/// <param name="Note">備考です。</param>
/// <param name="TotalHours">月間合計工数です。</param>
public sealed record AggregatedWorkRow(
    int MemberConfigRow,
    string EmployeeNumber,
    string FullName,
    string SourceWorkbookPath,
    int SourceRowNumber,
    IReadOnlyList<string> SourceValues,
    IReadOnlyList<ExcelCellValue> TypedSourceValues,
    string ProjectName,
    string TaskName,
    string Note,
    double TotalHours
);

/// <summary>
/// 残業・社内工数時間シートへ出力する1人分の集計結果を表します。
/// </summary>
/// <param name="MemberConfigRow">設定シート上のメンバー行番号です。</param>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="OvertimeHours">残業時間です。</param>
/// <param name="InternalWorkHours">社内工数時間です。</param>
/// <param name="TravelCost">交通費です。</param>
/// <param name="PrimaryExternalWork">工数が最も大きい社外ワーク名です。</param>
public sealed record AggregatedOvertimeRow(
    int MemberConfigRow,
    string EmployeeNumber,
    string FullName,
    double OvertimeHours,
    double InternalWorkHours,
    double TravelCost,
    string PrimaryExternalWork
);

/// <summary>
/// 個人工数表の集計処理結果を表します。
/// </summary>
/// <param name="SourceWorkbookPath">コピー元の集計ブックです。</param>
/// <param name="DestinationWorkbookPath">集計結果の出力先です。</param>
/// <param name="Year">集計対象年です。</param>
/// <param name="Month">集計対象月です。</param>
/// <param name="ConfiguredMemberCount">設定シートに登録された人数です。</param>
/// <param name="SuccessMemberCount">正常に読み込めた人数です。</param>
/// <param name="MissingFileCount">個人工数表が存在しなかった人数です。</param>
/// <param name="ErrorCount">読込みエラーが発生した人数です。</param>
/// <param name="WorkRowCount">工数一覧表へ出力した行数です。</param>
/// <param name="OvertimeRowCount">残業集計へ出力した行数です。</param>
public sealed record WorkloadAggregationResult(
    string SourceWorkbookPath,
    string DestinationWorkbookPath,
    int Year,
    int Month,
    int ConfiguredMemberCount,
    int SuccessMemberCount,
    int MissingFileCount,
    int ErrorCount,
    int WorkRowCount,
    int OvertimeRowCount
);

/// <summary>
/// 個人工数表の読込み時に発生したメンバー単位のエラーを表します。
/// </summary>
/// <param name="MemberConfigRow">設定シート上の行番号です。</param>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="WorkbookPath">読込み対象の個人工数表です。</param>
/// <param name="ErrorType">発生した例外の型名です。</param>
/// <param name="Message">例外の詳細文字列です。</param>
public sealed record WorkloadAggregationError(
    int MemberConfigRow,
    string EmployeeNumber,
    string FullName,
    string WorkbookPath,
    string ErrorType,
    string Message
);

/// <summary>
/// 1件以上の個人工数表の読込みに失敗したことを表します。
/// </summary>
public sealed class WorkloadAggregationException
    : Exception
{
    /// <summary>
    /// 個人工数表の読込みエラーを格納した例外を初期化します。
    /// </summary>
    /// <param name="message">例外の概要です。</param>
    /// <param name="errors">メンバーごとの読込みエラーです。</param>
    public WorkloadAggregationException(
        string message,
        IReadOnlyList<WorkloadAggregationError> errors)
        : base(message)
    {
        Errors = errors;
    }

    /// <summary>
    /// メンバーごとに発生した個人工数表の読込みエラーを取得します。
    /// </summary>
    public IReadOnlyList<WorkloadAggregationError>
        Errors
    { get; }
}
