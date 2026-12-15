using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 集計ブックの工数一覧表と
/// 残業・社内工数時間シートを更新します。
/// </summary>
public sealed class AggregationWorkbookWriter
{
    /// <summary>
    /// 元の集計ブックを出力先へコピーし、
    /// 工数一覧表と残業・社内工数時間シートを更新します。
    /// </summary>
    /// <remarks>
    /// マクロ付きブックをOpen XML SDKで更新し、
    /// 次回Excel起動時に全数式を再計算するよう設定します。
    /// </remarks>
    /// <param name="sourceWorkbookPath">
    /// コピー元の工数集計ブックです。
    /// </param>
    /// <param name="destinationWorkbookPath">
    /// 更新後ブックの出力先です。
    /// </param>
    /// <param name="data">
    /// 工数明細と残業・社内工数の集計結果です。
    /// </param>
    /// <exception cref="ArgumentException">
    /// コピー元または出力先のパスが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// dataがnullの場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// コピー元ブックが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// コピー元と出力先が同じ、またはWorkbookPartや対象シートがない場合に発生します。
    /// </exception>
    public void Write(string sourceWorkbookPath, string destinationWorkbookPath, WorkloadAggregationData data)
    {
        ValidateArguments(sourceWorkbookPath, destinationWorkbookPath, data);

        var destinationDirectory = Path.GetDirectoryName(destinationWorkbookPath);

        if (!string.IsNullOrWhiteSpace(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        File.Copy(sourceWorkbookPath, destinationWorkbookPath, overwrite: true);
        using var document = SpreadsheetDocument.Open(destinationWorkbookPath, isEditable: true);

        var workbookPart = document.WorkbookPart ?? throw new InvalidOperationException("集計ブックのWorkbookPartがありません。");

        var workWorksheetPart = ExcelCellReader.GetWorksheetPart(workbookPart, ExcelLayouts.WorkList.SheetName);
        var overtimeWorksheetPart = ExcelCellReader.GetWorksheetPart(workbookPart, ExcelLayouts.Overtime.SheetName);

        WriteWorkSheet(workWorksheetPart, data);
        WriteOvertimeSheet(overtimeWorksheetPart, data);
        SetFullCalculationOnOpen(workbookPart);

        workWorksheetPart.Worksheet?.Save();
        overtimeWorksheetPart.Worksheet?.Save();
        workbookPart.Workbook?.Save();
    }

    private static void ValidateArguments(string sourceWorkbookPath, string destinationWorkbookPath, WorkloadAggregationData data)
    {
        if (string.IsNullOrWhiteSpace(sourceWorkbookPath))
        {
            throw new ArgumentException("コピー元の集計ブックが未指定です。", nameof(sourceWorkbookPath));
        }

        if (!File.Exists(sourceWorkbookPath))
        {
            throw new FileNotFoundException("コピー元の集計ブックが見つかりません。", sourceWorkbookPath);
        }

        if (string.IsNullOrWhiteSpace(destinationWorkbookPath))
        {
            throw new ArgumentException("出力先の集計ブックが未指定です。", nameof(destinationWorkbookPath));
        }

        ArgumentNullException.ThrowIfNull(data);

        var sourceFullPath = Path.GetFullPath(sourceWorkbookPath);
        var destinationFullPath = Path.GetFullPath(destinationWorkbookPath);

        if (string.Equals(sourceFullPath, destinationFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("コピー元と出力先には別のファイルを指定してください。");
        }
    }

    private static void WriteWorkSheet(WorksheetPart worksheetPart, WorkloadAggregationData data)
    {
        var existingLastRow = FindLastUsedRow(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, ExcelLayouts.WorkList.EmployeeNumberColumn);
        var outputLastRow = data.WorkRows.Count == 0 ? ExcelLayouts.WorkList.FirstDataRow : ExcelLayouts.WorkList.FirstDataRow + checked((uint)data.WorkRows.Count) - 1;
        var clearLastRow = Math.Max(existingLastRow, outputLastRow);
        var outputComments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        ExcelCellWriter.ClearRangeValues(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, clearLastRow, ExcelLayouts.WorkList.EmployeeNumberColumn, ExcelLayouts.WorkList.LastDataColumn);

        for (var index = 0; index < data.WorkRows.Count; index++)
        {
            var destinationRow = ExcelLayouts.WorkList.FirstDataRow + checked((uint)index);
            if (destinationRow != ExcelLayouts.WorkList.FirstDataRow)
            {
                ExcelCellWriter.CopyRowStyles(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, destinationRow, ExcelLayouts.WorkList.EmployeeNumberColumn, ExcelLayouts.WorkList.LastDataColumn);
            }

            var workRow = data.WorkRows[index];
            WriteEmployeeNumber(worksheetPart, destinationRow, workRow.EmployeeNumber);
            ExcelCellWriter.WriteText(worksheetPart, destinationRow, ExcelLayouts.WorkList.EmployeeNameColumn, workRow.FullName,
                ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, ExcelLayouts.WorkList.EmployeeNameColumn));

            foreach (var item in workRow.Comments)
            {
                var destinationReference = $"{ExcelCellReader.GetColumnName(item.Key)}{destinationRow}";
                outputComments[destinationReference] = item.Value;
            }

            // 個人工数表のB～APを
            // 集計表のD～ARへ転記します。
            for (var sourceIndex = 0; sourceIndex < workRow.TypedSourceValues.Count; sourceIndex++)
            {
                var destinationColumn = sourceIndex + ExcelLayouts.WorkList.FirstDataColumn;
                var styleIndex = ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, destinationColumn);
                ExcelCellWriter.WriteValue(worksheetPart, destinationRow, destinationColumn, workRow.TypedSourceValues[sourceIndex], styleIndex);
            }

            // VBAと同じく、J列とK列は
            // 個人工数表の次行の値で上書きします。
            ExcelCellWriter.WriteText(
                worksheetPart,
                destinationRow,
                ExcelLayouts.WorkList.TaskColumn,
                workRow.TaskName,
                ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, ExcelLayouts.WorkList.TaskColumn)
            );

            ExcelCellWriter.WriteText(
                worksheetPart,
                destinationRow,
                ExcelLayouts.WorkList.NoteColumn,
                workRow.Note,
                ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, ExcelLayouts.WorkList.NoteColumn)
            );
        }

