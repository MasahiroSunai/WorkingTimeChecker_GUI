using DocumentFormat.OpenXml.Packaging;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 個人工数表の月度シートから工数明細、残業時間、交通費、
/// 社内工数時間、主な社外工数を読み取ります。
/// </summary>
public sealed class MemberWorkbookReader
{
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
    public MemberWorkbookData Read(string workbookPath, string monthlySheetName)
    {
        if (string.IsNullOrWhiteSpace(workbookPath))
        {
            throw new ArgumentException("個人工数表のパスが未指定です。", nameof(workbookPath));
        }

        if (string.IsNullOrWhiteSpace(monthlySheetName))
        {
            throw new ArgumentException("月度シート名が未指定です。", nameof(monthlySheetName));
        }

        if (!File.Exists(workbookPath))
        {
            throw new FileNotFoundException("個人工数表が見つかりません。", workbookPath);
        }

        using var workbookStream = new FileStream(workbookPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = SpreadsheetDocument.Open(workbookStream, isEditable: false);
        var workbookPart = document.WorkbookPart ?? throw new InvalidOperationException("個人工数表のWorkbookPartがありません。");
        var worksheetPart = ExcelCellReader.GetWorksheetPart(workbookPart, monthlySheetName);
        var cellComments = ExcelCellCommentHelper.ReadComments(worksheetPart);
        var overtimeHours = ExcelCellReader.GetCellDouble(workbookPart, ExcelCellReader.GetCell(worksheetPart, ExcelLayouts.Member.OvertimeCell));
        var travelCost = ExcelCellReader.GetCellDouble(workbookPart, ExcelCellReader.GetCell(worksheetPart, ExcelLayouts.Member.TravelCostCell));

        var rows = new List<MemberWorkRow>();

        for (var rowNumber = ExcelLayouts.Member.FirstWorkRow; rowNumber <= ExcelLayouts.Member.LastWorkRow; rowNumber += ExcelLayouts.Member.WorkRowInterval)
        {
            var totalCell = ExcelCellReader.GetCell(worksheetPart, (uint)rowNumber, ExcelLayouts.Member.TotalColumn);
            var totalText = ExcelCellReader.GetCellText(workbookPart, totalCell).Trim();

            // VBAと同じ条件:
            // AP列が空でない行のみ集計対象とする。
            if (string.IsNullOrWhiteSpace(totalText))
            {
                continue;
            }

            var sourceValues = new List<string>(ExcelLayouts.Member.LastSourceColumn - ExcelLayouts.Member.FirstSourceColumn + 1);
            var typedSourceValues = new List<ExcelCellValue>(ExcelLayouts.Member.LastSourceColumn - ExcelLayouts.Member.FirstSourceColumn + 1);

            for (var columnNumber = ExcelLayouts.Member.FirstSourceColumn; columnNumber <= ExcelLayouts.Member.LastSourceColumn; columnNumber++)
            {
                var cell = ExcelCellReader.GetCell(worksheetPart, (uint)rowNumber, columnNumber);
                var typedValue = ExcelCellValue.FromCell(workbookPart, cell);
                typedSourceValues.Add(typedValue);
                sourceValues.Add(typedValue.Text);
            }

            var projectName = ExcelCellReader.GetCellText(workbookPart, ExcelCellReader.GetCell(worksheetPart, (uint)rowNumber, ExcelLayouts.Member.ProjectColumn)).Trim();
            var taskName = ExcelCellReader.GetCellText(workbookPart, ExcelCellReader.GetCell(worksheetPart, (uint)(rowNumber + 1), ExcelLayouts.Member.TaskColumn)).Trim();
            var note = ExcelCellReader.GetCellText(workbookPart, ExcelCellReader.GetCell(worksheetPart, (uint)(rowNumber + 1), ExcelLayouts.Member.NoteColumn)).Trim();
            var totalHours = ExcelCellReader.GetCellDouble(workbookPart, totalCell);
            var rowComments = new Dictionary<int, string>();

            for (var columnNumber = ExcelLayouts.Member.FirstSourceColumn; columnNumber <= ExcelLayouts.Member.LastSourceColumn; columnNumber++)
            {
                var sourceReference = $"{ExcelCellReader.GetColumnName(columnNumber)}{rowNumber}";
                var destinationColumn = columnNumber - ExcelLayouts.Member.FirstSourceColumn + ExcelLayouts.WorkList.FirstDataColumn;

                if (cellComments.TryGetValue(sourceReference, out var commentText))
                {
                    rowComments[destinationColumn] = commentText;
                }
            }

            var taskReference = $"{ExcelCellReader.GetColumnName(ExcelLayouts.Member.TaskColumn)}{rowNumber + 1}";
            var noteReference = $"{ExcelCellReader.GetColumnName(ExcelLayouts.Member.NoteColumn)}{rowNumber + 1}";

            // J列は次行G列のタスクコメントを使用します。
            rowComments.Remove(ExcelLayouts.WorkList.TaskColumn);
            if (cellComments.TryGetValue(taskReference, out var taskComment))
            {
                rowComments[ExcelLayouts.WorkList.TaskColumn] = taskComment;
            }

            // K列は次行I列の備考コメントを使用します。
            rowComments.Remove(ExcelLayouts.WorkList.NoteColumn);
            if (cellComments.TryGetValue(noteReference, out var noteComment))
            {
                rowComments[ExcelLayouts.WorkList.NoteColumn] = noteComment;
            }

            rows.Add(
                new MemberWorkRow(
                    SourceRowNumber: rowNumber,
                    SourceValues: sourceValues,
                    TypedSourceValues: typedSourceValues,
                    ProjectName: projectName,
                    TaskName: taskName,
                    Note: note,
                    TotalHours: totalHours,
                    Comments: rowComments
                )
            );
        }

        var internalWorkHours = rows.Where(row => string.Equals(row.ProjectName, "社内工数", StringComparison.Ordinal)).Sum(row => row.TotalHours);

        var primaryExternalWork =
            rows.Where(row => !row.ProjectName.Contains("社内工数", StringComparison.Ordinal))
                .GroupBy(row => BuildWorkKey(row.ProjectName, row.TaskName), StringComparer.Ordinal)
                .Select(group => new { WorkName = group.Key, Hours = group.Sum(row => row.TotalHours), })
                .OrderByDescending(item => item.Hours)
                .ThenBy(item => item.WorkName, StringComparer.Ordinal)
                .FirstOrDefault()?.WorkName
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

    private static string BuildWorkKey(string projectName, string taskName)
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
/// <param name="Comments">転記先列番号とコメント本文の対応表です。</param>
public sealed record MemberWorkRow(
    int SourceRowNumber,
    IReadOnlyList<string> SourceValues,
    IReadOnlyList<ExcelCellValue> TypedSourceValues,
    string ProjectName,
    string TaskName,
    string Note,
    double TotalHours,
    IReadOnlyDictionary<int, string> Comments
);
