using System.IO.Compression;
using System.Text;
using Exceptionless.Core.Extensions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Extensions;

public sealed class ByteArrayExtensionsTests : TestWithLoggingBase
{
    private const string Json = """{"message":"Café"}""";

    public ByteArrayExtensionsTests(ITestOutputHelper output) : base(output) { }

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
        byte[] actual = compressed.Decompress(encoding);

        // Assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Decompress_IdentityCoding_ReturnsOriginalBytes()
    {
        // Arrange
        byte[] expected = Encoding.UTF8.GetBytes(Json);

        // Act
        byte[] actual = expected.Decompress("identity");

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
        byte[] actual = compressed.Decompress("deflate");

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
    public void GetString_CharSet_DecodesText(string? charSet, string bodyEncoding)
    {
        // Arrange
        byte[] data = Encoding.GetEncoding(bodyEncoding).GetBytes(Json);

        // Act
        string actual = data.GetString(charSet);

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
    public void GetString_ByteOrderMark_OverridesCharSetAndIsRemoved(string bodyEncoding, string? charSet)
    {
        // Arrange
        var encoding = Encoding.GetEncoding(bodyEncoding);
        byte[] data = [.. encoding.GetPreamble(), .. encoding.GetBytes(Json)];

        // Act
        string actual = data.GetString(charSet);

        // Assert
        Assert.Equal(Json, actual);
    }
}
