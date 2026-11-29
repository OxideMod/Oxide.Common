using System.Security.Cryptography;

namespace Oxide.CompilerServices;

// A null Data means the bytes were already sent on this connection; the compiler
// looks them up in its reference cache by Name and Sha256.
public sealed class CompilerFile
{
    public string Name { get; set; } = string.Empty;

    public byte[]? Data { get; set; }

    public byte[] Sha256 { get; set; } = [];

    public static CompilerFile FromBytes(string name, byte[] data)
    {
        using SHA256 sha = SHA256.Create();
        return new CompilerFile { Name = name, Data = data, Sha256 = sha.ComputeHash(data) };
    }
}
