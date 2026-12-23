using System.Buffers;
using System.IO.Compression;

namespace Exceptionless.Core.Extensions;

public static class ByteArrayExtensions
{
    private const int InitialDecompressionBufferSize = 64 * 1024;

    /// <summary>
    /// Decompresses gzip or deflate data, stopping as soon as the output exceeds <paramref name="maximumBytes"/>.
    /// </summary>
    /// <returns>The decompressed bytes, or <see langword="null"/> when they exceed <paramref name="maximumBytes"/>.</returns>
    public static byte[]? Decompress(this byte[] data, string encoding, long maximumBytes)
    {
        // A byte array cannot hold more than Array.MaxLength bytes, and a larger limit overflows the buffer growth below.
        maximumBytes = Math.Min(maximumBytes, Array.MaxLength - 1);

        using var inputStream = new MemoryStream(data);
        using Stream decompressionStream = encoding switch
        {
            "gzip" => new GZipStream(inputStream, CompressionMode.Decompress),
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
}
