using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;

namespace Oxide.CompilerServices;

public enum ConnectionCloseReason
{
    EndOfStream,
    ProtocolMismatch,
    CorruptFrame,
    Error,
    Disposed
}

// Both handlers are only called from the reader thread: onReceived for each message in order, then onClosed once.
public sealed class MessageConnection : IDisposable
{
    // Only the user running the host may connect. The option doesn't exist on .NET Framework.
#if NET || NETSTANDARD2_1
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
#else
    private const PipeOptions Options = PipeOptions.Asynchronous;
#endif

    private readonly PipeStream _stream;
    private readonly Action<CompilerMessage> _onReceived;
    private readonly Action<ConnectionCloseReason, Exception?> _onClosed;
    private readonly object _writeLock = new object();
    private volatile bool _disposed;
    private volatile Exception? _sendError;

    private MessageConnection(PipeStream stream, Action<CompilerMessage> onReceived,
        Action<ConnectionCloseReason, Exception?> onClosed)
    {
        _stream = stream;
        _onReceived = onReceived;
        _onClosed = onClosed;
    }

    public static MessageConnection CreateServer(string pipeName, Action<CompilerMessage> onReceived,
        Action<ConnectionCloseReason, Exception?> onClosed)
    {
        NamedPipeServerStream stream = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, Options);

        return new MessageConnection(stream, onReceived, onClosed);
    }

    public static MessageConnection Connect(string pipeName, int timeoutMilliseconds,
        Action<CompilerMessage> onReceived, Action<ConnectionCloseReason, Exception?> onClosed)
    {
        NamedPipeClientStream stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, Options);

        try
        {
            stream.Connect(timeoutMilliseconds);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        MessageConnection connection = new MessageConnection(stream, onReceived, onClosed);
        connection.StartReading();
        return connection;
    }

    // Cancelling disposes the pipe, the token alone doesn't abort the wait on every runtime.
    public void WaitForConnection(CancellationToken token)
    {
        NamedPipeServerStream server = (NamedPipeServerStream)_stream;
        using (token.Register(Dispose))
        {
            try
            {
                server.WaitForConnectionAsync(token).GetAwaiter().GetResult();
            }
            catch (Exception) when (token.IsCancellationRequested || _disposed)
            {
                throw new OperationCanceledException("The compiler did not connect");
            }
        }

        StartReading();
    }

    public void Send(CompilerMessage message)
    {
        lock (_writeLock)
        {
            try
            {
                FrameCodec.WriteMessage(_stream, message);
            }
            catch (Exception exception)
            {
                // Part of a frame may be on the wire, the connection can't be used any more
                _sendError = exception;
                _stream.Dispose();
                throw;
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _stream.Dispose();
    }

    private void StartReading()
    {
        Thread thread = new Thread(Read);
        thread.IsBackground = true;
        thread.Name = "Oxide.Compiler connection";
        thread.Start();
    }

    private void Read()
    {
        ConnectionCloseReason reason;
        Exception? error = null;

        try
        {
            while (FrameCodec.TryReadMessage(_stream, out CompilerMessage message))
            {
                _onReceived(message);
            }

            reason = ConnectionCloseReason.EndOfStream;
        }
        catch (ProtocolVersionMismatchException exception)
        {
            reason = ConnectionCloseReason.ProtocolMismatch;
            error = exception;
        }
        catch (InvalidDataException exception)
        {
            reason = ConnectionCloseReason.CorruptFrame;
            error = exception;
        }
        catch (Exception exception)
        {
            reason = ConnectionCloseReason.Error;
            error = exception;
        }

        bool closedByPeer = reason == ConnectionCloseReason.ProtocolMismatch ||
                            reason == ConnectionCloseReason.CorruptFrame;

        if (!closedByPeer)
        {
            if (_sendError != null)
            {
                reason = ConnectionCloseReason.Error;
                error = _sendError;
            }
            else if (_disposed)
            {
                reason = ConnectionCloseReason.Disposed;
                error = null;
            }
        }

        _stream.Dispose();
        _onClosed(reason, error);
    }
}
