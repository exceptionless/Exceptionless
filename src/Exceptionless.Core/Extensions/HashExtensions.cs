using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Exceptionless.Core.Extensions;

public static class HashExtensions
{
    /// <summary>Compute hash on input string</summary>
    /// <param name="input">The string to compute hash on.</param>
    /// <param name="algorithm"> </param>
    /// <returns>The hash as a hexadecimal String.</returns>
    public static string ComputeHash(this string input, HashAlgorithm algorithm)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);

        byte[] data = algorithm.ComputeHash(Encoding.Unicode.GetBytes(input));

        return Convert.ToHexStringLower(data);
    }

    /// <summary>Compute SHA1 hash on input string</summary>
    /// <param name="input">The string to compute hash on.</param>
    /// <returns>The hash as a hexadecimal String.</returns>
    public static string ToSHA1(this string input)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);
        return ComputeSha1(input.AsSpan());
    }

    /// <summary>Compute SHA1 hash on a collection of input string</summary>
    /// <param name="inputs">The collection of strings to compute hash on.</param>
    /// <returns>The hash as a hexadecimal String.</returns>
    public static string ToSHA1(this IEnumerable<string?> inputs)
    {
        Span<char> stackBuffer = stackalloc char[256];
        int offset = 0;
        StringBuilder? overflowBuilder = null;

        foreach (string? input in inputs)
        {
            if (String.IsNullOrEmpty(input))
                continue;

            if (overflowBuilder is not null)
            {
                overflowBuilder.Append(input);
                continue;
            }

            if (offset + input.Length <= stackBuffer.Length)
            {
                input.AsSpan().CopyTo(stackBuffer.Slice(offset));
                offset += input.Length;
            }
            else
            {
                overflowBuilder = new StringBuilder(offset + input.Length + 64);
                overflowBuilder.Append(stackBuffer.Slice(0, offset));
                overflowBuilder.Append(input);
            }
        }

        if (overflowBuilder is not null)
            return overflowBuilder.ToString().ToSHA1();

        if (offset == 0)
            ArgumentException.ThrowIfNullOrEmpty(String.Empty, nameof(inputs));

        return ComputeSha1(stackBuffer.Slice(0, offset));
    }

    /// <summary>Compute SHA256 hash on input string</summary>
    /// <param name="input">The string to compute hash on.</param>
    /// <returns>The hash as a hexadecimal String.</returns>
    public static string ToSHA256(this string input)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        ReadOnlySpan<byte> bytes = BitConverter.IsLittleEndian
            ? MemoryMarshal.AsBytes(input.AsSpan())
            : Encoding.Unicode.GetBytes(input);

        SHA256.HashData(bytes, hash);
        return Convert.ToHexStringLower(hash);
    }

    private static string ComputeSha1(ReadOnlySpan<char> input)
    {
        Span<byte> hash = stackalloc byte[SHA1.HashSizeInBytes];
        ReadOnlySpan<byte> bytes = BitConverter.IsLittleEndian
            ? MemoryMarshal.AsBytes(input)
            : Encoding.Unicode.GetBytes(input.ToString());

        SHA1.HashData(bytes, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// Converts a byte array to Hexadecimal.
    /// </summary>
    /// <param name="bytes">The bytes to convert.</param>
    /// <returns>Hexadecimal string of the byte array.</returns>
    public static string ToHex(this IEnumerable<byte> bytes)
    {
        if (bytes is byte[] byteArray)
            return Convert.ToHexStringLower(byteArray);

        var sb = new StringBuilder();
        foreach (byte b in bytes)
            sb.Append(b.ToString("x2"));
        return sb.ToString();
    }
}
