using DocumentFormat.OpenXml.Packaging;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 個人工数表の月度シートから工数明細、残業時間、交通費、
/// 社内工数時間、主な社外工数を読み取ります。
/// </summary>
public sealed class MemberWorkbookReader
{
    /// <summary>工数明細の最初のプロジェクト行です。</summary>
    private const int FirstWorkRow = 13;

    /// <summary>工数明細を探索する最後の行です。</summary>
    private const int LastWorkRow = 100;

    /// <summary>
    /// プロジェクト行から次のプロジェクト行までの間隔です。
    /// 間の行にはタスク名と備考があります。
    /// </summary>
    private const int WorkRowInterval = 2;

    /// <summary>転記元となる最初の列番号（B列）です。</summary>
    private const int FirstSourceColumn = 2;

    /// <summary>転記元となる最後の列番号（AP列）です。</summary>
    private const int LastSourceColumn = 42;

    /// <summary>プロジェクト名を読み取るG列です。</summary>
    private const int ProjectColumn = 7;

    /// <summary>次行のタスク名を読み取るG列です。</summary>
    private const int TaskColumn = 7;

    /// <summary>次行の備考を読み取るI列です。</summary>
    private const int NoteColumn = 9;

    /// <summary>対象行の月間合計工数が入るAP列です。</summary>
    private const int TotalColumn = 42;

    /// <summary>個人工数表の月間残業時間が入力されているセル参照 (AQ2) です。</summary>
    private const string OvertimeCell = "AQ2";

    /// <summary>個人工数表の交通費合計が入力されているセル参照 (G417) です。</summary>
    private const string TravelCostCell = "G417";

    /// <summary>
    /// 指定された個人工数表の月度シートを読み取ります。
    /// </summary>
    /// <param name="workbookPath">個人工数表のパスです。</param>
    /// <param name="monthlySheetName">読み取る月度シート名です。</param>
    /// <returns>工数明細、残業時間、交通費などの読取り結果です。</returns>
    /// <exception cref="ArgumentException">
    /// workbookPathまたはmonthlySheetNameが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 個人工数表が存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// WorkbookPartまたは対象月度シートが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// 工数、残業時間、交通費を数値へ変換できない場合に発生します。
    /// </exception>
    public MemberWorkbookData Read(
        string workbookPath,
        string monthlySheetName)
    {
        if (string.IsNullOrWhiteSpace(workbookPath))
        {
            throw new ArgumentException(
                "個人工数表のパスが未指定です。",
                nameof(workbookPath)
            );
        }

        if (string.IsNullOrWhiteSpace(monthlySheetName))
        {
            throw new ArgumentException(
                "月度シート名が未指定です。",
                nameof(monthlySheetName)
            );
        }

        if (!File.Exists(workbookPath))
        {
            throw new FileNotFoundException(
                "個人工数表が見つかりません。",
                workbookPath
            );
        }

        using var workbookStream =
            new FileStream(
                workbookPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite |
                FileShare.Delete
            );

        using var document =
            SpreadsheetDocument.Open(
                workbookStream,
                isEditable: false
            );

        var workbookPart =
            document.WorkbookPart
            ?? throw new InvalidOperationException(
                "個人工数表のWorkbookPartがありません。"
            );

        var worksheetPart =
            ExcelCellReader.GetWorksheetPart(
                workbookPart,
                monthlySheetName
            );

        var overtimeHours =
            ExcelCellReader.GetCellDouble(
                workbookPart,
                ExcelCellReader.GetCell(
                    worksheetPart,
                    OvertimeCell
                )
            );

        var travelCost =
            ExcelCellReader.GetCellDouble(
                workbookPart,
                ExcelCellReader.GetCell(
                    worksheetPart,
                    TravelCostCell
                )
            );

        var rows =
            new List<MemberWorkRow>();

        for (var rowNumber = FirstWorkRow;
             rowNumber <= LastWorkRow;
             rowNumber += WorkRowInterval)
        {
            var totalCell =
                ExcelCellReader.GetCell(
                    worksheetPart,
                    (uint)rowNumber,
                    TotalColumn
                );

            var totalText =
                ExcelCellReader.GetCellText(
                    workbookPart,
                    totalCell
                ).Trim();

            // VBAと同じ条件:
            // AP列が空でない行のみ集計対象とする。
            if (string.IsNullOrWhiteSpace(totalText))
            {
                continue;
            }

            var sourceValues =
                new List<string>(
                    LastSourceColumn -
                    FirstSourceColumn +
                    1
                );

            var typedSourceValues =
                new List<ExcelCellValue>(
                    LastSourceColumn -
                    FirstSourceColumn +
                    1
                );

            for (var columnNumber =
                     FirstSourceColumn;
                 columnNumber <=
                     LastSourceColumn;
                 columnNumber++)
            {
                var cell =
                    ExcelCellReader.GetCell(
                        worksheetPart,
                        (uint)rowNumber,
                        columnNumber
                    );

                var typedValue =
                    ExcelCellValue.FromCell(
                        workbookPart,
                        cell
                    );

                typedSourceValues.Add(
                    typedValue
                );

                sourceValues.Add(
                    typedValue.Text
                );
            }

            var projectName =
                ExcelCellReader.GetCellText(
                    workbookPart,
                    ExcelCellReader.GetCell(
                        worksheetPart,
                        (uint)rowNumber,
                        ProjectColumn
                    )
                ).Trim();

            var taskName =
                ExcelCellReader.GetCellText(
                    workbookPart,
                    ExcelCellReader.GetCell(
                        worksheetPart,
                        (uint)(rowNumber + 1),
                        TaskColumn
                    )
                ).Trim();

            var note =
                ExcelCellReader.GetCellText(
                    workbookPart,
                    ExcelCellReader.GetCell(
                        worksheetPart,
                        (uint)(rowNumber + 1),
                        NoteColumn
                    )
                ).Trim();

            var totalHours =
                ExcelCellReader.GetCellDouble(
                    workbookPart,
                    totalCell
                );

            rows.Add(
                new MemberWorkRow(
                    SourceRowNumber: rowNumber,
                    SourceValues: sourceValues,
                    TypedSourceValues: typedSourceValues,
                    ProjectName: projectName,
                    TaskName: taskName,
                    Note: note,
                    TotalHours: totalHours
                )
            );
        }

        var internalWorkHours =
            rows
                .Where(
                    row => string.Equals(
                        row.ProjectName,
                        "社内工数",
                        StringComparison.Ordinal
                    )
                )
                .Sum(
                    row => row.TotalHours
                );

        var primaryExternalWork =
            rows
                .Where(
                    row => !row.ProjectName.Contains(
                        "社内工数",
                        StringComparison.Ordinal
                    )
                )
                .GroupBy(
                    row => BuildWorkKey(
                        row.ProjectName,
                        row.TaskName
                    ),
                    StringComparer.Ordinal
                )
                .Select(
                    group => new
                    {
                        WorkName = group.Key,
                        Hours = group.Sum(
                            row => row.TotalHours
                        ),
                    }
                )
                .OrderByDescending(
                    item => item.Hours
                )
                .ThenBy(
                    item => item.WorkName,
                    StringComparer.Ordinal
                )
                .FirstOrDefault()?
                .WorkName
            ?? string.Empty;

        return new MemberWorkbookData(
            WorkbookPath: workbookPath,
            MonthlySheetName: monthlySheetName,
            OvertimeHours: overtimeHours,
            TravelCost: travelCost,
            InternalWorkHours: internalWorkHours,
            PrimaryExternalWork: primaryExternalWork,
            WorkRows: rows
        );
    }

