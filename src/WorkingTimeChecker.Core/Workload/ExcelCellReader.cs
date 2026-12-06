using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// Open XML SDKのワークブックからシートとセル値を読み取ります。
/// </summary>
/// <remarks>
/// 行番号と列番号はExcelと同じ1始まりです。
/// </remarks>
internal static class ExcelCellReader
{
    /// <summary>
    /// 指定されたシート名のWorksheetPartを取得します。
    /// </summary>
    /// <param name="workbookPart">ワークブックパート</param>
    /// <param name="sheetName">シート名</param>
    /// <returns>ワークシートパート</returns>
    /// <exception cref="InvalidOperationException">シートが見つからない場合</exception>
    public static WorksheetPart GetWorksheetPart(
        WorkbookPart workbookPart,
        string sheetName)
    {
        var sheet = workbookPart
            .Workbook?
            .Sheets?
            .Elements<Sheet>()
            .FirstOrDefault(
                item => string.Equals(
                    item.Name?.Value,
                    sheetName,
                    StringComparison.Ordinal
                )
            );

        if (sheet is null)
        {
            throw new InvalidOperationException(
                $"シートが見つかりません: {sheetName}"
            );
        }

        if (sheet.Id?.Value is null)
        {
            throw new InvalidOperationException(
                $"シートIDがありません: {sheetName}"
            );
        }

        return (WorksheetPart)workbookPart.GetPartById(
            sheet.Id.Value
        );
    }

    /// <summary>
    /// A1形式のセル参照からセルを取得します。
    /// セルが存在しない場合はnullです。
    /// </summary>
    /// <param name="worksheetPart">ワークシートパート</param>
    /// <param name="cellReference">セル参照</param>
    /// <returns>セル、またはnull</returns>
    public static Cell? GetCell(
        WorksheetPart worksheetPart,
        string cellReference)
    {
        return worksheetPart
            .Worksheet?
            .Descendants<Cell>()
            .FirstOrDefault(
                cell => string.Equals(
                    cell.CellReference?.Value,
                    cellReference,
                    StringComparison.OrdinalIgnoreCase
                )
            );
    }

    /// <summary>
    /// 1始まりの行番号と列番号からセルを取得します。
    /// </summary>
    /// <param name="worksheetPart">ワークシートパート</param>
    /// <param name="rowIndex">行番号</param>
    /// <param name="columnIndex">列番号</param>
    /// <returns>セル、またはnull</returns>
    public static Cell? GetCell(
        WorksheetPart worksheetPart,
        uint rowIndex,
        int columnIndex)
    {
        var cellReference =
            GetColumnName(columnIndex) +
            rowIndex.ToString(
                CultureInfo.InvariantCulture
            );

        return GetCell(
            worksheetPart,
            cellReference
        );
    }

    /// <summary>
    /// セルの表示元となる文字列値を取得します。
    /// </summary>
    /// <remarks>
    /// 共有文字列、インライン文字列、真偽値を解決します。
    /// 数値書式や日付書式の表示変換は行いません。
    /// </remarks>
    /// <param name="workbookPart">ワークブックパート</param>
    /// <param name="cell">セル</param>
    /// <returns>セルの表示文字列</returns>
    public static string GetCellText(
        WorkbookPart workbookPart,
        Cell? cell)
    {
        if (cell is null)
        {
            return string.Empty;
        }

        var rawValue =
            cell.CellValue?.InnerText
            ?? cell.InnerText
            ?? string.Empty;

        if (cell.DataType?.Value ==
            CellValues.SharedString)
        {
            if (!int.TryParse(
                    rawValue,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var sharedStringIndex))
            {
                return rawValue;
            }

            var sharedStringPart =
                workbookPart.SharedStringTablePart;

            var sharedString = sharedStringPart?
                .SharedStringTable?
                .Elements<SharedStringItem>()
                .ElementAtOrDefault(
                    sharedStringIndex
                );

            if (sharedString is null)
            {
                return string.Empty;
            }

            // InnerTextを使用すると、Excel内部の
            // ふりがな情報まで連結される場合がある。
            // 表示文字のTextとRunだけを取得する。
            if (sharedString.Text is not null)
            {
                return sharedString.Text.Text;
            }

            return string.Concat(
                sharedString
                    .Elements<Run>()
                    .Select(
                        run => run.Text?.Text
                            ?? string.Empty
                    )
            );
        }

        if (cell.DataType?.Value ==
            CellValues.InlineString)
        {
            return cell.InlineString?.InnerText
                ?? string.Empty;
        }

        if (cell.DataType?.Value ==
            CellValues.Boolean)
        {
            return rawValue == "1"
                ? "TRUE"
                : "FALSE";
        }

        return rawValue;
    }

