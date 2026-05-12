using System.Security.Cryptography;

namespace EncurtadorApi;

public static class CodeGenerator
{
    // Stay conservative on the alphabet — the Scala simulation regex is tighter
    // than INSTRUCOES.md's hinted [a-zA-Z0-9_-], so we drop `_` and `-` to make
    // sure every generated code matches both interpretations.
    private static ReadOnlySpan<byte> Alphabet =>
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789"u8;

    public static string New(int length)
    {
        Span<byte> randomBytes = stackalloc byte[length];
        Span<char> chars = stackalloc char[length];

        RandomNumberGenerator.Fill(randomBytes);
        for (var i = 0; i < length; i++)
            chars[i] = (char)Alphabet[randomBytes[i] % Alphabet.Length];

        return new string(chars);
    }
}
