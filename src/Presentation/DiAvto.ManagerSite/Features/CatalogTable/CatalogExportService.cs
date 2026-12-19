using System.Globalization;
using System.IO.Compression;
using System.Text;
using DiAvto.Domain;

namespace DiAvto.ManagerSite.Features.CatalogTable;

/// <summary>
/// Выгрузка сводной таблицы в CSV и XLSX без внешних библиотек.
/// </summary>
public static class CatalogExportService
{
    public static readonly string[] Headers =
    [
        "Страна ТМ",
        "Страна Импорта",
        "ТМ",
        "Модель",
        "Тип кузова",
        "Привод",
        "Объем / двс",
        "КОРОБКА ПЕРЕДАЧ",
        "Мощность лс",
        "Возраст",
        "Год",
        "Цена, от",
        "Примечание",
        "Ссылка на модель",
        "Пробег",
        "Старая цена"
    ];

    private static readonly double[] ColumnWidths =
    [
        18, 18, 18, 24, 18, 14, 16, 20, 14, 11, 9, 15, 70, 55, 24, 22
    ];

    public static byte[] BuildCsv(IReadOnlyList<CatalogEntry> entries)
    {
        var builder = new StringBuilder();
        builder.Append(string.Join(';', Headers.Select(EscapeCsv))).Append("\r\n");

        foreach (var entry in entries)
        {
            builder.Append(string.Join(';', ToRow(entry).Select(EscapeCsv))).Append("\r\n");
        }

        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(builder.ToString())).ToArray();
    }

    public static byte[] BuildXlsx(IReadOnlyList<CatalogEntry> entries)
    {
        using var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "[Content_Types].xml", ContentTypes);
            WriteEntry(archive, "_rels/.rels", RootRelationships);
            WriteEntry(archive, "xl/workbook.xml", Workbook);
            WriteEntry(archive, "xl/_rels/workbook.xml.rels", WorkbookRelationships);
            WriteEntry(archive, "xl/styles.xml", Styles);
            WriteEntry(archive, "xl/worksheets/sheet1.xml", BuildSheet(entries));
        }

        return stream.ToArray();
    }

    private static string BuildSheet(IReadOnlyList<CatalogEntry> entries)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        builder.Append("<sheetViews><sheetView workbookViewId=\"0\">");
        builder.Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>");
        builder.Append("</sheetView></sheetViews>");

        builder.Append("<cols>");
        for (var index = 0; index < ColumnWidths.Length; index++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{ColumnWidths[index]}\" customWidth=\"1\"/>");
        }

        builder.Append("</cols><sheetData>");

        builder.Append("<row r=\"1\">");
        for (var index = 0; index < Headers.Length; index++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<c r=\"{CellReference(index, 1)}\" s=\"1\" t=\"inlineStr\"><is><t>")
                .Append(EscapeXml(Headers[index]))
                .Append("</t></is></c>");
        }

        builder.Append("</row>");

        for (var rowIndex = 0; rowIndex < entries.Count; rowIndex++)
        {
            var row = ToRow(entries[rowIndex]);
            var excelRow = rowIndex + 2;
            builder.Append(CultureInfo.InvariantCulture, $"<row r=\"{excelRow}\">");

            for (var column = 0; column < row.Count; column++)
            {
                var cell = Cell(column, excelRow, row[column], entries[rowIndex], column);
                builder.Append(cell);
            }

            builder.Append("</row>");
        }

        builder.Append("</sheetData>");
        builder.Append(CultureInfo.InvariantCulture, $"<autoFilter ref=\"A1:P{entries.Count + 1}\"/>");
        builder.Append("</worksheet>");

        return builder.ToString();
    }

    private static string Cell(int column, int row, string value, CatalogEntry entry, int columnIndex)
    {
        var reference = CellReference(column, row);

        if (columnIndex == 9 && entry.Age is not null)
        {
            return $"<c r=\"{reference}\"><v>{entry.Age.Value}</v></c>";
        }

        if (columnIndex == 10 && entry.Year is not null)
        {
            return $"<c r=\"{reference}\"><v>{entry.Year.Value}</v></c>";
        }

        if (columnIndex == 11 && entry.PriceFrom is not null)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"<c r=\"{reference}\"><v>{decimal.Round(entry.PriceFrom.Value, 0, MidpointRounding.AwayFromZero)}</v></c>");
        }

        return $"<c r=\"{reference}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{EscapeXml(value)}</t></is></c>";
    }

    private static string CellReference(int columnIndex, int row)
    {
        var letter = (char)('A' + columnIndex);
        return $"{letter}{row}";
    }

    private static List<string> ToRow(CatalogEntry entry)
    {
        return
        [
            entry.CountryBrand,
            entry.CountryImport,
            entry.Brand,
            entry.Model,
            entry.BodyType,
            entry.Drive,
            entry.Engine,
            entry.Gearbox,
            entry.Power,
            entry.Age?.ToString(CultureInfo.InvariantCulture) ?? "",
            entry.Year?.ToString(CultureInfo.InvariantCulture) ?? "",
            entry.PriceFrom is null
                ? ""
                : decimal.Round(entry.PriceFrom.Value, 0, MidpointRounding.AwayFromZero)
                    .ToString("0", CultureInfo.InvariantCulture),
            entry.Note ?? "",
            entry.ModelUrl ?? "",
            entry.Mileage,
            entry.OldPrice ?? ""
        ];
    }

    private static string EscapeCsv(string value)
    {
        var normalized = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return normalized.Contains(';') || normalized.Contains('"')
            ? $"\"{normalized.Replace("\"", "\"\"")}\""
            : normalized;
    }

    private static string EscapeXml(string value)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var ch in value ?? "")
        {
            if (ch is < ' ' && ch is not '\t' and not '\n' and not '\r')
            {
                continue;
            }

            builder.Append(ch switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&apos;",
                _ => ch.ToString()
            });
        }

        return builder.ToString();
    }

    private static void WriteEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var entryStream = entry.Open();
        using var writer = new StreamWriter(entryStream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private const string ContentTypes =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
        "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
        "</Types>";

    private const string RootRelationships =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private const string Workbook =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
        "<sheets><sheet name=\"Сводный каталог\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
        "</workbook>";

    private const string WorkbookRelationships =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
        "</Relationships>";

    private const string Styles =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<fonts count=\"2\">" +
        "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "</fonts>" +
        "<fills count=\"3\">" +
        "<fill><patternFill patternType=\"none\"/></fill>" +
        "<fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE8EEF7\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "</fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"2\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";
}
