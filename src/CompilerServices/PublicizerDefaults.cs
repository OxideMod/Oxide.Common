using System.Collections.Generic;

namespace Oxide.CompilerServices;

public static class PublicizerDefaults
{
    /// <summary>
    /// Assembly name prefixes that plugin references are never publicized for
    /// </summary>
    public static readonly IReadOnlyList<string> IgnoredAssemblies = new[]
    {
        "0Harmony", "System", "Microsoft", "mscorlib", "Unity", "Mono", "netstandard", "Oxide", "MySql.Data"
    };
}
