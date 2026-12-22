using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace InvoiceSearch.Services;

/// <summary>
/// Checks the cross-reference streams of a PDF before PdfPig opens it. PdfPig 0.1.14 decodes them with its fixed
/// default filters (<c>XrefStreamParser</c>), so the <see cref="LimitedFilterProvider"/> passed in the parsing
/// options never sees them. This check finds every candidate the way PdfPig does (an <c>obj</c> keyword followed by
/// a dictionary with <c>/Type /XRef</c>), cuts out the stream data with PdfPig's tolerant rules and decodes it
/// through the limited filters; a bomb throws here instead of filling the memory inside PdfPig.
/// </summary>
internal static class XrefStreamGuard
{
    /// <summary>
    /// Upper limit for the entries one cross-reference stream declares (<c>/Size</c> or the counts in <c>/Index</c>).
    /// PdfPig lists all object numbers before it reads the stream, so a huge <c>/Size</c> alone allocates gigabytes.
    /// Real invoices have a few thousand objects.
    /// </summary>
    public const int MaxEntries = 4 * 1024 * 1024;

    private static readonly byte[] s_objKeyword = "obj"u8.ToArray();

    /// <summary>
    /// Throws <see cref="PdfTooLargeException"/> if a cross-reference stream decodes to more than
    /// <paramref name="filterProvider"/> allows or declares more than <see cref="MaxEntries"/> entries.
    /// Streams that are broken in other ways are left to PdfPig, which skips them.
    /// </summary>
    public static void Check(byte[] pdfData, LimitedFilterProvider filterProvider)
    {
        var options = new ParsingOptions();
        using var bytes = new MemoryInputBytes(pdfData);

        // Every "obj" operator PdfPig can read is a literal "obj" in the file, so this finds at least its candidates.
        var data = pdfData.AsSpan();
        for (var position = data.IndexOf(s_objKeyword); position >= 0;)
        {
            var afterObj = position + s_objKeyword.Length;
            if (StartsWithDictionary(data[afterObj..]) && TryReadXrefStream(bytes, afterObj, options) is { } stream)
                CheckStream(stream, filterProvider);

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

    private static void CheckStream(StreamToken stream, LimitedFilterProvider filterProvider)
    {
        if (CountEntries(stream.StreamDictionary) > MaxEntries)
            throw new PdfTooLargeException($"A cross-reference stream declares more than {MaxEntries} entries.");

        try
        {
            stream.Decode(filterProvider);
        }
        catch (Exception ex) when (ex is not PdfTooLargeException)
        {
            // PdfPig catches these as well and ignores the stream.
        }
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

    private static StreamToken? TryReadXrefStream(MemoryInputBytes bytes, int afterObj, ParsingOptions options)
    {
        try
        {
            // A new scanner each time: after Seek, a used one may still hold the byte it read ahead.
            var scanner = new CoreTokenScanner(bytes, usePdfDocEncoding: true, new StackDepthGuard(options.MaxStackDepth),
                useLenientParsing: options.UseLenientParsing);
            scanner.Seek(afterObj);
            if (!scanner.TryReadToken<DictionaryToken>(out var dictionary)
                || !dictionary.TryGet(NameToken.Type, out NameToken type) || type != NameToken.Xref
                || !dictionary.TryGet(NameToken.W, out ArrayToken _))
                return null;

            var (from, to) = ReadStreamTolerant(bytes);
            if (to is not { } end || end - from <= 0)
                return null;

            var streamData = new byte[end - from];
            bytes.Seek(from);
            return bytes.Read(streamData) == streamData.Length ? new StreamToken(dictionary, streamData) : null;
        }
        catch (Exception)
        {
            // Not a readable object; PdfPig does not decode it either.
            return null;
        }
    }

    /// <summary>
    /// The stream data exactly as PdfPig's <c>XrefStreamParser.ReadStreamTolerant</c> finds it: the <c>/Length</c>
    /// is ignored, the data runs from the whitespace after <c>stream</c> to <c>endstream</c> or <c>endobj</c>.
    /// </summary>
    private static (long From, long? To) ReadStreamTolerant(MemoryInputBytes bytes)
    {
        Span<byte> window = stackalloc byte[10];
        var from = bytes.CurrentOffset;

        while (bytes.CurrentByte == '>' && bytes.MoveNext())
        {
        }

        var atStart = IsStreamWhitespace(bytes.CurrentByte);
        do
        {
            window[1..].CopyTo(window);
            if (IsStreamWhitespace(bytes.CurrentByte))
            {
                window[^1] = (byte)' ';
                if (atStart)
                    from = bytes.CurrentOffset;
            }
            else
            {
                window[^1] = bytes.CurrentByte;
                atStart = false;
            }

            if (window.EndsWith("endstream "u8))
                return (from, bytes.CurrentOffset - "endstream ".Length);

            if (window.EndsWith("stream "u8))
            {
                from = bytes.CurrentOffset;
                atStart = true;
            }
            else if (window.EndsWith("endobj "u8))
            {
                return (from, bytes.CurrentOffset - "endobj ".Length);
            }
        }
        while (bytes.MoveNext());

        return (from, null);
    }

    private static bool IsStreamWhitespace(byte b) => b is (byte)' ' or (byte)'\r' or (byte)'\n';
}
