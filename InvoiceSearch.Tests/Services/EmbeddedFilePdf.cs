using System.IO;
using System.IO.Compression;
using System.Text;

namespace InvoiceSearch.Tests.Services;

/// <summary>
/// Builds a small PDF with one visible text line and one embedded file, like a ZUGFeRD/Factur-X invoice.
/// PdfPig's writer cannot embed files, so the PDF is written by hand.
/// </summary>
internal static class EmbeddedFilePdf
{
    public static byte[] Create(string visibleText, string embeddedName, byte[] embeddedData, bool compress = true)
    {
        var streamData = compress ? Deflate(embeddedData) : embeddedData;
        var filter = compress ? " /Filter /FlateDecode" : string.Empty;
        var content = Encoding.ASCII.GetBytes($"BT /F1 12 Tf 50 700 Td ({visibleText}) Tj ET");

        var objects = new List<byte[]>
        {
            Ascii($"<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [({embeddedName}) 4 0 R] >> >> /AF [4 0 R] >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R /Resources << /Font << /F1 7 0 R >> >> >>"),
            Ascii($"<< /Type /Filespec /F ({embeddedName}) /UF ({embeddedName}) /EF << /F 5 0 R >> /AFRelationship /Alternative >>"),
            Stream($"/Type /EmbeddedFile /Subtype /text#2Fxml /Params << /Size {embeddedData.Length} >>{filter}", streamData),
            Stream(string.Empty, content),
            Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
        };

        using var output = new MemoryStream();
        Write(output, "%PDF-1.7\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Write(output, $"{i + 1} 0 obj\n");
            output.Write(objects[i]);
            Write(output, "\nendobj\n");
        }

        var xref = output.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            table.Append($"{offset:D10} 00000 n \n");
        table.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Write(output, table.ToString());
        return output.ToArray();
    }

    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize))
            zlib.Write(data);
        return output.ToArray();
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Stream(string dictionary, byte[] data)
        => [.. Ascii($"<< {dictionary} /Length {data.Length} >>\nstream\n"), .. data, .. Ascii("\nendstream")];

    private static void Write(Stream output, string text) => output.Write(Encoding.ASCII.GetBytes(text));
}
