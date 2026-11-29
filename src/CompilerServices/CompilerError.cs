namespace Oxide.CompilerServices;

public class CompilerError
{
    public string Message { get; set; } = string.Empty;

    public string File { get; set; } = string.Empty;

    public int Line { get; set; }

    public int Position { get; set; }
}
