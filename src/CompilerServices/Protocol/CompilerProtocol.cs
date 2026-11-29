namespace Oxide.CompilerServices;

// Frame layout (little-endian): [int32 length][uint16 version][byte type][int32 id][payload].
// length counts every byte after itself.
public static class CompilerProtocol
{
    // Any other version is rejected, there is no backward compatibility.
    public const ushort Version = 1;

    public const int MaxFrameLength = 1024 * 1024 * 1024;

    // version (2) + type (1) + id (4)
    public const int HeaderSize = 7;
}
