using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Oxide.CompilerServices;

// Strings: bool present, then BinaryWriter string. Byte arrays: int32 length (-1 = null) then bytes.
// Arrays: int32 count then items. Enums: int32.
public static class PayloadSerializer
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    public static byte[] Write(CompilerData data)
    {
        if (data == null)
        {
            throw new ArgumentNullException(nameof(data));
        }

        using MemoryStream stream = new MemoryStream();
        using (BinaryWriter writer = new BinaryWriter(stream, Utf8, true))
        {
            WriteFiles(writer, data.SourceFiles);
            WriteFiles(writer, data.ReferenceFiles);
            writer.Write((int)data.Version);
            writer.Write(data.Debug);
            WriteStrings(writer, data.Preprocessor);
        }

        return stream.ToArray();
    }

    public static CompilerData ReadCompilerData(byte[] payload)
    {
        return Read(payload, ReadCompilerDataFields);
    }

    private static CompilerData ReadCompilerDataFields(BinaryReader reader)
    {
        return new CompilerData
        {
            SourceFiles = ReadFiles(reader),
            ReferenceFiles = ReadFiles(reader),
            Version = (CompilerLanguageVersion)reader.ReadInt32(),
            Debug = reader.ReadBoolean(),
            Preprocessor = ReadStrings(reader)
        };
    }

    public static byte[] Write(CompilationResult result)
    {
        if (result == null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        using MemoryStream stream = new MemoryStream();
        using (BinaryWriter writer = new BinaryWriter(stream, Utf8, true))
        {
            WriteString(writer, result.Name);
            WriteBytes(writer, result.Data);
            WriteBytes(writer, result.Symbols);
            WriteErrorItems(writer, result.Errors ?? Array.Empty<CompilerError>());
        }

        return stream.ToArray();
    }

    public static CompilationResult ReadCompilationResult(byte[] payload)
    {
        return Read(payload, ReadCompilationResultFields);
    }

    private static CompilationResult ReadCompilationResultFields(BinaryReader reader)
    {
        return new CompilationResult
        {
            Name = ReadString(reader) ?? string.Empty,
            Data = ReadBytes(reader) ?? Array.Empty<byte>(),
            Symbols = ReadBytes(reader) ?? Array.Empty<byte>(),
            Errors = ReadErrorItems(reader)
        };
    }

    public static byte[] Write(IReadOnlyList<CompilerError> errors)
    {
        if (errors == null)
        {
            throw new ArgumentNullException(nameof(errors));
        }

        using MemoryStream stream = new MemoryStream();
        using (BinaryWriter writer = new BinaryWriter(stream, Utf8, true))
        {
            WriteErrorItems(writer, errors);
        }

        return stream.ToArray();
    }

    public static CompilerError[] ReadErrors(byte[] payload)
    {
        return Read(payload, ReadErrorItems);
    }

    private static void WriteErrorItems(BinaryWriter writer, IReadOnlyList<CompilerError> errors)
    {
        writer.Write(errors.Count);
        for (int i = 0; i < errors.Count; i++)
        {
            CompilerError error = errors[i];
            WriteString(writer, error.Message);
            WriteString(writer, error.File);
            writer.Write(error.Line);
            writer.Write(error.Position);
        }
    }

    private static CompilerError[] ReadErrorItems(BinaryReader reader)
    {
        CompilerError[] errors = new CompilerError[ReadCount(reader)];
        for (int i = 0; i < errors.Length; i++)
        {
            errors[i] = new CompilerError
            {
                Message = ReadString(reader) ?? string.Empty,
                File = ReadString(reader) ?? string.Empty,
                Line = reader.ReadInt32(),
                Position = reader.ReadInt32()
            };
        }

        return errors;
    }

    private static T Read<T>(byte[] payload, Func<BinaryReader, T> read)
    {
        if (payload == null)
        {
            throw new ArgumentNullException(nameof(payload));
        }

        try
        {
            using MemoryStream stream = new MemoryStream(payload, false);
            using BinaryReader reader = new BinaryReader(stream, Utf8);
            return read(reader);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Payload is truncated", ex);
        }
        catch (Exception ex) when (ex is FormatException || ex is IOException || ex is ArgumentException)
        {
            throw new InvalidDataException("Payload is malformed", ex);
        }
    }

    private static void WriteString(BinaryWriter writer, string? value)
    {
        writer.Write(value != null);
        if (value != null)
        {
            writer.Write(value);
        }
    }

    private static string? ReadString(BinaryReader reader)
    {
        if (!reader.ReadBoolean())
        {
            return null;
        }

        // Same layout as BinaryWriter.Write(string): 7-bit encoded byte length, then UTF-8 bytes.
        // Decoded manually so the length can be validated before anything is allocated.
        long length = 0;
        int shift = 0;
        while (true)
        {
            if (shift == 35)
            {
                throw new InvalidDataException("Payload has a malformed string length");
            }

            byte b = reader.ReadByte();
            length |= (long)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0)
            {
                break;
            }
        }

        if (length > int.MaxValue || length > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("Payload is truncated or has an invalid string length");
        }

        if (length == 0)
        {
            return string.Empty;
        }

        byte[] bytes = reader.ReadBytes((int)length);
        if (bytes.Length != length)
        {
            throw new InvalidDataException("Payload is truncated");
        }

        return Utf8.GetString(bytes);
    }

    private static void WriteBytes(BinaryWriter writer, byte[]? value)
    {
        if (value == null)
        {
            writer.Write(-1);
            return;
        }

        writer.Write(value.Length);
        writer.Write(value);
    }

    private static byte[]? ReadBytes(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length == -1)
        {
            return null;
        }

        if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("Payload is truncated or has an invalid byte array length");
        }

        byte[] data = reader.ReadBytes(length);
        if (data.Length != length)
        {
            throw new InvalidDataException("Payload is truncated");
        }

        return data;
    }

    // Each item takes at least one byte, so a count above the remaining bytes is corrupt; this avoids huge allocations.
    private static int ReadCount(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("Payload is truncated or has an invalid array count");
        }

        return count;
    }

    private static void WriteStrings(BinaryWriter writer, string[]? values)
    {
        if (values == null)
        {
            values = Array.Empty<string>();
        }

        writer.Write(values.Length);
        foreach (string value in values)
        {
            WriteString(writer, value);
        }
    }

    private static string[] ReadStrings(BinaryReader reader)
    {
        string[] values = new string[ReadCount(reader)];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = ReadString(reader) ?? string.Empty;
        }

        return values;
    }

    private static void WriteFiles(BinaryWriter writer, CompilerFile[]? files)
    {
        if (files == null)
        {
            files = Array.Empty<CompilerFile>();
        }

        writer.Write(files.Length);
        foreach (CompilerFile file in files)
        {
            WriteString(writer, file.Name);
            WriteBytes(writer, file.Data);
            WriteBytes(writer, file.Sha256);
        }
    }

    private static CompilerFile[] ReadFiles(BinaryReader reader)
    {
        CompilerFile[] files = new CompilerFile[ReadCount(reader)];
        for (int i = 0; i < files.Length; i++)
        {
            files[i] = new CompilerFile
            {
                Name = ReadString(reader) ?? string.Empty,
                Data = ReadBytes(reader),
                Sha256 = ReadBytes(reader) ?? Array.Empty<byte>()
            };
        }

        return files;
    }
}
