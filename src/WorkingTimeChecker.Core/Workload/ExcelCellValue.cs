using DocumentFormat.OpenXml.Packaging;
using System.Globalization;
using DocumentFormat.OpenXml.Spreadsheet;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// Excelセルから読み取った値と型情報を保持します。
/// </summary>
/// <param name="Text">セル値をInvariantCultureで表した文字列です。</param>
/// <param name="ValueType">セル値の種類です。</param>
/// <param name="Formula">セルに設定されていた数式です。</param>
public sealed record ExcelCellValue(
    string Text,
    ExcelCellValueType ValueType,
    string? Formula = null)
{
    /// <summary>
    /// 空セルを表す共有インスタンスです。
    /// </summary>
    public static ExcelCellValue Empty { get; } =
        new(
            Text: string.Empty,
            ValueType: ExcelCellValueType.Empty
        );

    /// <summary>
    /// 値が空として扱われるかを取得します。
    /// </summary>
    public bool IsEmpty =>
        ValueType == ExcelCellValueType.Empty ||
        string.IsNullOrWhiteSpace(Text);

    /// <summary>
    /// 数値セルとして読み取られたかを取得します。
    /// </summary>
    public bool IsNumeric =>
        ValueType == ExcelCellValueType.Number;

    /// <summary>
    /// 真偽値セルとして読み取られたかを取得します。
    /// </summary>
    public bool IsBoolean =>
        ValueType == ExcelCellValueType.Boolean;

    /// <summary>
    /// Open XMLのセルから値、型、数式を読み取ります。
    /// </summary>
    /// <param name="workbookPart">セルを含むワークブックパートです。</param>
    /// <param name="cell">読み取るセルです。nullの場合は空値を返します。</param>
    /// <returns>型情報付きのセル値です。</returns>
    public static ExcelCellValue FromCell(
        WorkbookPart workbookPart,
        Cell? cell)
    {
        if (cell is null)
        {
            return Empty;
        }

        var formula =
            cell.CellFormula?.Text;

        var rawValue =
            cell.CellValue?.InnerText
            ?? string.Empty;

        if (cell.DataType?.Value ==
            CellValues.SharedString)
        {
            var text = ReadSharedString(
                workbookPart,
                rawValue
            );

            return new ExcelCellValue(
                Text: text,
                ValueType:
                    string.IsNullOrEmpty(text)
                        ? ExcelCellValueType.Empty
                        : ExcelCellValueType.Text,
                Formula: formula
            );
        }

        if (cell.DataType?.Value ==
            CellValues.InlineString)
        {
            var text =
                cell.InlineString?.Text?.Text
                ?? string.Concat(
                    cell.InlineString?
                        .Elements<Run>()
                        .Select(
                            run =>
                                run.Text?.Text
                                ?? string.Empty
                        )
                    ?? Enumerable.Empty<string>()
                );

            return new ExcelCellValue(
                Text: text,
                ValueType:
                    string.IsNullOrEmpty(text)
                        ? ExcelCellValueType.Empty
                        : ExcelCellValueType.Text,
                Formula: formula
            );
        }

        if (cell.DataType?.Value ==
            CellValues.Boolean)
        {
            return new ExcelCellValue(
                Text:
                    rawValue == "1"
                        ? "TRUE"
                        : "FALSE",
                ValueType:
                    ExcelCellValueType.Boolean,
                Formula: formula
            );
        }

        if (cell.DataType?.Value ==
            CellValues.String)
        {
            return new ExcelCellValue(
                Text: rawValue,
                ValueType:
                    string.IsNullOrEmpty(rawValue)
                        ? ExcelCellValueType.Empty
                        : ExcelCellValueType.Text,
                Formula: formula
            );
        }

        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return new ExcelCellValue(
                Text: string.Empty,
                ValueType:
                    ExcelCellValueType.Empty,
                Formula: formula
            );
        }

        if (double.TryParse(
                rawValue,
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out _))
        {
            return new ExcelCellValue(
                Text: rawValue,
                ValueType:
                    ExcelCellValueType.Number,
                Formula: formula
            );
        }

        return new ExcelCellValue(
            Text: rawValue,
            ValueType:
                ExcelCellValueType.Text,
            Formula: formula
        );
    }

    /// <summary>
    /// 文字列からテキスト型のセル値を作成します。
    /// </summary>
    /// <param name="value">セルへ設定する文字列です。</param>
    /// <returns>
    /// 空文字列またはnullの場合は<see cref="Empty"/>、
    /// それ以外はテキスト型のセル値です。
    /// </returns>
    public static ExcelCellValue FromText(
        string? value)
    {
        var text =
            value ?? string.Empty;

        return string.IsNullOrEmpty(text)
            ? Empty
            : new ExcelCellValue(
                Text: text,
                ValueType:
                    ExcelCellValueType.Text
            );
    }

    /// <summary>
    /// 数値から数値型のセル値を作成します。
    /// </summary>
    /// <param name="value">セルへ設定する数値です。</param>
    /// <returns>InvariantCultureで文字列化した数値型セル値です。</returns>
    public static ExcelCellValue FromNumber(
        double value)
    {
        return new ExcelCellValue(
            Text: value.ToString(
                "0.################",
                CultureInfo.InvariantCulture
            ),
            ValueType:
                ExcelCellValueType.Number
        );
    }

    private static string ReadSharedString(
        WorkbookPart workbookPart,
        string rawValue)
    {
        if (!int.TryParse(
                rawValue,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var index))
        {
            return rawValue;
        }

        var item =
            workbookPart
                .SharedStringTablePart?
                .SharedStringTable?
                .Elements<SharedStringItem>()
                .ElementAtOrDefault(index);

        if (item is null)
        {
            return string.Empty;
        }

        // InnerTextを使用すると、Excel内部の
        // ふりがな情報まで連結される場合がある。
        if (item.Text is not null)
        {
            return item.Text.Text;
        }

        return string.Concat(
            item
                .Elements<Run>()
                .Select(
                    run =>
                        run.Text?.Text
                        ?? string.Empty
                )
        );
    }
}

/// <summary>
/// Excelセル値として扱うデータ型を表します。
/// </summary>
public enum ExcelCellValueType
{
    /// <summary>値がないセルです。</summary>
    Empty,

    /// <summary>文字列値です。</summary>
    Text,

    /// <summary>数値です。</summary>
    Number,

    /// <summary>真偽値です。</summary>
    Boolean,
}
