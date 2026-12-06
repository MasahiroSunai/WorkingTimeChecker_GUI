using DocumentFormat.OpenXml.Packaging;
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Spreadsheet;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 既存のセル書式を維持しながら、
/// Excelセルへ値を書き込みます。
/// </summary>
/// <remarks>
/// 行番号と列番号はExcelと同じ1始まりです。
/// 既存セルまたは書式がない場合は必要な行とセルを作成します。
/// </remarks>
internal static class ExcelCellWriter
{
    /// <summary>
    /// 指定位置のセルを取得し、存在しない場合は行とセルを作成します。
    /// </summary>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="rowIndex">1始まりの行番号です。</param>
    /// <param name="columnIndex">1始まりの列番号です。</param>
    /// <returns>既存または新規作成したセルです。</returns>
    public static Cell GetOrCreateCell(
        WorksheetPart worksheetPart,
        uint rowIndex,
        int columnIndex)
    {
        var sheetData =
            worksheetPart.Worksheet?.GetFirstChild<SheetData>()
            ?? worksheetPart.Worksheet?.AppendChild(
                new SheetData()
            );

        var row = sheetData?
            .Elements<Row>()
            .FirstOrDefault(
                item =>
                    item.RowIndex?.Value ==
                    rowIndex
            );

        if (row is null)
        {
            row = new Row
            {
                RowIndex = rowIndex,
            };

            var nextRow = sheetData?
                .Elements<Row>()
                .FirstOrDefault(
                    item =>
                        item.RowIndex?.Value >
                        rowIndex
                );

            if (nextRow is null)
            {
                sheetData?.Append(row);
            }
            else
            {
                sheetData?.InsertBefore(
                    row,
                    nextRow
                );
            }
        }

        var cellReference =
            ExcelCellReader.GetColumnName(
                columnIndex
            ) +
            rowIndex.ToString(
                CultureInfo.InvariantCulture
            );

        var existingCell = row
            .Elements<Cell>()
            .FirstOrDefault(
                item => string.Equals(
                    item.CellReference?.Value,
                    cellReference,
                    StringComparison.OrdinalIgnoreCase
                )
            );

        if (existingCell is not null)
        {
            return existingCell;
        }

        var newCell = new Cell
        {
            CellReference =
                cellReference,
        };

        var nextCell = row
            .Elements<Cell>()
            .FirstOrDefault(
                item =>
                    GetColumnIndex(
                        item.CellReference?.Value
                    ) >
                    columnIndex
            );

        if (nextCell is null)
        {
            row.Append(newCell);
        }
        else
        {
            row.InsertBefore(
                newCell,
                nextCell
            );
        }

        return newCell;
    }

