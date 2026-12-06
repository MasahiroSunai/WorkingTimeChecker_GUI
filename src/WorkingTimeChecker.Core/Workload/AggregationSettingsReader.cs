using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 工数集計ブックの設定シートから、対象年月とメンバー情報を読み取ります。
/// </summary>
public sealed class AggregationSettingsReader
{
    /// <summary>
    /// 対象年月とメンバー一覧を保持する設定シート名です。
    /// </summary>
    private const string SettingsSheetName = "工数集計表_設定シート";

    /// <summary>
    /// 工数集計ブックから対象年月、月度シート名、
    /// メンバーの社員番号・氏名・個人工数表パスを読み取ります。
    /// </summary>
    /// <param name="workbookPath">読み込む工数集計ブックのパスです。</param>
    /// <returns>対象年月とメンバー情報を含む集計設定です。</returns>
    /// <exception cref="ArgumentException">
    /// workbookPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 工数集計ブックが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// 対象年月、セル参照、または設定シートの値が不正な場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// WorkbookPartまたは設定シートが存在しない場合に発生します。
    /// </exception>
    public AggregationSettings Read(
        string workbookPath)
    {
        if (string.IsNullOrWhiteSpace(workbookPath))
        {
            throw new ArgumentException(
                "集計ブックのパスが未指定です。",
                nameof(workbookPath)
            );
        }

        if (!File.Exists(workbookPath))
        {
            throw new FileNotFoundException(
                "集計ブックが見つかりません。",
                workbookPath
            );
        }

        using var stream =
            new FileStream(
                workbookPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );

        using var document =
            SpreadsheetDocument.Open(
                stream,
                isEditable: false
            );

        var workbookPart =
            document.WorkbookPart
            ?? throw new InvalidOperationException(
                "集計ブックのWorkbookPartがありません。"
            );

        var worksheetPart =
            ExcelCellReader.GetWorksheetPart(
                workbookPart,
                SettingsSheetName
            );

        var yearReference =
            new DefinedNameReference(
                SettingsSheetName,
                "B8"
            );

        var monthReference =
            new DefinedNameReference(
                SettingsSheetName,
                "C8"
            );

        var serverPathReference =
            new DefinedNameReference(
                SettingsSheetName,
                "G8"
            );

        var nameReference =
            new DefinedNameReference(
                SettingsSheetName,
                "D8"
            );

        var employeeNumberReference =
            new DefinedNameReference(
                SettingsSheetName,
                "H8"
            );

        var fullNameReference =
            new DefinedNameReference(
                SettingsSheetName,
                "I8"
            );

        ValidateSettingsSheet(
            yearReference,
            monthReference,
            serverPathReference,
            nameReference,
            employeeNumberReference,
            fullNameReference
        );

        var year = ReadInteger(
            workbookPart,
            worksheetPart,
            yearReference.CellReference,
            "年"
        );

        var month = ReadInteger(
            workbookPart,
            worksheetPart,
            monthReference.CellReference,
            "月"
        );

        if (month is < 1 or > 12)
        {
            throw new InvalidDataException(
                $"月が1～12ではありません: {month}"
            );
        }

        var headerRow =
            GetRowIndex(
                serverPathReference.CellReference
            );

        var serverPathColumn =
            GetColumnIndex(
                serverPathReference.CellReference
            );

        var nameColumn =
            GetColumnIndex(
                nameReference.CellReference
            );

        var employeeNumberColumn =
            GetColumnIndex(
                employeeNumberReference.CellReference
            );

        var fullNameColumn =
            GetColumnIndex(
                fullNameReference.CellReference
            );

        var lastRow = FindLastUsedRow(
            workbookPart,
            worksheetPart,
            serverPathColumn,
            headerRow + 1
        );

        var members =
            new List<AggregationMember>();

        for (var rowIndex = headerRow + 1;
             rowIndex <= lastRow;
             rowIndex++)
        {
            var serverPathCell =
                ExcelCellReader.GetCell(
                    worksheetPart,
                    (uint)rowIndex,
                    serverPathColumn
                );

            var serverPath =
                ExcelCellReader.GetCellText(
                    workbookPart,
                    serverPathCell
                ).Trim();

            if (string.IsNullOrWhiteSpace(serverPath))
            {
                continue;
            }

            var nameCell =
                ExcelCellReader.GetCell(
                    worksheetPart,
                    (uint)rowIndex,
                    nameColumn
                );

            var employeeNumberCell =
                ExcelCellReader.GetCell(
                    worksheetPart,
                    (uint)rowIndex,
                    employeeNumberColumn
                );

            var fullNameCell =
                ExcelCellReader.GetCell(
                    worksheetPart,
                    (uint)rowIndex,
                    fullNameColumn
                );

            var member = new AggregationMember(
                RowNumber: rowIndex,
                Name: ExcelCellReader.GetCellText(
                    workbookPart,
                    nameCell
                ).Trim(),
                EmployeeNumber:
                    ExcelCellReader.GetCellText(
                        workbookPart,
                        employeeNumberCell
                    ).Trim(),
                FullName:
                    ExcelCellReader.GetCellText(
                        workbookPart,
                        fullNameCell
                    ).Trim(),
                WorkbookPath:
                    NormalizeWindowsPath(
                        serverPath
                    ),
                NameCellStyleIndex:
                    nameCell?.StyleIndex?.Value
            );

            members.Add(member);
        }

        return new AggregationSettings(
            Year: year,
            Month: month,
            MonthlySheetName:
                $"{year}-{month}月度",
            Members: members
        );
    }

