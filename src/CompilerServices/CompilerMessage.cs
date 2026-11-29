namespace Oxide.CompilerServices;

public class CompilerMessage
{
    public int Id { get; set; }

    public MessageType Type { get; set; }

    public byte[] Payload { get; set; } = [];
}
