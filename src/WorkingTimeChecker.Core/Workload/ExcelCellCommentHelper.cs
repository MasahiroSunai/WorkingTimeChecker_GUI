using System.Globalization;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using SpreadsheetComment = DocumentFormat.OpenXml.Spreadsheet.Comment;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// Excelの従来形式コメント（メモ）を読み書きします。
/// </summary>
internal static class ExcelCellCommentHelper
{
    private static readonly XNamespace Vml = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace Office = "urn:schemas-microsoft-com:office:office";
    private static readonly XNamespace Excel = "urn:schemas-microsoft-com:office:excel";

    /// <summary>
    /// シート内の従来形式コメントをセル参照と本文の対応表として取得します。
    /// </summary>
    public static IReadOnlyDictionary<string, string> ReadComments(WorksheetPart worksheetPart)
    {
        ArgumentNullException.ThrowIfNull(worksheetPart);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var comments = worksheetPart.WorksheetCommentsPart?.Comments?.CommentList;
        if (comments is null) return result;

        foreach (var comment in comments.Elements<SpreadsheetComment>())
        {
            var reference = comment.Reference?.Value;
            if (string.IsNullOrWhiteSpace(reference)) continue;
            result[reference] = comment.CommentText?.InnerText ?? string.Empty;
        }
        return result;
    }

