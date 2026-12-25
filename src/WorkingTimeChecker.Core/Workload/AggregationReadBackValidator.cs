using DocumentFormat.OpenXml.Packaging;
using System.Globalization;
using static WorkingTimeChecker.Core.Workload.ExcelLayouts;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// C#で書き込んだ集計ブックを再度読み取り、
/// 個人工数表から計算した期待値と比較します。
/// </summary>
public sealed class AggregationReadBackValidator
{
    /// <summary>
    /// 集計ブックから対象年月とメンバー設定を読み取るリーダーです。
    /// </summary>
    private readonly AggregationSettingsReader _settingsReader;

    /// <summary>
    /// 個人工数表から検証用の期待値を読み取るリーダーです。
    /// </summary>
    private readonly MemberWorkbookReader _memberReader;

    /// <summary>
    /// 既定の各リーダーを使用して検証処理を初期化します。
    /// </summary>
    public AggregationReadBackValidator()
        : this(new AggregationSettingsReader(), new MemberWorkbookReader())
    {
    }

    /// <summary>
    /// 指定されたリーダーを使用して検証処理を初期化します。
    /// </summary>
    /// <param name="settingsReader">集計設定のリーダーです。</param>
    /// <param name="memberReader">個人工数表のリーダーです。</param>
    internal AggregationReadBackValidator(AggregationSettingsReader settingsReader, MemberWorkbookReader memberReader)
    {
        _settingsReader = settingsReader;
        _memberReader = memberReader;
    }

