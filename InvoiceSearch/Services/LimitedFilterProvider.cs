using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace InvoiceSearch.Services;

/// <summary>
/// Wraps PdfPig's decompressing filters so that their output for one document stays below
/// <c>maxDecodedBytes</c> in total. PdfPig decodes every stream completely into memory, so a small, highly
/// compressed stream ("zip bomb") could otherwise exhaust the memory. Use one instance per opened document.
/// </summary>
internal sealed class LimitedFilterProvider(long maxDecodedBytes) : IFilterProvider
{
    // Worst-case expansion of the filters that are bounded instead of measured: a run-length pair (2 bytes)
    // yields 128 bytes; an LZW code (at least 9 bits) yields one table entry, which cannot exceed 4096 bytes.
    private const long RunLengthMaxRatio = 64;
    private const long LzwMaxRatio = 4096 * 8 / 9;

    private long _decodedBytes;

    public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary)
        => Wrap(DefaultFilterProvider.Instance.GetFilters(dictionary));

    public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names)
        => Wrap(DefaultFilterProvider.Instance.GetNamedFilters(names));

    public IReadOnlyList<IFilter> GetAllFilters()
        => Wrap(DefaultFilterProvider.Instance.GetAllFilters());

    // Only the filters that can expand a lot are wrapped; PdfPig checks the type of the others (e.g. CCITT for image masks).
    // The ASCII filters expand at most 4:1, and image codecs are not decoded for text extraction.
    private IReadOnlyList<IFilter> Wrap(IReadOnlyList<IFilter> filters)
        => [.. filters.Select(f => f is FlateFilter or RunLengthFilter or LzwFilter ? new LimitedFilter(f, this) : f)];

    private void CheckBeforeDecode(IFilter filter, Memory<byte> input)
    {
        var remaining = maxDecodedBytes - _decodedBytes;
        var expected = filter switch
        {
            FlateFilter => MeasureFlate(input, remaining),
            RunLengthFilter => input.Length * RunLengthMaxRatio,
            _ => input.Length * LzwMaxRatio
        };

        if (expected > remaining)
            throw TooLarge();
    }

    private void Add(int decodedLength)
    {
        _decodedBytes += decodedLength;
        if (_decodedBytes > maxDecodedBytes)
            throw TooLarge();
    }

    private PdfTooLargeException TooLarge()
        => new($"The PDF streams decode to more than {maxDecodedBytes} bytes.");

    /// <summary>
    /// Inflates the stream exactly like <see cref="FlateFilter"/> (skip the two zlib header bytes, raw deflate
    /// after that) without keeping the output, and stops as soon as more than <paramref name="limit"/> bytes came out.
    /// Broken data ends the count; <see cref="FlateFilter"/> then returns the input unchanged.
    /// </summary>
    private static long MeasureFlate(Memory<byte> input, long limit)
    {
        if (input.Length <= 2)
            return 0;

        var segment = MemoryMarshal.TryGetArray<byte>(input, out var array) ? array : new ArraySegment<byte>(input.ToArray());
        using var compressed = new MemoryStream(segment.Array!, segment.Offset + 2, segment.Count - 2, writable: false);
        using var inflater = new DeflateStream(compressed, CompressionMode.Decompress);

        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long total = 0;
            int read;
            while (total <= limit && (read = inflater.Read(buffer)) > 0)
                total += read;
            return total;
        }
        catch (InvalidDataException)
        {
            return 0;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private sealed class LimitedFilter(IFilter inner, LimitedFilterProvider owner) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            owner.CheckBeforeDecode(inner, input);
            var output = inner.Decode(input, streamDictionary, filterProvider, filterIndex);
            owner.Add(output.Length);
            return output;
        }
    }
}

/// <summary>Thrown when a PDF would need more memory than its limits allow, e.g. a "zip bomb".</summary>
internal sealed class PdfTooLargeException(string message) : Exception(message);