    /// <summary>
    /// 指定範囲内の従来形式コメントを置き換えます。範囲外のコメントとVML図形は保持します。
    /// </summary>
    public static void ReplaceComments(WorksheetPart worksheetPart, uint firstRow, uint lastRow,
        int firstColumn, int lastColumn, IReadOnlyDictionary<string, string> newComments)
    {
        ArgumentNullException.ThrowIfNull(worksheetPart);
        ArgumentNullException.ThrowIfNull(newComments);
        if (firstRow == 0 || lastRow < firstRow || firstColumn < 1 || lastColumn < firstColumn)
            throw new ArgumentOutOfRangeException(nameof(firstRow), "コメント更新範囲が不正です。");

        foreach (var reference in newComments.Keys)
        {
            if (!IsInRange(reference, firstRow, lastRow, firstColumn, lastColumn))
                throw new InvalidDataException($"コメントの転記先が範囲外です: {reference}");
        }

        var commentsPart = worksheetPart.WorksheetCommentsPart;
        var existingComments = commentsPart?.Comments;
        var existingList = existingComments?.CommentList;
        var hasTargetComments = existingList?.Elements<SpreadsheetComment>()
            .Any(item => item.Reference?.Value is { } reference &&
                IsInRange(reference, firstRow, lastRow, firstColumn, lastColumn)) ?? false;
        if (!hasTargetComments && newComments.Count == 0) return;

        // VMLを先に読み、未知の構造や参照不整合があれば更新前に停止します。
        var worksheet = worksheetPart.Worksheet ?? throw new InvalidDataException("Worksheetがありません。");
        var legacyDrawing = worksheet.Elements<LegacyDrawing>().FirstOrDefault();
        VmlDrawingPart? vmlPart = null;
        if (legacyDrawing is not null)
        {
            var relationshipId = legacyDrawing.Id?.Value;
            if (string.IsNullOrWhiteSpace(relationshipId))
                throw new InvalidDataException("既存LegacyDrawingの参照IDがありません。");
            vmlPart = worksheetPart.GetPartById(relationshipId) as VmlDrawingPart
                ?? throw new InvalidDataException("既存LegacyDrawingのVMLパーツが見つかりません。");
        }

        XDocument? vmlDocument = null;
        if (vmlPart is not null)
        {
            using var stream = vmlPart.GetStream(FileMode.Open, FileAccess.Read);
            vmlDocument = XDocument.Load(stream);
        }
        else if (newComments.Count > 0)
        {
            vmlDocument = new XDocument(new XElement("xml"));
        }

        var root = vmlDocument?.Root;
        if (vmlDocument is not null && root is null)
            throw new InvalidDataException("VMLのルート要素がありません。");

        // コメント以外の図形は削除しません。既存のメモ図形はセル座標で対象を限定します。
        var shapesToRemove = new List<XElement>();
        if (root is not null)
        {
            foreach (var shape in root.Descendants(Vml + "shape"))
            {
                var clientData = shape.Element(Excel + "ClientData");
                if (clientData?.Attribute("ObjectType")?.Value != "Note") continue;
                var rowText = clientData.Element(Excel + "Row")?.Value;
                var columnText = clientData.Element(Excel + "Column")?.Value;
                if (!uint.TryParse(rowText, NumberStyles.None, CultureInfo.InvariantCulture, out var row) ||
                    !int.TryParse(columnText, NumberStyles.None, CultureInfo.InvariantCulture, out var column))
                    throw new InvalidDataException("VMLメモ図形のセル位置を読み取れません。");
                if (row + 1 >= firstRow && row + 1 <= lastRow &&
                    column + 1 >= firstColumn && column + 1 <= lastColumn)
                    shapesToRemove.Add(shape);
            }
        }

        if (commentsPart is null) commentsPart = worksheetPart.AddNewPart<WorksheetCommentsPart>();
        var comments = commentsPart.Comments;
        if (comments is null)
        {
            comments = new Comments(new Authors(), new CommentList());
            commentsPart.Comments = comments;
        }
        var authors = comments.Authors ?? comments.PrependChild(new Authors());
        var commentList = comments.CommentList ?? comments.AppendChild(new CommentList());

        foreach (var comment in commentList.Elements<SpreadsheetComment>().ToArray())
        {
            var reference = comment.Reference?.Value;
            if (reference is not null && IsInRange(reference, firstRow, lastRow, firstColumn, lastColumn))
                comment.Remove();
        }

        if (newComments.Count > 0)
        {
            var authorItems = authors.Elements<Author>().ToArray();
            var authorIndex = Array.FindIndex(authorItems,
                author => string.Equals(author.Text, "WorkingTimeChecker", StringComparison.Ordinal));
            if (authorIndex < 0)
            {
                authorIndex = authorItems.Length;
                authors.Append(new Author("WorkingTimeChecker"));
            }
            foreach (var item in newComments.OrderBy(item => ParseCellReference(item.Key).Row)
                         .ThenBy(item => ParseCellReference(item.Key).Column))
            {
                commentList.Append(new SpreadsheetComment
                {
                    Reference = item.Key,
                    AuthorId = checked((uint)authorIndex),
                    CommentText = new CommentText(new Text(item.Value) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve })
                });
            }
        }

        if (root is not null)
        {
            foreach (var shape in shapesToRemove) shape.Remove();
            if (newComments.Count > 0)
            {
                EnsureShapeType(root);
                var usedIds = new HashSet<string>(root.Descendants(Vml + "shape")
                    .Select(shape => shape.Attribute("id")?.Value)
                    .Where(id => !string.IsNullOrWhiteSpace(id))!, StringComparer.Ordinal);
                var nextId = 1025;
                foreach (var item in newComments.OrderBy(item => ParseCellReference(item.Key).Row)
                             .ThenBy(item => ParseCellReference(item.Key).Column))
                {
                    while (usedIds.Contains($"_x0000_s{nextId}")) nextId++;
                    var (row, column) = ParseCellReference(item.Key);
                    root.Add(CreateCommentShape(row, column, $"_x0000_s{nextId}"));
                    usedIds.Add($"_x0000_s{nextId}");
                    nextId++;
                }
            }
        }

        if (vmlPart is null && vmlDocument is not null)
        {
            vmlPart = worksheetPart.AddNewPart<VmlDrawingPart>();
            var drawing = new LegacyDrawing { Id = worksheetPart.GetIdOfPart(vmlPart) };
            var extensionList = worksheet.Elements<ExtensionList>().FirstOrDefault();
            if (extensionList is null) worksheet.Append(drawing);
            else worksheet.InsertBefore(drawing, extensionList);
        }

