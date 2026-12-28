using System.IO.Compression;
using System.Text;
using Exceptionless.Core.Extensions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Extensions;

public sealed class ByteArrayExtensionsTests : TestWithLoggingBase
{
    /* language=json */
    private const string Json = """{"message":"Café"}""";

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
    public void Decompress_IdentityOverLimit_ReturnsNull()
    {
        // Arrange
        byte[] data = [1, 2, 3];

        // Act
        byte[]? result = data.Decompress("identity", 2);

        // Assert
        Assert.Null(result);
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

    [Theory]
    [InlineData("gzip")]
    [InlineData("GZIP")]
    [InlineData("x-gzip")]
    public void Decompress_GzipCoding_ReturnsOriginalBytes(string encoding)
    {
        // Arrange
        byte[] expected = Encoding.UTF8.GetBytes(Json);
        byte[] compressed = expected.Compress();

        // Act
        byte[]? actual = compressed.Decompress(encoding, expected.Length);

        // Assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Decompress_IdentityCoding_ReturnsOriginalBytes()
    {
        // Arrange
        byte[] expected = Encoding.UTF8.GetBytes(Json);

        // Act
        byte[]? actual = expected.Decompress("identity", expected.Length);

        // Assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(true, CompressionLevel.NoCompression)]
    [InlineData(true, CompressionLevel.Fastest)]
    [InlineData(true, CompressionLevel.Optimal)]
    [InlineData(true, CompressionLevel.SmallestSize)]
    [InlineData(false, CompressionLevel.NoCompression)]
    [InlineData(false, CompressionLevel.Fastest)]
    [InlineData(false, CompressionLevel.Optimal)]
    [InlineData(false, CompressionLevel.SmallestSize)]
    public void Decompress_ZlibOrRawDeflate_ReturnsOriginalBytes(bool useZlib, CompressionLevel level)
    {
        // Arrange
        byte[] expected = Encoding.UTF8.GetBytes(Json);
        using var output = new MemoryStream();
        using (Stream compressor = useZlib ? new ZLibStream(output, level, true) : new DeflateStream(output, level, true))
            compressor.Write(expected);

        byte[] compressed = output.ToArray();

        // Act
        byte[]? actual = compressed.Decompress("deflate", expected.Length);

        // Assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null, "utf-8")]
    [InlineData("utf-8", "utf-8")]
    [InlineData("\"utf-8\"", "utf-8")]
    [InlineData("\"utf-16\"", "utf-16")]
    [InlineData("iso-8859-1", "iso-8859-1")]
    [InlineData("windows-1252", "iso-8859-1")] // Both encode é as 0xE9.
    [InlineData("utf8", "utf-8")]
    [InlineData("utf-7", "utf-8")]
    [InlineData("unknown", "utf-8")]
    public void DetectEncoding_CharSet_DecodesText(string? charSet, string bodyEncoding)
    {
        // Arrange
        byte[] data = Encoding.GetEncoding(bodyEncoding).GetBytes(Json);

        // Act
        string actual = data.DetectEncoding(charSet).GetString(data);

        // Assert
        Assert.Equal(Json, actual);
    }

    [Theory]
    [InlineData("utf-8", null)]
    [InlineData("utf-8", "utf-8")]
    [InlineData("utf-8", "iso-8859-1")]
    [InlineData("utf-16", null)]
    [InlineData("utf-16", "utf-16")]
    [InlineData("utf-16BE", "utf-16")]
    [InlineData("utf-32", "utf-32")]
    public void DetectEncoding_ByteOrderMark_OverridesCharSet(string bodyEncoding, string? charSet)
    {
        // Arrange
        var expected = Encoding.GetEncoding(bodyEncoding);
        byte[] data = [.. expected.GetPreamble(), .. expected.GetBytes(Json)];

        // Act
        var actual = data.DetectEncoding(charSet);

        // Assert
        Assert.Equal(expected.CodePage, actual.CodePage);
    }
}
