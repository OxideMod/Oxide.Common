using System;

namespace Oxide.CompilerServices;

public sealed class ProtocolVersionMismatchException : Exception
{
    public ushort Expected { get; }

    public ushort Actual { get; }

    public ProtocolVersionMismatchException(ushort expected, ushort actual)
        : base($"Compiler protocol v{actual}, expected v{expected} — compiler binary out of date")
    {
        Expected = expected;
        Actual = actual;
    }
}