        comments.Save();
        if (vmlPart is not null && vmlDocument is not null)
        {
            using var stream = vmlPart.GetStream(FileMode.Create, FileAccess.Write);
            vmlDocument.Save(stream);
        }
        worksheet.Save();
    }

    /// <summary>
    /// コメント用のVML図形定義を追加します。
    /// </summary>
    private static void EnsureShapeType(XElement root)
    {
        if (root.Elements(Vml + "shapetype").Any(item => item.Attribute("id")?.Value == "_x0000_t202")) return;
        root.AddFirst(new XElement(Vml + "shapetype",
            new XAttribute("id", "_x0000_t202"),
            new XAttribute("coordsize", "21600,21600"),
            new XAttribute(Office + "spt", "202"),
            new XAttribute("path", "m,l,21600r21600,l21600,xe"),
            new XElement(Vml + "stroke", new XAttribute("joinstyle", "miter")),
            new XElement(Vml + "path", new XAttribute("gradientshapeok", "t"),
                new XAttribute(Office + "connecttype", "rect"))));
    }

    /// <summary>
    /// 指定セルに対応するコメント表示図形を生成します。
    /// </summary>
    private static XElement CreateCommentShape(uint row, int column, string shapeId)
    {
        var rowIndex = checked((int)row - 1);
        var columnIndex = column - 1;
        return new XElement(Vml + "shape",
            new XAttribute("id", shapeId),
            new XAttribute("type", "#_x0000_t202"),
            new XAttribute("style", "position:absolute;margin-left:80pt;margin-top:5pt;width:108pt;height:59pt;z-index:1;visibility:hidden"),
            new XAttribute("fillcolor", "#ffffe1"),
            new XAttribute(Office + "insetmode", "auto"),
            new XElement(Vml + "fill", new XAttribute("color2", "#ffffe1")),
            new XElement(Vml + "shadow", new XAttribute("on", "t"),
                new XAttribute("color", "black"), new XAttribute("obscured", "t")),
            new XElement(Vml + "path", new XAttribute(Office + "connecttype", "none")),
            new XElement(Vml + "textbox", new XAttribute("style", "mso-direction-alt:auto"),
                new XElement("div", new XAttribute("style", "text-align:left"))),
            new XElement(Excel + "ClientData", new XAttribute("ObjectType", "Note"),
                new XElement(Excel + "MoveWithCells"), new XElement(Excel + "SizeWithCells"),
                new XElement(Excel + "Anchor", $"{columnIndex}, 15, {rowIndex}, 2, {columnIndex + 2}, 15, {rowIndex + 4}, 5"),
                new XElement(Excel + "AutoFill", "False"),
                new XElement(Excel + "Row", rowIndex), new XElement(Excel + "Column", columnIndex)));
    }

    /// <summary>
    /// A1形式のセル参照を行番号と列番号へ分解します。
    /// </summary>
    private static (uint Row, int Column) ParseCellReference(string reference)
    {
        var column = 0;
        var index = 0;
        while (index < reference.Length && char.IsAsciiLetter(reference[index]))
        {
            column = checked(column * 26 + char.ToUpperInvariant(reference[index]) - 'A' + 1);
            index++;
        }
        if (column == 0 || !uint.TryParse(reference.Substring(index), NumberStyles.None,
                CultureInfo.InvariantCulture, out var row) || row == 0)
            throw new InvalidDataException($"セル参照が不正です: {reference}");
        return (row, column);
    }

    /// <summary>
    /// 指定セルが対象範囲内か判定します。
    /// </summary>
    private static bool IsInRange(string reference, uint firstRow, uint lastRow, int firstColumn, int lastColumn)
    {
        var (row, column) = ParseCellReference(reference);
        return row >= firstRow && row <= lastRow && column >= firstColumn && column <= lastColumn;
    }
}
