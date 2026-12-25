using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Slop.Core.Agent;
using Slop.Core.Common;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Slop.Core.Files;

/// <param name="HasPictures">A page with pictures and almost no text is probably a scan.</param>
internal sealed record PdfPageText(int Number, string Text, bool HasPictures);

/// <summary>Turns a document into text the model can read.</summary>
public static class DocumentReader
{
    private const int MaxTextLength = 5_000_000;
    private const long MaxXmlBytes = 200 * Bytes.Mebibyte;

    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public static string ReadText(string fileName, byte[] bytes)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        string text;
        try
        {
            text = extension switch
            {
                ".docx" => ReadWord(bytes),
                ".xlsx" or ".xlsm" => ReadExcel(bytes),
                ".pptx" => ReadPowerPoint(bytes),
                _ => TextFile.Decode(bytes).Text,
            };
        }
        catch (InvalidDataException)
        {
            throw new UserException($"«{fileName}»: формат не поддерживается. Подходят текст, код, PDF, DOCX, XLSX, PPTX, изображения, аудио и видео.");
        }
        catch (Exception exception) when (exception is not UserException)
        {
            throw Damaged(fileName);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new UserException($"«{fileName}»: файл пустой.");
        }

        return text.Length <= MaxTextLength
            ? text
            : throw new UserException($"«{fileName}»: в файле больше 5 млн символов, это не поместится ни в одну модель.");
    }

    internal static IReadOnlyList<PdfPageText> ReadPdf(string fileName, byte[] bytes)
    {
        try
        {
            using var document = PdfDocument.Open(bytes);
            return document.GetPages()
                .Select(page => new PdfPageText(page.Number, ContentOrderTextExtractor.GetText(page).Trim(), page.GetImages().Any()))
                .ToArray();
        }
        catch (Exception exception) when (exception is not UserException)
        {
            throw Damaged(fileName);
        }
    }

    private static UserException Damaged(string fileName) => new($"«{fileName}»: файл повреждён или защищён паролем.");

    private static string ReadWord(byte[] bytes)
    {
        using var archive = OpenArchive(bytes);
        var body = ReadXml(archive, "word/document.xml");
        var paragraphs = body.Descendants(Word + "p").Select(paragraph => string.Concat(paragraph.Descendants().Select(ReadRun)));
        return string.Join('\n', paragraphs).Trim();
    }

    private static string ReadRun(XElement element)
    {
        if (element.Name == Word + "t")
        {
            return element.Value;
        }

        if (element.Name == Word + "tab")
        {
            return "\t";
        }

        return element.Name == Word + "br" ? "\n" : "";
    }

    private static string ReadExcel(byte[] bytes)
    {
        using var archive = OpenArchive(bytes);
        var sharedStrings = archive.GetEntry("xl/sharedStrings.xml") == null
            ? []
            : ReadXml(archive, "xl/sharedStrings.xml")
                .Descendants(Sheet + "si")
                .Select(item => string.Concat(item.Descendants(Sheet + "t").Select(text => text.Value)))
                .ToArray();
        var names = ReadXml(archive, "xl/workbook.xml")
            .Descendants(Sheet + "sheet")
            .Select(sheet => sheet.Attribute("name")?.Value ?? "")
            .ToArray();

        var builder = new StringBuilder();
        for (var index = 0; index < names.Length; index++)
        {
            var path = $"xl/worksheets/sheet{index + 1}.xml";
            if (archive.GetEntry(path) == null)
            {
                continue;
            }

            builder.Append($"[лист «{names[index]}»]\n");
            foreach (var row in ReadXml(archive, path).Descendants(Sheet + "row"))
            {
                builder.AppendJoin('\t', ReadCells(row, sharedStrings)).Append('\n');
            }

            builder.Append('\n');
        }

        return builder.ToString().Trim();
    }

    private static IEnumerable<string> ReadCells(XElement row, string[] sharedStrings)
    {
        var nextColumn = 1;
        foreach (var cell in row.Elements(Sheet + "c"))
        {
            // Empty cells are left out of the file, so the gap is restored from the cell address.
            var column = ColumnNumber(cell.Attribute("r")?.Value ?? "");
            while (nextColumn < column)
            {
                yield return "";
                nextColumn++;
            }

            yield return ReadCell(cell, sharedStrings);
            nextColumn++;
        }
    }

    private static string ReadCell(XElement cell, string[] sharedStrings)
    {
        var value = cell.Element(Sheet + "v")?.Value ?? "";
        var type = cell.Attribute("t")?.Value ?? "";
        if (type == "s" && int.TryParse(value, out var index) && index < sharedStrings.Length)
        {
            return sharedStrings[index];
        }

        return type == "inlineStr" ? string.Concat(cell.Descendants(Sheet + "t").Select(text => text.Value)) : value;
    }

    private static int ColumnNumber(string address) =>
        address.TakeWhile(char.IsAsciiLetterUpper).Aggregate(0, (number, letter) => (number * 26) + letter - 'A' + 1);

    private static string ReadPowerPoint(byte[] bytes)
    {
        using var archive = OpenArchive(bytes);
        var builder = new StringBuilder();
        var number = 1;
        while (archive.GetEntry($"ppt/slides/slide{number}.xml") != null)
        {
            var paragraphs = ReadXml(archive, $"ppt/slides/slide{number}.xml")
                .Descendants(Drawing + "p")
                .Select(paragraph => string.Concat(paragraph.Descendants(Drawing + "t").Select(text => text.Value)))
                .Where(text => text.Length > 0);
            builder.Append($"[слайд {number}]\n").AppendJoin('\n', paragraphs).Append("\n\n");
            number++;
        }

        return builder.ToString().Trim();
    }

    private static ZipArchive OpenArchive(byte[] bytes) => new(new MemoryStream(bytes), ZipArchiveMode.Read);

    private static XDocument ReadXml(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path) ?? throw new InvalidDataException($"No {path} in the document.");
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlBytes,
        };
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader);
    }
}
