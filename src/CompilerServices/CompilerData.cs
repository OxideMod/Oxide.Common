namespace Oxide.CompilerServices;

public sealed class CompilerData
{
    public CompilerFile[] SourceFiles { get; set; } = [];

    public CompilerFile[] ReferenceFiles { get; set; } = [];

    public CompilerLanguageVersion Version { get; set; } = CompilerLanguageVersion.V14;

    public bool Debug { get; set; }

    public string[] Preprocessor { get; set; } = [];
}
