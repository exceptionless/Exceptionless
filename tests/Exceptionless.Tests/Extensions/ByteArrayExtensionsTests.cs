using System.IO.Compression;
using Exceptionless.Core.Extensions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Extensions;

public sealed class ByteArrayExtensionsTests : TestWithLoggingBase
{
    public ByteArrayExtensionsTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(64 * 1024, 64 * 1024)]
    [InlineData(200_000, 200_000)]
    [InlineData(200_000, Int64.MaxValue)]
    public void Decompress_OutputWithinLimit_ReturnsOriginalData(int length, long maximumBytes)
    {
        // Arrange
        byte[] data = new byte[length];
        new Random(1).NextBytes(data);
        byte[] compressed = data.Compress();

        // Act
        byte[]? result = compressed.Decompress("gzip", maximumBytes);

        // Assert
        Assert.Equal(data, result);
    }

    [Fact]
    public void Decompress_DeflateData_ReturnsOriginalData()
    {
        // Arrange
        byte[] data = "deflate"u8.ToArray();
        using var output = new MemoryStream();
        using (var deflateStream = new DeflateStream(output, CompressionMode.Compress))
            deflateStream.Write(data);

        // Act
        byte[]? result = output.ToArray().Decompress("deflate", data.Length);

        // Assert
        Assert.Equal(data, result);
    }

    [Fact]
    public void Decompress_OutputOneByteOverLimit_ReturnsNull()
    {
        // Arrange
        byte[] compressed = new byte[200_001].Compress();

        // Act
        byte[]? result = compressed.Decompress("gzip", 200_000);

        // Assert
        Assert.Null(result);
    }
}
