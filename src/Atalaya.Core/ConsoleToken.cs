using System.Buffers.Text;
using System.Security.Cryptography;

namespace Atalaya.Core;

/// <summary>Token con el que cada equipo se identifica ante la consola central: 32 bytes aleatorios en base64url.</summary>
public static class ConsoleToken
{
    private const int Bytes = 32;
    private const int Length = 43;

    public static string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));

    public static bool IsValid(string token) =>
        token.Length == Length && Base64Url.IsValid(token, out var decoded) && decoded == Bytes;
}
