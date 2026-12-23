using System.IO.Compression;
using Exceptionless.Core.Extensions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Extensions;

public sealed class ByteArrayExtensionsTests : TestWithLoggingBase
{
    public ByteArrayExtensionsTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("gzip", 0)]
    [InlineData("gzip", 64 * 1024)]
    [InlineData("gzip", 200_000)]
    [InlineData("deflate", 200_000)]
    public void Decompress_OutputAtLimit_ReturnsOriginalData(string encoding, int length)
    {
        // Arrange
        byte[] data = new byte[length];
        new Random(1).NextBytes(data);
        byte[] compressed = Compress(data, encoding);

        // Act
        byte[]? result = compressed.Decompress(encoding, length);

        // Assert
        Assert.Equal(data, result);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    public void Decompress_OutputOneByteOverLimit_ReturnsNull(string encoding)
    {
        // Arrange
        byte[] compressed = Compress(new byte[200_001], encoding);

        // Act
        byte[]? result = compressed.Decompress(encoding, 200_000);

        // Assert
        Assert.Null(result);
    }

    private static byte[] Compress(byte[] data, string encoding)
    {
        using var output = new MemoryStream();
        using (Stream compression = encoding == "gzip"
            ? new GZipStream(output, CompressionMode.Compress, leaveOpen: true)
            : new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            compression.Write(data);
        }

        return output.ToArray();
    }
}
