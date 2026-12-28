using System.Buffers;
using System.IO.Compression;
using System.Text;

namespace Exceptionless.Core.Extensions;

public static class ByteArrayExtensions
{
    private const int InitialDecompressionBufferSize = 64 * 1024;

    // UTF-32 comes before UTF-16 because the UTF-32 LE byte order mark starts with the UTF-16 LE one.
    private static readonly Encoding[] _byteOrderMarkEncodings = [Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode];

    /// <summary>
    /// Returns whether <see cref="Decompress"/> can read the content coding.
    /// </summary>
    public static bool IsSupportedEncoding(string encoding)
    {
        return encoding.ToLowerInvariant() is "gzip" or "x-gzip" or "deflate" or "identity";
    }

    /// <summary>
    /// Decompresses gzip or deflate data, stopping as soon as the output exceeds <paramref name="maximumBytes"/>.
    /// </summary>
    /// <returns>The decompressed bytes, or <see langword="null"/> when they exceed <paramref name="maximumBytes"/>.</returns>
    public static byte[]? Decompress(this byte[] data, string encoding, long maximumBytes)
    {
        // Content codings are case-insensitive, and x-gzip is an alias of gzip (RFC 9110, section 8.4.1).
        encoding = encoding.ToLowerInvariant();
        if (encoding is "identity")
            return data.Length > maximumBytes ? null : data;

        // A byte array cannot hold more than Array.MaxLength bytes, and a larger limit overflows the buffer growth below.
        maximumBytes = Math.Min(maximumBytes, Array.MaxLength - 1);

        using var inputStream = new MemoryStream(data);
        using Stream decompressionStream = encoding switch
        {
            "gzip" or "x-gzip" => new GZipStream(inputStream, CompressionMode.Decompress),
            "deflate" when HasZlibHeader(data) => new ZLibStream(inputStream, CompressionMode.Decompress),
            "deflate" => new DeflateStream(inputStream, CompressionMode.Decompress),
            _ => throw new InvalidOperationException($"Unsupported encoding type \"{encoding}\".")
        };

        byte[] buffer = ArrayPool<byte>.Shared.Rent(InitialDecompressionBufferSize);
        try
        {
            int length = 0;
            int bytesRead;
            while ((bytesRead = decompressionStream.Read(buffer, length, buffer.Length - length)) > 0)
            {
                length += bytesRead;
                if (length > maximumBytes)
                    return null;

                if (length == buffer.Length)
                {
                    byte[] largerBuffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(buffer.Length * 2L, maximumBytes + 1));
                    buffer.CopyTo(largerBuffer, 0);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = largerBuffer;
                }
            }

            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static byte[] Compress(this byte[] data)
    {
        byte[] compressesData;
        using (var outputStream = new MemoryStream())
        {
            using (var zip = new GZipStream(outputStream, CompressionMode.Compress, true))
            {
                zip.Write(data, 0, data.Length);
            }

            outputStream.Flush();
            compressesData = outputStream.ToArray();
        }

        return compressesData;
    }

    /// <summary>
    /// Returns the encoding of text. A byte order mark overrides <paramref name="charSet"/>, and unknown charsets are read as UTF-8.
    /// </summary>
    public static Encoding DetectEncoding(this byte[] data, string? charSet)
    {
        foreach (var encoding in _byteOrderMarkEncodings)
        {
            if (data.AsSpan().StartsWith(encoding.Preamble))
                return encoding;
        }

        return GetEncoding(charSet);
    }

    private static Encoding GetEncoding(string? charSet)
    {
        // A charset may be a quoted string (RFC 9110, section 8.3.2).
        charSet = charSet?.Trim('"');
        if (String.IsNullOrEmpty(charSet))
            return Encoding.UTF8;

        try
        {
            return Encoding.GetEncoding(charSet);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(charSet) ?? Encoding.UTF8;
        }
    }

    /// <summary>
    /// HTTP defines deflate as zlib data, but some clients send raw deflate. A raw stream cannot start with these bits
    /// unless its first block is stored with non-zero padding, which compressors do not write.
    /// </summary>
    private static bool HasZlibHeader(byte[] data)
    {
        return data.Length >= 2 && (data[0] & 0x0F) == 8 && ((data[0] << 8) | data[1]) % 31 == 0;
    }
}