        ExcelCellCommentHelper.ReplaceComments(
            worksheetPart, ExcelLayouts.WorkList.FirstDataRow, clearLastRow,
            ExcelLayouts.WorkList.FirstDataColumn, ExcelLayouts.WorkList.LastDataColumn, outputComments);

        // 更新日時はVBAと同じG2へ記録します。
        var updateTimeStyle = ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.WorkList.UpdateTimeRow, ExcelLayouts.WorkList.UpdateTimeColumn);

        ExcelCellWriter.WriteNumber(
            worksheetPart,
            ExcelLayouts.WorkList.UpdateTimeRow,
            ExcelLayouts.WorkList.UpdateTimeColumn,
            DateTime.Now.ToOADate(),
            updateTimeStyle
        );
    }

    private static void WriteOvertimeSheet(WorksheetPart worksheetPart, WorkloadAggregationData data)
    {
        var existingLastRow = FindLastUsedRow(worksheetPart, ExcelLayouts.Overtime.FirstDataRow, ExcelLayouts.Overtime.FirstDataColumn);
        var outputLastRow = data.OvertimeRows.Count == 0 ? ExcelLayouts.Overtime.FirstDataRow : ExcelLayouts.Overtime.FirstDataRow + checked((uint)data.OvertimeRows.Count) - 1;
        var clearLastRow = Math.Max(existingLastRow, outputLastRow);

        ExcelCellWriter.ClearRangeValues(
            worksheetPart,
            ExcelLayouts.Overtime.FirstDataRow,
            clearLastRow,
            ExcelLayouts.Overtime.FirstDataColumn,
            ExcelLayouts.Overtime.LastDataColumn
        );

        for (var index = 0; index < data.OvertimeRows.Count; index++)
        {
            var destinationRow = ExcelLayouts.Overtime.FirstDataRow + checked((uint)index);

            if (destinationRow != ExcelLayouts.Overtime.FirstDataRow)
            {
                ExcelCellWriter.CopyRowStyles(
                    worksheetPart,
                    ExcelLayouts.Overtime.FirstDataRow,
                    destinationRow,
                    ExcelLayouts.Overtime.FirstDataColumn,
                    ExcelLayouts.Overtime.LastDataColumn
                );
            }

            var overtimeRow = data.OvertimeRows[index];

            string[] overtimeData = new string[]
            {
                overtimeRow.FullName,
                overtimeRow.OvertimeHours.ToString(CultureInfo.InvariantCulture),
                overtimeRow.InternalWorkHours.ToString(CultureInfo.InvariantCulture),
                overtimeRow.TravelCost.ToString(CultureInfo.InvariantCulture),
                overtimeRow.PrimaryExternalWork
            };

            for (var columnIndex = 0; columnIndex < overtimeData.Length; columnIndex++)
            {
                var destinationColumn = ExcelLayouts.Overtime.FirstDataColumn + columnIndex;
                var styleIndex = ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.Overtime.FirstDataRow, destinationColumn);
                ExcelCellWriter.WriteText(worksheetPart, destinationRow, destinationColumn, overtimeData[columnIndex], styleIndex);
            }
        }
    }

    private static void WriteEmployeeNumber(WorksheetPart worksheetPart, uint rowIndex, string employeeNumber)
    {
        var styleIndex = ExcelCellWriter.GetStyleIndex(worksheetPart, ExcelLayouts.WorkList.FirstDataRow, ExcelLayouts.WorkList.EmployeeNumberColumn);
        if (double.TryParse(employeeNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericEmployeeNumber))
        {
            ExcelCellWriter.WriteNumber(worksheetPart, rowIndex, ExcelLayouts.WorkList.EmployeeNumberColumn, numericEmployeeNumber, styleIndex);
            return;
        }

        ExcelCellWriter.WriteText(worksheetPart, rowIndex, ExcelLayouts.WorkList.EmployeeNumberColumn, employeeNumber, styleIndex);
    }

    private static uint FindLastUsedRow(WorksheetPart worksheetPart, uint minimumRow, int keyColumn)
    {
        var sheetData = worksheetPart.Worksheet?.GetFirstChild<SheetData>();
        if (sheetData is null)
        {
            return minimumRow;
        }

        var lastUsedRow = minimumRow;
        foreach (var row in sheetData.Elements<Row>())
        {
            var rowIndex = row.RowIndex?.Value;
            if (!rowIndex.HasValue || rowIndex.Value < minimumRow)
            {
                continue;
            }

            var cellReference = ExcelCellReader.GetColumnName(keyColumn) + rowIndex.Value.ToString(CultureInfo.InvariantCulture);

            var cell = row.Elements<Cell>().FirstOrDefault(item => string.Equals(item.CellReference?.Value, cellReference, StringComparison.OrdinalIgnoreCase));
            if (cell is null)
            {
                continue;
            }

            var hasValue =
                cell.CellValue is not null ||
                cell.InlineString is not null ||
                cell.CellFormula is not null;

            if (hasValue)
            {
                lastUsedRow = Math.Max(lastUsedRow, rowIndex.Value);
            }
        }

        return lastUsedRow;
    }

    private static void SetFullCalculationOnOpen(WorkbookPart workbookPart)
    {
        var calculationProperties = workbookPart.Workbook?.CalculationProperties;
        if (calculationProperties is null)
        {
            calculationProperties = new CalculationProperties();
            workbookPart.Workbook?.Append(calculationProperties);
        }

        calculationProperties.ForceFullCalculation = true;
        calculationProperties.FullCalculationOnLoad = true;
        calculationProperties.CalculationMode = CalculateModeValues.Auto;
    }
}
