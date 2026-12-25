using System.IO.Compression;
using System.Text;
using Slop.Core.Catalog;
using Slop.Core.Common;
using Slop.Core.Files;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Slop.Core.Tests;

[TestClass]
public class FilesTests
{
    [TestMethod]
    public void ReadText_Pdf_ReturnsPages()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText("Hello from page one", 12, new PdfPoint(50, 700), font);

        var pages = DocumentReader.ReadPdf("doc.pdf", builder.Build());

        Assert.AreEqual(new PdfPageText(1, "Hello from page one", false), pages.Single());
    }

    [TestMethod]
    public void ReadText_Word_ReturnsParagraphs()
    {
        var bytes = Zip(("word/document.xml", """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
            <w:p><w:r><w:t>Первый</w:t></w:r><w:r><w:t xml:space="preserve"> абзац</w:t></w:r></w:p><w:p><w:r><w:t>Второй</w:t></w:r></w:p>
            </w:body></w:document>
            """));

        Assert.AreEqual("Первый абзац\nВторой", DocumentReader.ReadText("a.docx", bytes));
    }

    [TestMethod]
    public void ReadText_Excel_KeepsEmptyCells()
    {
        const string Namespace = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        var bytes = Zip(
            ("xl/workbook.xml", $"<workbook {Namespace}><sheets><sheet name=\"Итоги\"/></sheets></workbook>"),
            ("xl/sharedStrings.xml", $"<sst {Namespace}><si><t>Имя</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet {Namespace}><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"C1\"><v>42</v></c></row></sheetData></worksheet>"));

        Assert.AreEqual("[лист «Итоги»]\nИмя\t\t42", DocumentReader.ReadText("a.xlsx", bytes));
    }

    [TestMethod]
    public void ReadText_OldRussianEncoding_IsRecognized()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        Assert.AreEqual("Привет", DocumentReader.ReadText("a.txt", Encoding.GetEncoding(1251).GetBytes("Привет")));
    }

    [TestMethod]
    public void ReadText_BinaryFile_IsRejected()
    {
        Assert.ThrowsExactly<UserException>(() => DocumentReader.ReadText("a.exe", [77, 90, 0, 0, 1]));
    }

    [TestMethod]
    public void Gguf_ReadsParametersAndStopsAtTokenizer()
    {
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("GGUF"u8);
            writer.Write(3u);
            writer.Write(0UL);
            writer.Write(4UL);
            WriteString(writer, "general.architecture");
            writer.Write(8u);
            WriteString(writer, "llama");
            WriteString(writer, "llama.block_count");
            writer.Write(4u);
            writer.Write(32u);
            WriteString(writer, "llama.mask");
            writer.Write(9u);
            writer.Write(7u);
            writer.Write(2UL);
            writer.Write(new byte[] { 1, 0 });
            WriteString(writer, "tokenizer.ggml.tokens");
            writer.Write(9u);
        }

        stream.Position = 0;
        var metadata = GgufReader.ReadMetadata(stream);

        Assert.AreEqual("llama", metadata["general.architecture"]);
        Assert.AreEqual(32.0, metadata["llama.block_count"]);
        CollectionAssert.AreEqual(new[] { 1.0, 0.0 }, (double[])metadata["llama.mask"]);
        Assert.HasCount(3, metadata);
    }

    private static void WriteString(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }
}
