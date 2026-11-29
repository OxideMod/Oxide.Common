using System;

namespace Oxide.CompilerServices;

public sealed class CompilerLaunchOptions
{
    public string CompilerPath { get; set; } = string.Empty;

    public string? WorkingDirectory { get; set; }

    // Folder holding Oxide.References.dll, the folder of the compiler when not set.
    public string? LibraryDirectory { get; set; }

    public string? LogFile { get; set; }

    public string? Verbosity { get; set; }

    public bool RedirectOutput { get; set; }

    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan ExitTimeout { get; set; } = TimeSpan.FromSeconds(10);

    // Called on a pool thread before each compiler start. The argument is true when the last
    // session ended as outdated and the binary has to be verified again. Returns false to refuse the start.
    public Func<bool, bool>? PrepareBinary { get; set; }
}