    /// <summary>
    /// セル値をInvariantCultureの数値として取得します。
    /// </summary>
    /// <param name="workbookPart">セルを含むワークブックパートです。</param>
    /// <param name="cell">読み取るセルです。</param>
    /// <param name="defaultValue">空セルの場合に返す既定値です。</param>
    /// <returns>セルの数値、または既定値です。</returns>
    public static double GetCellDouble(
        WorkbookPart workbookPart,
        Cell? cell,
        double defaultValue = 0)
    {
        var text = GetCellText(
            workbookPart,
            cell
        );

        if (string.IsNullOrWhiteSpace(text))
        {
            return defaultValue;
        }

        if (double.TryParse(
                text,
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out var value))
        {
            return value;
        }

        throw new InvalidDataException(
            $"セルの値を数値へ変換できません: " +
            $"{cell?.CellReference?.Value} = {text}"
        );
    }

    /// <summary>
    /// 1始まりの列番号をExcel列名へ変換します。
    /// </summary>
    /// <param name="columnIndex">1始まりの列番号です。</param>
    /// <returns>A、Z、AAなどの列名です。</returns>
    public static string GetColumnName(
        int columnIndex)
    {
        if (columnIndex <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(columnIndex),
                "列番号は1以上で指定してください。"
            );
        }

        var dividend = columnIndex;
        var columnName = string.Empty;

        while (dividend > 0)
        {
            var remainder =
                (dividend - 1) % 26;

            columnName =
                Convert.ToChar('A' + remainder) +
                columnName;

            dividend =
                (dividend - remainder - 1) / 26;
        }

        return columnName;
    }

    /// <summary>
    /// ワークブックの名前付き範囲からシート名と先頭セル参照を取得します。
    /// </summary>
    /// <param name="workbookPart">対象ワークブックパートです。</param>
    /// <param name="definedName">解決する名前付き範囲名です。</param>
    /// <returns>参照先シート名と先頭セル参照です。</returns>
    public static DefinedNameReference
        ResolveDefinedName(
            WorkbookPart workbookPart,
            string definedName)
    {
        var item = workbookPart
            .Workbook?
            .DefinedNames?
            .Elements<DefinedName>()
            .FirstOrDefault(
                name => string.Equals(
                    name.Name?.Value,
                    definedName,
                    StringComparison.Ordinal
                )
            );

        if (item is null ||
            string.IsNullOrWhiteSpace(item.Text))
        {
            throw new InvalidOperationException(
                $"名前付き範囲が見つかりません: " +
                definedName
            );
        }

        var reference = item.Text
            .Replace("$", string.Empty)
            .Trim();

        var separatorIndex =
            reference.LastIndexOf('!');

        if (separatorIndex <= 0 ||
            separatorIndex >= reference.Length - 1)
        {
            throw new InvalidOperationException(
                $"名前付き範囲の形式が不正です: " +
                $"{definedName} = {item.Text}"
            );
        }

        var sheetName = reference[
            ..separatorIndex
        ].Trim('\'');

        var cellReference = reference[
            (separatorIndex + 1)..
        ];

        var rangeSeparatorIndex =
            cellReference.IndexOf(':');

        if (rangeSeparatorIndex >= 0)
        {
            cellReference = cellReference[
                ..rangeSeparatorIndex
            ];
        }

        return new DefinedNameReference(
            SheetName: sheetName,
            CellReference: cellReference
        );
    }
}

/// <summary>
/// 名前付き範囲から解決したシート名とセル参照を表します。
/// </summary>
/// <param name="SheetName">参照先シート名です。</param>
/// <param name="CellReference">A1形式のセル参照です。</param>
internal sealed record DefinedNameReference(
    string SheetName,
    string CellReference
);