    private static void ValidateSettingsSheet(
        DefinedNameReference yearReference,
        DefinedNameReference monthReference,
        DefinedNameReference serverPathReference,
        DefinedNameReference nameReference,
        DefinedNameReference employeeNumberReference,
        DefinedNameReference fullNameReference)
    {
        var references = new[]
        {
            yearReference,
            monthReference,
            serverPathReference,
            nameReference,
            employeeNumberReference,
            fullNameReference,
        };

        foreach (var reference in references)
        {
            if (!string.Equals(
                    reference.SheetName,
                    SettingsSheetName,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "名前付き範囲が設定シート以外を" +
                    "参照しています: " +
                    $"{reference.SheetName}!" +
                    reference.CellReference
                );
            }
        }
    }

    private static int ReadInteger(
        WorkbookPart workbookPart,
        WorksheetPart worksheetPart,
        string cellReference,
        string itemName)
    {
        var text = ExcelCellReader.GetCellText(
            workbookPart,
            ExcelCellReader.GetCell(
                worksheetPart,
                cellReference
            )
        ).Trim();

        if (int.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var value))
        {
            return value;
        }

        if (double.TryParse(
                text,
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out var doubleValue))
        {
            return Convert.ToInt32(
                doubleValue
            );
        }

        throw new InvalidDataException(
            $"{itemName}を数値へ変換できません: " +
            $"{cellReference} = {text}"
        );
    }

    private static int FindLastUsedRow(
        WorkbookPart workbookPart,
        WorksheetPart worksheetPart,
        int columnIndex,
        int startRow)
    {
        var lastRow = startRow - 1;

        var sheetData =
            worksheetPart.Worksheet?.GetFirstChild<
                DocumentFormat.OpenXml.Spreadsheet.SheetData
            >();

        if (sheetData is null)
        {
            return lastRow;
        }

        foreach (var row in sheetData.Elements<
                     DocumentFormat.OpenXml.Spreadsheet.Row
                 >())
        {
            var rowIndex =
                checked((int)(row.RowIndex?.Value ?? 0));

            if (rowIndex < startRow)
            {
                continue;
            }

            var cell =
                ExcelCellReader.GetCell(
                    worksheetPart,
                    (uint)rowIndex,
                    columnIndex
                );

            var value =
                ExcelCellReader.GetCellText(
                    workbookPart,
                    cell
                );

            if (!string.IsNullOrWhiteSpace(value))
            {
                lastRow = Math.Max(
                    lastRow,
                    rowIndex
                );
            }
        }

        return lastRow;
    }

    private static int GetColumnIndex(
        string cellReference)
    {
        var match = Regex.Match(
            cellReference,
            "^[A-Za-z]+"
        );

        if (!match.Success)
        {
            throw new InvalidDataException(
                $"セル参照から列を取得できません: " +
                cellReference
            );
        }

        var result = 0;

        foreach (var character
                 in match.Value.ToUpperInvariant())
        {
            result =
                result * 26 +
                character - 'A' + 1;
        }

        return result;
    }

    private static int GetRowIndex(
        string cellReference)
    {
        var match = Regex.Match(
            cellReference,
            "[0-9]+$"
        );

        if (!match.Success ||
            !int.TryParse(
                match.Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var rowIndex))
        {
            throw new InvalidDataException(
                $"セル参照から行を取得できません: " +
                cellReference
            );
        }

        return rowIndex;
    }

    private static string NormalizeWindowsPath(
        string path)
    {
        var normalized =
            path.Replace(
                '/',
                Path.DirectorySeparatorChar
            );

        if (normalized.StartsWith(
                @"\\",
                StringComparison.Ordinal))
        {
            return normalized;
        }

        return normalized;
    }
}

/// <summary>
/// 工数集計の対象年月、月度シート名、対象メンバーを表します。
/// </summary>
/// <param name="Year">対象年です。</param>
/// <param name="Month">対象月です。</param>
/// <param name="MonthlySheetName">個人工数表の月度シート名です。</param>
/// <param name="Members">集計対象メンバーです。</param>
public sealed record AggregationSettings(
    int Year,
    int Month,
    string MonthlySheetName,
    IReadOnlyList<AggregationMember> Members
);

/// <summary>
/// 設定シートに登録された1人分のメンバー情報を表します。
/// </summary>
/// <param name="RowNumber">設定シート上の行番号です。</param>
/// <param name="Name">設定シートの名前欄の値です。</param>
/// <param name="EmployeeNumber">社員番号です。</param>
/// <param name="FullName">社員氏名です。</param>
/// <param name="WorkbookPath">個人工数表のパスです。</param>
/// <param name="NameCellStyleIndex">
/// 名前セルに設定されているOpen XMLのスタイル番号です。
/// </param>
public sealed record AggregationMember(
    int RowNumber,
    string Name,
    string EmployeeNumber,
    string FullName,
    string WorkbookPath,
    uint? NameCellStyleIndex
);
