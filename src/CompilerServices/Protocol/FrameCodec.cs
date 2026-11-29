using System;
using System.IO;

namespace Oxide.CompilerServices;

public static class FrameCodec
{
    private const int LengthFieldSize = 4;

    public static void WriteMessage(Stream stream, CompilerMessage message)
    {
        byte[] payload = message.Payload;
        if (payload.Length > CompilerProtocol.MaxFrameLength - CompilerProtocol.HeaderSize)
        {
            throw new ArgumentException("Payload exceeds the maximum frame length", nameof(message));
        }

        int length = CompilerProtocol.HeaderSize + payload.Length;
        byte[] buffer = new byte[LengthFieldSize + length];
        WriteInt32(buffer, 0, length);
        buffer[4] = (byte)CompilerProtocol.Version;
        buffer[5] = (byte)(CompilerProtocol.Version >> 8);
        buffer[6] = (byte)message.Type;
        WriteInt32(buffer, 7, message.Id);
        Buffer.BlockCopy(payload, 0, buffer, LengthFieldSize + CompilerProtocol.HeaderSize, payload.Length);

        stream.Write(buffer, 0, buffer.Length);
        stream.Flush();
    }

    // Returns false only when the stream ends cleanly before a new frame starts.
    public static bool TryReadMessage(Stream stream, out CompilerMessage message)
    {
        message = null!;

        byte[] prefix = new byte[LengthFieldSize + CompilerProtocol.HeaderSize];
        int first = ReadFully(stream, prefix, 0, LengthFieldSize);
        if (first == 0)
        {
            return false;
        }

        if (first < LengthFieldSize)
        {
            throw new InvalidDataException("Stream ended inside a frame length field");
        }

        int length = ReadInt32(prefix, 0);
        if (length < CompilerProtocol.HeaderSize)
        {
            throw new InvalidDataException($"Invalid frame length {length}, minimum is {CompilerProtocol.HeaderSize}");
        }

        if (ReadFully(stream, prefix, LengthFieldSize, CompilerProtocol.HeaderSize) < CompilerProtocol.HeaderSize)
        {
            throw new InvalidDataException("Stream ended inside a frame header");
        }

        ushort version = (ushort)(prefix[4] | (prefix[5] << 8));
        if (version != CompilerProtocol.Version)
        {
            throw new ProtocolVersionMismatchException(CompilerProtocol.Version, version);
        }

        if (length > CompilerProtocol.MaxFrameLength)
        {
            throw new InvalidDataException($"Frame length {length} exceeds the maximum of {CompilerProtocol.MaxFrameLength}");
        }

        byte[] payload = new byte[length - CompilerProtocol.HeaderSize];
        if (ReadFully(stream, payload, 0, payload.Length) < payload.Length)
        {
            throw new InvalidDataException("Stream ended inside a frame payload");
        }

        message = new CompilerMessage { Id = ReadInt32(prefix, 7), Type = (MessageType)prefix[6], Payload = payload };
        return true;
    }

    private static int ReadFully(Stream stream, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = stream.Read(buffer, offset + total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static int ReadInt32(byte[] buffer, int offset)
    {
        return buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24);
    }
}
