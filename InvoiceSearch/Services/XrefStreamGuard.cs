using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace InvoiceSearch.Services;

/// <summary>
/// Limits the entry count a cross-reference stream declares, before PdfPig opens the PDF. Since PdfPig 0.1.16
/// (UglyToad/PdfPig#1386) cross-reference streams are decoded with <see cref="ParsingOptions.FilterProvider"/>, so
/// the <see cref="LimitedFilterProvider"/> also stops a "zip bomb" there. What is still open in 0.1.16:
/// <c>XrefStreamParser.GetObjectNumbers</c> adds one number per entry of <c>/Size</c> or <c>/Index</c> to a
/// <c>List&lt;long&gt;</c> before it looks at the data, so a tiny PDF with a huge <c>/Size</c> allocates gigabytes.
/// UglyToad/PdfPig#1536 (GHSA-97fm-cfmq-6j97) fixes that on master but is not in a release yet; remove this class
/// together with the upgrade to the release that contains it.
/// This check finds the candidates the way PdfPig does (an <c>obj</c> keyword followed by a dictionary with
/// <c>/Type /XRef</c>) and rejects such a declaration.
/// </summary>
internal static class XrefStreamGuard
{
    /// <summary>
    /// Upper limit for the entries one cross-reference stream declares (<c>/Size</c> or the counts in <c>/Index</c>).
    /// PdfPig 0.1.16 still lists all object numbers before it reads the stream, so a huge <c>/Size</c> alone allocates gigabytes.
    /// Real invoices have a few thousand objects.
    /// </summary>
    public const int MaxEntries = 4 * 1024 * 1024;

    private static readonly byte[] s_objKeyword = "obj"u8.ToArray();

    /// <summary>
    /// Throws <see cref="PdfTooLargeException"/> if a cross-reference stream declares more than
    /// <see cref="MaxEntries"/> entries. Objects that are broken in other ways are left to PdfPig, which skips them.
    /// </summary>
    public static void Check(byte[] pdfData)
    {
        var options = new ParsingOptions();
        using var bytes = new MemoryInputBytes(pdfData);

        // Every "obj" operator PdfPig can read is a literal "obj" in the file, so this finds at least its candidates.
        var data = pdfData.AsSpan();
        for (var position = data.IndexOf(s_objKeyword); position >= 0;)
        {
            var afterObj = position + s_objKeyword.Length;
            if (StartsWithDictionary(data[afterObj..]) && TryReadXrefDictionary(bytes, afterObj, options) is { } dictionary
                && CountEntries(dictionary) > MaxEntries)
                throw new PdfTooLargeException($"A cross-reference stream declares more than {MaxEntries} entries.");

            var next = data[(position + 1)..].IndexOf(s_objKeyword);
            position = next < 0 ? -1 : position + 1 + next;
        }
    }

    // The scanner skips whitespace and control characters before a token, like this.
    private static bool StartsWithDictionary(ReadOnlySpan<byte> data)
    {
        var start = 0;
        while (start < data.Length && data[start] is <= (byte)' ' or (>= 127 and <= 159))
            start++;

        return data[start..].StartsWith("<<"u8);
    }

    // Mirrors XrefStreamParser.GetObjectNumbers: the counts in /Index, otherwise /Size.
    private static double CountEntries(DictionaryToken dictionary)
    {
        if (dictionary.TryGet(NameToken.Index, out var index) && index is ArrayToken array)
        {
            double count = 0;
            for (var i = 1; i < array.Data.Count; i += 2)
            {
                if (array.Data[i] is NumericToken n && n.Double > 0)
                    count += n.Double;
            }

            return count;
        }

        return dictionary.TryGet(NameToken.Size, out var size) && size is NumericToken s ? s.Double : 0;
    }

    private static DictionaryToken? TryReadXrefDictionary(MemoryInputBytes bytes, int afterObj, ParsingOptions options)
    {
        try
        {
            // A new scanner each time: after Seek, a used one may still hold the byte it read ahead.
            var scanner = new CoreTokenScanner(bytes, usePdfDocEncoding: true, new StackDepthGuard(options.MaxStackDepth),
                useLenientParsing: options.UseLenientParsing);
            scanner.Seek(afterObj);
            return scanner.TryReadToken<DictionaryToken>(out var dictionary)
                && dictionary.TryGet(NameToken.Type, out NameToken type) && type == NameToken.Xref
                && dictionary.TryGet(NameToken.W, out ArrayToken _)
                ? dictionary
                : null;
        }
        catch (Exception)
        {
            // Not a readable object; PdfPig does not read it either.
            return null;
        }
    }
}