    /// <summary>
    /// 指定セルへ型情報付きの値を書き込みます。
    /// </summary>
    /// <remarks>
    /// 既存の数式と値は置き換えます。
    /// styleIndexが指定された場合はセル書式も設定します。
    /// </remarks>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="rowIndex">1始まりの行番号です。</param>
    /// <param name="columnIndex">1始まりの列番号です。</param>
    /// <param name="value">書き込む値と型情報です。</param>
    /// <param name="styleIndex">設定するOpen XMLスタイル番号です。</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// 未対応のセル値型が指定された場合に発生します。
    /// </exception>
    public static void WriteValue(
        WorksheetPart worksheetPart,
        uint rowIndex,
        int columnIndex,
        ExcelCellValue value,
        uint? styleIndex = null)
    {
        var cell = GetOrCreateCell(
            worksheetPart,
            rowIndex,
            columnIndex
        );

        if (styleIndex.HasValue)
        {
            cell.StyleIndex =
                styleIndex.Value;
        }

        cell.CellFormula = null;
        cell.InlineString = null;

        switch (value.ValueType)
        {
            case ExcelCellValueType.Empty:
                ClearValue(cell);
                break;

            case ExcelCellValueType.Text:
                cell.DataType =
                    CellValues.InlineString;

                cell.CellValue = null;

                cell.InlineString =
                    new InlineString(
                        new Text(value.Text)
                        {
                            Space =
                                SpaceProcessingModeValues
                                    .Preserve,
                        }
                    );
                break;

            case ExcelCellValueType.Number:
                cell.DataType = null;

                cell.CellValue =
                    new CellValue(
                        value.Text
                    );
                break;

            case ExcelCellValueType.Boolean:
                cell.DataType =
                    CellValues.Boolean;

                cell.CellValue =
                    new CellValue(
                        string.Equals(
                            value.Text,
                            "TRUE",
                            StringComparison.OrdinalIgnoreCase
                        )
                            ? "1"
                            : "0"
                    );
                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    value.ValueType,
                    "未対応のセル値型です。"
                );
        }
    }

    /// <summary>
    /// 指定セルへ文字列を書き込みます。
    /// </summary>
    /// <remarks>
    /// 既存の値と数式を置き換えます。
    /// styleIndexが指定された場合はセル書式も設定します。
    /// </remarks>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="rowIndex">1始まりの行番号です。</param>
    /// <param name="columnIndex">1始まりの列番号です。</param>
    /// <param name="value">書き込む文字列です。nullは空セルとして扱います。</param>
    /// <param name="styleIndex">設定するOpen XMLスタイル番号です。</param>
    public static void WriteText(
        WorksheetPart worksheetPart,
        uint rowIndex,
        int columnIndex,
        string? value,
        uint? styleIndex = null)
    {
        WriteValue(
            worksheetPart,
            rowIndex,
            columnIndex,
            ExcelCellValue.FromText(value),
            styleIndex
        );
    }

    /// <summary>
    /// 指定セルへ数値を書き込みます。
    /// </summary>
    /// <remarks>
    /// 既存の値と数式を置き換えます。
    /// styleIndexが指定された場合はセル書式も設定します。
    /// </remarks>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="rowIndex">1始まりの行番号です。</param>
    /// <param name="columnIndex">1始まりの列番号です。</param>
    /// <param name="value">書き込む数値です。</param>
    /// <param name="styleIndex">設定するOpen XMLスタイル番号です。</param>
    public static void WriteNumber(
        WorksheetPart worksheetPart,
        uint rowIndex,
        int columnIndex,
        double value,
        uint? styleIndex = null)
    {
        WriteValue(
            worksheetPart,
            rowIndex,
            columnIndex,
            ExcelCellValue.FromNumber(value),
            styleIndex
        );
    }

    /// <summary>
    /// 指定範囲の値、数式、データ型を消去し、セル書式は保持します。
    /// </summary>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="firstRow">消去する最初の行番号です。</param>
    /// <param name="lastRow">消去する最後の行番号です。</param>
    /// <param name="firstColumn">消去する最初の列番号です。</param>
    /// <param name="lastColumn">消去する最後の列番号です。</param>
    public static void ClearRangeValues(
        WorksheetPart worksheetPart,
        uint firstRow,
        uint lastRow,
        int firstColumn,
        int lastColumn)
    {
        for (var rowIndex = firstRow;
             rowIndex <= lastRow;
             rowIndex++)
        {
            for (var columnIndex = firstColumn;
                 columnIndex <= lastColumn;
                 columnIndex++)
            {
                var cell =
                    ExcelCellReader.GetCell(
                        worksheetPart,
                        rowIndex,
                        columnIndex
                    );

                if (cell is null)
                {
                    continue;
                }

                ClearValue(cell);
            }
        }
    }

    /// <summary>
    /// 指定セルのOpen XMLスタイル番号を取得します。
    /// </summary>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="rowIndex">1始まりの行番号です。</param>
    /// <param name="columnIndex">1始まりの列番号です。</param>
    /// <returns>スタイルが設定されている場合は番号、それ以外はnullです。</returns>
    public static uint? GetStyleIndex(
        WorksheetPart worksheetPart,
        uint rowIndex,
        int columnIndex)
    {
        return ExcelCellReader
            .GetCell(
                worksheetPart,
                rowIndex,
                columnIndex
            )
            ?.StyleIndex
            ?.Value;
    }

    /// <summary>
    /// 指定した列範囲について、コピー元行のセル書式をコピー先行へ設定します。
    /// </summary>
    /// <param name="worksheetPart">対象ワークシートです。</param>
    /// <param name="sourceRow">書式のコピー元となる行番号です。</param>
    /// <param name="destinationRow">書式を設定する行番号です。</param>
    /// <param name="firstColumn">コピー対象の最初の列番号です。</param>
    /// <param name="lastColumn">コピー対象の最後の列番号です。</param>
    public static void CopyRowStyles(
        WorksheetPart worksheetPart,
        uint sourceRow,
        uint destinationRow,
        int firstColumn,
        int lastColumn)
    {
        for (var column = firstColumn;
             column <= lastColumn;
             column++)
        {
            var sourceStyle =
                GetStyleIndex(
                    worksheetPart,
                    sourceRow,
                    column
                );

            if (!sourceStyle.HasValue)
            {
                continue;
            }

            var destinationCell =
                GetOrCreateCell(
                    worksheetPart,
                    destinationRow,
                    column
                );

            destinationCell.StyleIndex =
                sourceStyle.Value;
        }
    }

    private static void ClearValue(
        Cell cell)
    {
        cell.CellFormula = null;
        cell.CellValue = null;
        cell.InlineString = null;
        cell.DataType = null;
    }

    private static int GetColumnIndex(
        string? cellReference)
    {
        if (string.IsNullOrWhiteSpace(
                cellReference))
        {
            return int.MaxValue;
        }

        var result = 0;

        foreach (var character
                 in cellReference)
        {
            if (!char.IsLetter(character))
            {
                break;
            }

            result =
                result * 26 +
                char.ToUpperInvariant(
                    character
                ) -
                'A' +
                1;
        }

        return result;
    }
}
