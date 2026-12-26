using System.IO.Compression;
using System.Text;

namespace Exceptionless.Core.Extensions;

public static class ByteArrayExtensions
{
    // UTF-32 comes before UTF-16 because the UTF-32 LE byte order mark starts with the UTF-16 LE one.
    private static readonly Encoding[] _byteOrderMarkEncodings = [Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode];

    public static byte[] Decompress(this byte[] data, string encoding)
    {
        // Content codings are case-insensitive, and x-gzip is an alias of gzip (RFC 9110, section 8.4.1).
        encoding = encoding.ToLowerInvariant();
        if (encoding is "identity")
            return data;

        byte[] decompressedData;
        using (var outputStream = new MemoryStream())
        {
            using (var inputStream = new MemoryStream(data))
            {
                if (encoding is "gzip" or "x-gzip")
                    using (var zip = new GZipStream(inputStream, CompressionMode.Decompress))
                    {
                        zip.CopyTo(outputStream);
                    }
                else if (encoding is "deflate")
                    using (Stream zip = HasZlibHeader(data) ? new ZLibStream(inputStream, CompressionMode.Decompress) : new DeflateStream(inputStream, CompressionMode.Decompress))
                    {
                        zip.CopyTo(outputStream);
                    }
                else
                    throw new InvalidOperationException($"Unsupported encoding type \"{encoding}\".");
            }

            decompressedData = outputStream.ToArray();
        }

        return decompressedData;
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
    /// Decodes text. A byte order mark overrides <paramref name="charSet"/> and is removed. Unknown charsets are read as UTF-8.
    /// </summary>
    public static string GetString(this byte[] data, string? charSet)
    {
        foreach (var encoding in _byteOrderMarkEncodings)
        {
            if (data.AsSpan().StartsWith(encoding.Preamble))
                return encoding.GetString(data.AsSpan(encoding.Preamble.Length));
        }

        return GetEncoding(charSet).GetString(data);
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
