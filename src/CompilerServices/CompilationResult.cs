namespace Oxide.CompilerServices;

public class CompilationResult
{
    public string Name { get; set; } = string.Empty;

    public byte[] Data { get; set; } = [];

    public byte[] Symbols { get; set; } = [];

    public CompilerError[] Errors { get; set; } = [];
}
