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
        => Build(
            string.Empty, ContentOf(visibleText), embeddedName,
            compress ? " /Filter /FlateDecode" : string.Empty, compress ? Deflate(embeddedData) : embeddedData, embeddedData.Length);

    /// <summary>A PDF whose embedded file is the given Flate data, e.g. a zip bomb.</summary>
    public static byte[] CreateWithDeflatedEmbeddedFile(string visibleText, string embeddedName, byte[] deflated, long size)
        => Build(string.Empty, ContentOf(visibleText), embeddedName, " /Filter /FlateDecode", deflated, size);

    /// <summary>A PDF whose page content stream is encoded with the given filter.</summary>
    public static byte[] CreateWithEncodedContent(string filter, byte[] encodedContent)
        => Build($"/Filter /{filter}", encodedContent, "anhang.txt", string.Empty, "Anhang"u8.ToArray(), 6);

    /// <summary>
    /// A Factur-X-like PDF whose cross-reference is a Flate-compressed xref stream, as newer producers write it.
    /// <paramref name="deflatedXref"/> replaces the real entries (e.g. with a zip bomb), <paramref name="size"/> the /Size.
    /// </summary>
    public static byte[] CreateWithXrefStream(
        string visibleText, string embeddedName, byte[] embeddedData,
        string type = "/XRef", byte[]? deflatedXref = null, string? size = null)
        => Build(
            string.Empty, ContentOf(visibleText), embeddedName, " /Filter /FlateDecode", Deflate(embeddedData), embeddedData.Length,
            new XrefStreamSpec(type, deflatedXref, size));

    public static byte[] ContentOf(string visibleText) => Encoding.ASCII.GetBytes($"BT /F1 12 Tf 50 700 Td ({visibleText}) Tj ET");

    /// <summary>
    /// <paramref name="size"/> zero bytes, deflated while streaming so that the uncompressed data never sits in memory.
    /// </summary>
    public static byte[] DeflatedZeros(long size)
    {
        var zeros = new byte[1024 * 1024];
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest))
        {
            for (var written = 0L; written < size; written += zeros.Length)
                zlib.Write(zeros, 0, (int)Math.Min(zeros.Length, size - written));
        }

        return output.ToArray();
    }

    private static byte[] Build(
        string contentFilter, byte[] content, string embeddedName, string embeddedFilter, byte[] embeddedStream, long embeddedSize,
        XrefStreamSpec? xrefStream = null)
    {
        var objects = new List<byte[]>
        {
            Ascii($"<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [({embeddedName}) 4 0 R] >> >> /AF [4 0 R] >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R /Resources << /Font << /F1 7 0 R >> >> >>"),
            Ascii($"<< /Type /Filespec /F ({embeddedName}) /UF ({embeddedName}) /EF << /F 5 0 R >> /AFRelationship /Alternative >>"),
            Stream($"/Type /EmbeddedFile /Subtype /text#2Fxml /Params << /Size {embeddedSize} >>{embeddedFilter}", embeddedStream),
            Stream(contentFilter, content),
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
        if (xrefStream is not null)
        {
            WriteXrefStream(output, xrefStream, offsets);
            return output.ToArray();
        }

        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            table.Append($"{offset:D10} 00000 n \n");
        table.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Write(output, table.ToString());
        return output.ToArray();
    }

    private sealed record XrefStreamSpec(string Type, byte[]? DeflatedData, string? Size);

    // Entries with W [1 4 2]: type, offset, generation. The xref stream is the last object and lists itself.
    private static void WriteXrefStream(MemoryStream output, XrefStreamSpec spec, List<long> offsets)
    {
        var xref = output.Position;
        var number = offsets.Count + 1;
        var entries = new MemoryStream();
        entries.Write([0, 0, 0, 0, 0, 0xFF, 0xFF]);
        foreach (var offset in offsets.Append(xref))
            entries.Write([1, (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset, 0, 0]);

        var data = spec.DeflatedData ?? Deflate(entries.ToArray());
        Write(output, $"{number} 0 obj\n");
        output.Write(Stream($"/Type {spec.Type} /Size {spec.Size ?? (number + 1).ToString()} /W [1 4 2] /Root 1 0 R /Filter /FlateDecode", data));
        Write(output, $"\nendobj\nstartxref\n{xref}\n%%EOF\n");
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
