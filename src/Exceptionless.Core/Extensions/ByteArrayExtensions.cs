using System.Buffers;
using System.IO.Compression;

namespace Exceptionless.Core.Extensions;

public static class ByteArrayExtensions
{
    public static byte[] Decompress(this byte[] data, string encoding)
    {
        byte[] decompressedData;
        using (var outputStream = new MemoryStream())
        {
            using (var inputStream = new MemoryStream(data))
            {
                if (encoding == "gzip")
                    using (var zip = new GZipStream(inputStream, CompressionMode.Decompress))
                    {
                        zip.CopyTo(outputStream);
                    }
                else if (encoding == "deflate")
                    using (var zip = new DeflateStream(inputStream, CompressionMode.Decompress))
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

    internal static PooledBuffer DecompressPooled(this byte[] data, string encoding, long maxUncompressedSize)
    {
        if (encoding is not ("gzip" or "deflate"))
            throw new InvalidOperationException($"Unsupported encoding type \"{encoding}\".");

        int maxBytesToRead = maxUncompressedSize >= Array.MaxLength ? Array.MaxLength : Math.Max(1, (int)maxUncompressedSize + 1);
        int initialSize = (int)Math.Min(Math.Max((long)data.Length * 4, 4096L), Math.Min(maxBytesToRead, 256 * 1024));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(initialSize);
        int totalRead = 0;

        try
        {
            using var inputStream = new MemoryStream(data, writable: false);
            using Stream zip = encoding == "gzip"
                ? new GZipStream(inputStream, CompressionMode.Decompress)
                : new DeflateStream(inputStream, CompressionMode.Decompress);

            while (true)
            {
                if (totalRead == buffer.Length)
                {
                    if (totalRead >= maxBytesToRead)
                        return new PooledBuffer(buffer, totalRead, exceededLimit: true);

                    int nextSize = (int)Math.Min((long)buffer.Length * 2, maxBytesToRead);
                    if (nextSize <= buffer.Length)
                        nextSize = maxBytesToRead;

                    byte[] nextBuffer = ArrayPool<byte>.Shared.Rent(nextSize);
                    Buffer.BlockCopy(buffer, 0, nextBuffer, 0, totalRead);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = nextBuffer;
                }

                int maxChunk = Math.Min(buffer.Length - totalRead, maxBytesToRead - totalRead);
                int bytesRead = zip.Read(buffer, totalRead, maxChunk);
                if (bytesRead == 0)
                    break;

                totalRead += bytesRead;
                if (totalRead > maxUncompressedSize)
                    return new PooledBuffer(buffer, totalRead, exceededLimit: true);
            }

            return new PooledBuffer(buffer, totalRead, exceededLimit: false);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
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

internal readonly struct PooledBuffer(byte[]? buffer, int length, bool exceededLimit = false) : IDisposable
{
    public int Length { get; } = length;
    public bool ExceededLimit { get; } = exceededLimit;
    public ReadOnlySpan<byte> Span => buffer is null ? ReadOnlySpan<byte>.Empty : buffer.AsSpan(0, Length);
    public ReadOnlyMemory<byte> Memory => buffer is null ? ReadOnlyMemory<byte>.Empty : buffer.AsMemory(0, Length);

    public void Dispose()
    {
        if (buffer is not null)
            ArrayPool<byte>.Shared.Return(buffer);
    }
}