    /// <summary>
    /// 集計後ブックを読み戻し、個人工数表から再作成した期待値と比較します。
    /// </summary>
    /// <remarks>
    /// 工数行数、残業行数、セル値を検証します。
    /// </remarks>
    /// <param name="sourceWorkbookPath">
    /// 設定と個人工数表の参照元となる集計ブックです。
    /// </param>
    /// <param name="outputWorkbookPath">
    /// 読み戻して検証する集計後ブックです。
    /// </param>
    /// <param name="writeLog">処理状況を出力するログ処理です。</param>
    /// <returns>行数とセル値の検証結果です。</returns>
    /// <exception cref="FileNotFoundException">
    /// コピー元または検証対象ブックが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// WorkbookPartまたは検証対象シートが存在しない場合に発生します。
    /// </exception>
    public AggregationReadBackResult Validate(string sourceWorkbookPath, string outputWorkbookPath, Action<string>? writeLog = null)
    {
        writeLog ??= _ => { };

        if (!File.Exists(sourceWorkbookPath))
        {
            throw new FileNotFoundException("コピー元の集計ブックが見つかりません。", sourceWorkbookPath);
        }

        if (!File.Exists(outputWorkbookPath))
        {
            throw new FileNotFoundException("検証対象の集計ブックが見つかりません。", outputWorkbookPath);
        }

        writeLog("読み戻し用の期待値を作成します。");

        var settings = _settingsReader.Read(sourceWorkbookPath);
        var expectedWorkRows = new List<ExpectedAggregationWorkRow>();
        var expectedOvertimeRows = new List<ExpectedAggregationOvertimeRow>();
        var readErrors = new List<AggregationReadBackError>();

        foreach (var member in settings.Members)
        {
            if (!File.Exists(member.WorkbookPath))
            {
                continue;
            }

            try
            {
                var memberData = ReadMemberWithRetry(member, settings.MonthlySheetName);

                foreach (var sourceRow in memberData.WorkRows)
                {
                    expectedWorkRows.Add(
                        new ExpectedAggregationWorkRow(EmployeeNumber: member.EmployeeNumber,
                            FullName: member.FullName,
                            SourceWorkbookPath: member.WorkbookPath,
                            SourceRowNumber: sourceRow.SourceRowNumber,
                            TypedSourceValues: sourceRow.TypedSourceValues,
                            TaskName: sourceRow.TaskName,
                            Note: sourceRow.Note,
                            Comments: sourceRow.Comments
                        )
                    );
                }

                expectedOvertimeRows.Add(
                    new ExpectedAggregationOvertimeRow(
                        EmployeeNumber: member.EmployeeNumber,
                        FullName: member.FullName,
                        OvertimeHours: memberData.OvertimeHours,
                        InternalWorkHours: memberData.InternalWorkHours,
                        TravelCost: memberData.TravelCost,
                        PrimaryExternalWork: memberData.PrimaryExternalWork
                    )
                );
            }
            catch (Exception exception)
            {
                readErrors.Add(
                    new AggregationReadBackError(
                        EmployeeNumber: member.EmployeeNumber,
                        FullName: member.FullName,
                        WorkbookPath: member.WorkbookPath,
                        Message: exception.ToString()
                    )
                );
            }
        }

        if (readErrors.Count > 0)
        {
            return new AggregationReadBackResult(
                IsSuccess: false,
                ExpectedWorkRowCount: expectedWorkRows.Count,
                ActualWorkRowCount: 0,
                ExpectedOvertimeRowCount: expectedOvertimeRows.Count,
                ActualOvertimeRowCount: 0,
                DifferenceCount: 0,
                ReadErrors: readErrors,
                Differences: Array.Empty<AggregationCellDifference>()
            );
        }

        writeLog($"期待する工数行数: {expectedWorkRows.Count}");
        writeLog($"期待する残業集計行数: {expectedOvertimeRows.Count}");

        using var stream = new FileStream(outputWorkbookPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = SpreadsheetDocument.Open(stream, isEditable: false);
        var workbookPart = document.WorkbookPart ?? throw new InvalidOperationException("出力ブックのWorkbookPartがありません。");

        var workWorksheetPart = ExcelCellReader.GetWorksheetPart(workbookPart, ExcelLayouts.WorkList.SheetName);
        var overtimeWorksheetPart = ExcelCellReader.GetWorksheetPart(workbookPart, ExcelLayouts.Overtime.SheetName);
        var actualWorkRowCount = CountContinuousRows(workbookPart, workWorksheetPart, ExcelLayouts.WorkList.FirstDataRow, keyColumn: ExcelLayouts.WorkList.EmployeeNumberColumn);
        var actualOvertimeRowCount = CountContinuousRows(workbookPart, overtimeWorksheetPart, ExcelLayouts.Overtime.FirstDataRow, keyColumn: ExcelLayouts.Overtime.FirstDataColumn);
        var differences = new List<AggregationCellDifference>();

        CompareWorkRows(workbookPart, workWorksheetPart, expectedWorkRows, actualWorkRowCount, differences);
        CompareOvertimeRows(workbookPart, overtimeWorksheetPart, expectedOvertimeRows, actualOvertimeRowCount, differences);

        var isSuccess =
            readErrors.Count == 0 &&
            expectedWorkRows.Count == actualWorkRowCount &&
            expectedOvertimeRows.Count == actualOvertimeRowCount &&
            differences.Count == 0;

        return new AggregationReadBackResult(
            IsSuccess: isSuccess,
            ExpectedWorkRowCount: expectedWorkRows.Count,
            ActualWorkRowCount: actualWorkRowCount,
            ExpectedOvertimeRowCount: expectedOvertimeRows.Count,
            ActualOvertimeRowCount: actualOvertimeRowCount,
            DifferenceCount: differences.Count,
            ReadErrors: readErrors,
            Differences: differences
        );
    }

    private static void CompareWorkRows(
        WorkbookPart workbookPart,
        WorksheetPart worksheetPart,
        IReadOnlyList<ExpectedAggregationWorkRow> expectedRows,
        int actualRowCount,
        List<AggregationCellDifference> differences)
    {
        var sharedRowCount = Math.Min(expectedRows.Count, actualRowCount);
        var actualComments = ExcelCellCommentHelper.ReadComments(worksheetPart);

        for (var index = 0; index < sharedRowCount; index++)
        {
            var rowNumber = ExcelLayouts.WorkList.FirstDataRow + checked((uint)index);
            var expectedRow = expectedRows[index];

            CompareCell(
                workbookPart,
                worksheetPart,
                ExcelLayouts.WorkList.SheetName,
                rowNumber,
                ExcelLayouts.WorkList.EmployeeNumberColumn,
                ExcelCellValue.FromText(expectedRow.EmployeeNumber),
                expectedRow,
                differences
            );

            CompareCell(
                workbookPart,
                worksheetPart,
                ExcelLayouts.WorkList.SheetName,
                rowNumber,
                ExcelLayouts.WorkList.EmployeeNameColumn,
                ExcelCellValue.FromText(expectedRow.FullName),
                expectedRow,
                differences
            );

            for (var sourceIndex = 0; sourceIndex < expectedRow.TypedSourceValues.Count; sourceIndex++)
            {
                var destinationColumn = sourceIndex + ExcelLayouts.WorkList.FirstDataColumn;

                // J列とK列は、VBAと同じく
                // 次行のタスクと備考で上書きするため、
                // 元行のB～APとの比較から除外します。
                if (destinationColumn is ExcelLayouts.WorkList.TaskColumn or ExcelLayouts.WorkList.NoteColumn)
                {
                    continue;
                }

                CompareCell(
                    workbookPart,
                    worksheetPart,
                    ExcelLayouts.WorkList.SheetName,
                    rowNumber,
                    destinationColumn,
                    expectedRow.TypedSourceValues[sourceIndex],
                    expectedRow,
                    differences
                );
            }

            CompareCell(
                workbookPart,
                worksheetPart,
                ExcelLayouts.WorkList.SheetName,
                rowNumber,
                ExcelLayouts.WorkList.TaskColumn,
                ExcelCellValue.FromText(expectedRow.TaskName),
                expectedRow,
                differences
            );

            CompareCell(
                workbookPart,
                worksheetPart,
                ExcelLayouts.WorkList.SheetName,
                rowNumber,
                ExcelLayouts.WorkList.NoteColumn,
                ExcelCellValue.FromText(expectedRow.Note),
                expectedRow,
                differences
            );

            for (var column = ExcelLayouts.WorkList.FirstDataColumn; column <= ExcelLayouts.WorkList.LastDataColumn; column++)
            {
                var reference = $"{ExcelCellReader.GetColumnName(column)}{rowNumber}";

                expectedRow.Comments.TryGetValue(column, out var expectedComment);
                actualComments.TryGetValue(reference, out var actualComment);

                if (string.Equals(expectedComment ?? "", actualComment ?? "", StringComparison.Ordinal)) continue;

                differences.Add(new AggregationCellDifference(
                    SheetName: ExcelLayouts.WorkList.SheetName,
                    RowNumber: checked((int)rowNumber),
                    ColumnName: ExcelCellReader.GetColumnName(column),
                    EmployeeNumber: expectedRow.EmployeeNumber,
                    FullName: expectedRow.FullName,
                    Expected: expectedComment ?? "",
                    Actual: actualComment ?? ""));
            }
        }
    }

    private static void CompareOvertimeRows(
        WorkbookPart workbookPart,
        WorksheetPart worksheetPart,
        IReadOnlyList<ExpectedAggregationOvertimeRow> expectedRows,
        int actualRowCount,
        List<AggregationCellDifference> differences)
    {
        var sharedRowCount = Math.Min(expectedRows.Count, actualRowCount);

        for (var index = 0; index < sharedRowCount; index++)
        {
            var rowNumber = ExcelLayouts.Overtime.FirstDataRow + checked((uint)index);
            var expectedRow = expectedRows[index];

            string[] overtimeData = new string[]
            {
                expectedRow.FullName,
                expectedRow.OvertimeHours.ToString(CultureInfo.InvariantCulture),
                expectedRow.InternalWorkHours.ToString(CultureInfo.InvariantCulture),
                expectedRow.TravelCost.ToString(CultureInfo.InvariantCulture),
                expectedRow.PrimaryExternalWork
            };

            for (var columnIndex = 0; columnIndex < overtimeData.Length; columnIndex++)
            {
                var destinationColumn = ExcelLayouts.Overtime.FirstDataColumn + columnIndex;
                var expectedValue = ExcelCellValue.FromText(overtimeData[columnIndex]);
                CompareOvertimeCell(
                    workbookPart,
                    worksheetPart,
                    rowNumber,
                    destinationColumn,
                    expectedValue,
                    expectedRow,
                    differences
                );
            }
        }
    }

    private static void CompareCell(
        WorkbookPart workbookPart,
        WorksheetPart worksheetPart,
        string sheetName,
        uint rowNumber,
        int columnNumber,
        ExcelCellValue expected,
        ExpectedAggregationWorkRow expectedRow,
        List<AggregationCellDifference> differences)
    {
        var actual = ExcelCellValue.FromCell(workbookPart, ExcelCellReader.GetCell(worksheetPart, rowNumber, columnNumber));

        if (ValuesEqual(expected, actual))
        {
            return;
        }

        differences.Add(
            new AggregationCellDifference(
                SheetName: sheetName,
                RowNumber: checked((int)rowNumber),
                ColumnName: ExcelCellReader.GetColumnName(columnNumber),
                EmployeeNumber: expectedRow.EmployeeNumber,
                FullName: expectedRow.FullName,
                Expected: expected.Text,
                Actual: actual.Text
            )
        );
    }

    private static void CompareOvertimeCell(
        WorkbookPart workbookPart,
        WorksheetPart worksheetPart,
        uint rowNumber,
        int columnNumber,
        ExcelCellValue expected,
        ExpectedAggregationOvertimeRow expectedRow,
        List<AggregationCellDifference> differences)
    {
        var actual = ExcelCellValue.FromCell(workbookPart, ExcelCellReader.GetCell(worksheetPart, rowNumber, columnNumber));

        if (ValuesEqual(expected, actual))
        {
            return;
        }

        differences.Add(
            new AggregationCellDifference(
                SheetName: ExcelLayouts.Overtime.SheetName,
                RowNumber: checked((int)rowNumber),
                ColumnName: ExcelCellReader.GetColumnName(columnNumber),
                EmployeeNumber: expectedRow.EmployeeNumber,
                FullName: expectedRow.FullName,
                Expected: expected.Text,
                Actual: actual.Text
            )
        );
    }

    private static bool ValuesEqual(ExcelCellValue expected, ExcelCellValue actual)
    {
        var expectedText = NormalizeText(expected.Text);
        var actualText = NormalizeText(actual.Text);

        if (string.Equals(expectedText, actualText, StringComparison.Ordinal))
        {
            return true;
        }

        if (double.TryParse(expectedText, NumberStyles.Any, CultureInfo.InvariantCulture, out var expectedNumber) &&
            double.TryParse(actualText, NumberStyles.Any, CultureInfo.InvariantCulture, out var actualNumber))
        {
            return Math.Abs(expectedNumber - actualNumber) <= 0.000001;
        }

        return false;
    }

    private static string NormalizeText(string? value)
    {
        return (value ?? string.Empty).Replace("\r\n", "\n").Trim();
    }

    private static int CountContinuousRows(WorkbookPart workbookPart, WorksheetPart worksheetPart, uint firstRow, int keyColumn)
    {
        var count = 0;

        for (var rowNumber = firstRow; rowNumber <= 10000; rowNumber++)
        {
            var value = ExcelCellReader.GetCellText(workbookPart, ExcelCellReader.GetCell(worksheetPart, rowNumber, keyColumn));

            if (string.IsNullOrWhiteSpace(value))
            {
                break;
            }

            count++;
        }

        return count;
    }

    private MemberWorkbookData ReadMemberWithRetry(AggregationMember member, string monthlySheetName)
    {
        const int maximumAttempts = 3;
        const int retryDelayMilliseconds = 2000;

        Exception? lastException = null;

        for (var attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            try
            {
                return _memberReader.Read(member.WorkbookPath, monthlySheetName);
            }
            catch (IOException exception)
            {
                lastException = exception;
            }
            catch (InvalidDataException exception)
            {
                lastException = exception;
            }

            if (attempt < maximumAttempts)
            {
                Thread.Sleep(retryDelayMilliseconds);
            }
        }

        throw new IOException($"個人工数表を読み取れませんでした: {member.WorkbookPath}", lastException);
    }
}

/// <summary>
/// 集計ブックの読み戻し検証結果を表します。
/// </summary>
/// <param name="IsSuccess">すべての検証に成功した場合はtrueです。</param>
/// <param name="ExpectedWorkRowCount">期待する工数明細行数です。</param>
/// <param name="ActualWorkRowCount">実際の工数明細行数です。</param>
/// <param name="ExpectedOvertimeRowCount">期待する残業・社内工数行数です。</param>
/// <param name="ActualOvertimeRowCount">実際の残業・社内工数行数です。</param>
/// <param name="DifferenceCount">不一致セル数です。</param>
/// <param name="ReadErrors">個人工数表の読込み時に発生したエラーです。</param>
/// <param name="Differences">検出されたセル差異です。</param>
public sealed record AggregationReadBackResult(
    bool IsSuccess,
    int ExpectedWorkRowCount,
    int ActualWorkRowCount,
    int ExpectedOvertimeRowCount,
    int ActualOvertimeRowCount,
    int DifferenceCount,
    IReadOnlyList<AggregationReadBackError> ReadErrors,
    IReadOnlyList<AggregationCellDifference> Differences
);

/// <summary>
/// 読み戻し検証用の期待値作成時に発生した、
/// メンバー単位の個人工数表読込みエラーを表します。
/// </summary>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="WorkbookPath">読込みに失敗した個人工数表のパスです。</param>
/// <param name="Message">例外の詳細文字列です。</param>
public sealed record AggregationReadBackError(
    string EmployeeNumber,
    string FullName,
    string WorkbookPath,
    string Message
);

/// <summary>
/// 集計ブックの期待値と実際値が異なるセルを表します。
/// </summary>
/// <param name="SheetName">差異を検出したシート名です。</param>
/// <param name="RowNumber">差異を検出した行番号です。</param>
/// <param name="ColumnName">差異を検出したExcel列名です。</param>
/// <param name="EmployeeNumber">対象社員番号です。</param>
/// <param name="FullName">対象社員氏名です。</param>
/// <param name="Expected">期待値です。</param>
/// <param name="Actual">実際値です。</param>
public sealed record AggregationCellDifference(
    string SheetName,
    int RowNumber,
    string ColumnName,
    string EmployeeNumber,
    string FullName,
    string Expected,
    string Actual
);

/// <summary>
/// 個人工数表から作成した、工数一覧表の期待値を表します。
/// </summary>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="SourceWorkbookPath">期待値の読込み元ブックです。</param>
/// <param name="SourceRowNumber">読込み元の行番号です。</param>
/// <param name="TypedSourceValues">B列からAP列までの期待値です。</param>
/// <param name="TaskName">J列へ出力するタスク名です。</param>
/// <param name="Note">K列へ出力する備考です。</param>
/// <param name="Comments">転記先列番号と期待するコメント本文の対応表です。</param>
internal sealed record ExpectedAggregationWorkRow(
    string EmployeeNumber,
    string FullName,
    string SourceWorkbookPath,
    int SourceRowNumber,
    IReadOnlyList<ExcelCellValue> TypedSourceValues,
    string TaskName,
    string Note,
    IReadOnlyDictionary<int, string> Comments
);

/// <summary>
/// 個人工数表から作成した、残業・社内工数集計の期待値を表します。
/// </summary>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="OvertimeHours">期待する残業時間です。</param>
/// <param name="InternalWorkHours">期待する社内工数時間です。</param>
/// <param name="TravelCost">期待する交通費です。</param>
/// <param name="PrimaryExternalWork">期待する主な社外ワーク名です。</param>
internal sealed record ExpectedAggregationOvertimeRow(
    string EmployeeNumber,
    string FullName,
    double OvertimeHours,
    double InternalWorkHours,
    double TravelCost,
    string PrimaryExternalWork
);