    private static string BuildWorkKey(
        string projectName,
        string taskName)
    {
        return projectName + "-" + taskName;
    }
}

/// <summary>
/// 個人工数表の月度シートから読み取った集計元データを表します。
/// </summary>
/// <param name="WorkbookPath">読込み元の個人工数表パスです。</param>
/// <param name="MonthlySheetName">読込み元の月度シート名です。</param>
/// <param name="OvertimeHours">月間の残業時間です。</param>
/// <param name="TravelCost">月間の交通費です。</param>
/// <param name="InternalWorkHours">月間の社内工数合計です。</param>
/// <param name="PrimaryExternalWork">
/// 社内工数を除いて工数が最も大きいプロジェクト・タスク名です。
/// </param>
/// <param name="WorkRows">集計対象となった工数明細行です。</param>
public sealed record MemberWorkbookData(
    string WorkbookPath,
    string MonthlySheetName,
    double OvertimeHours,
    double TravelCost,
    double InternalWorkHours,
    string PrimaryExternalWork,
    IReadOnlyList<MemberWorkRow> WorkRows
);

/// <summary>
/// 個人工数表から読み取った1件の工数明細を表します。
/// </summary>
/// <param name="SourceRowNumber">個人工数表上のプロジェクト行番号です。</param>
/// <param name="SourceValues">B列からAP列までの文字列値です。</param>
/// <param name="TypedSourceValues">
/// B列からAP列までの型情報付きセル値です。
/// </param>
/// <param name="ProjectName">プロジェクト名です。</param>
/// <param name="TaskName">プロジェクト行の次行から取得したタスク名です。</param>
/// <param name="Note">プロジェクト行の次行から取得した備考です。</param>
/// <param name="TotalHours">AP列から取得した月間合計工数です。</param>
public sealed record MemberWorkRow(
    int SourceRowNumber,
    IReadOnlyList<string> SourceValues,
    IReadOnlyList<ExcelCellValue> TypedSourceValues,
    string ProjectName,
    string TaskName,
    string Note,
    double TotalHours
);
