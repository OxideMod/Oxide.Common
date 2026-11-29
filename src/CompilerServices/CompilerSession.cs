using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Oxide.CompilerServices;

internal sealed class CompilerSession
{
    private readonly CompilerLaunchOptions _options;
    private readonly Action<CompilerSession, CompilerSessionEnded> _onEnded;
    private readonly object _lock = new object();
    private readonly object _sendLock = new object();
    private readonly Dictionary<int, TaskCompletionSource<CompilationResult>> _pending =
        new Dictionary<int, TaskCompletionSource<CompilationResult>>();
    private readonly HashSet<string> _sentReferences = new HashSet<string>(StringComparer.Ordinal);
    private readonly TaskCompletionSource<bool> _ready =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _ended =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private Process? _process;
    private MessageConnection? _connection;
    private int _nextId;
    private bool _ending;
    private bool _reachedReady;
    private bool _stopRequested;
    private Exception? _startError;
    private ConnectionCloseReason? _closeReason;
    private Exception? _closeError;

    public int ProcessId { get; private set; }

    public string CompilerVersion { get; private set; } = string.Empty;

    public CompilerSession(CompilerLaunchOptions options, Action<CompilerSession, CompilerSessionEnded> onEnded)
    {
        _options = options;
        _onEnded = onEnded;
    }

    public void Start()
    {
        string pipeName = "Oxide.Compiler." + Guid.NewGuid();
        MessageConnection connection = MessageConnection.CreateServer(pipeName, OnReceived, OnClosed);

        Process process = new Process();
        process.StartInfo.FileName = _options.CompilerPath;
        process.StartInfo.Arguments = BuildArguments(pipeName);
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardOutput = _options.RedirectOutput;
        process.StartInfo.RedirectStandardError = _options.RedirectOutput;
        if (_options.WorkingDirectory != null)
        {
            process.StartInfo.WorkingDirectory = _options.WorkingDirectory;
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => BeginEnd();

        lock (_lock)
        {
            _connection = connection;
        }

        try
        {
            process.Start();
        }
        catch (Exception exception)
        {
            process.Dispose();
            lock (_lock)
            {
                _startError = exception;
            }

            BeginEnd();
            throw new CompilerUnavailableException(CompilerSessionEndReason.StartFailed,
                "The compiler could not be started: " + exception.Message, exception);
        }

        // End disposes the process once the session knows about it, so it is only used before that
        ProcessId = process.Id;

        if (_options.RedirectOutput)
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        bool stoppedWhileStarting;
        lock (_lock)
        {
            _process = process;
            stoppedWhileStarting = _ending;
        }

        // The session ended before it knew about the process, so nothing else will stop it
        if (stoppedWhileStarting)
        {
            Kill(process);
            process.Dispose();
            _ready.Task.GetAwaiter().GetResult();
        }

        using (CancellationTokenSource startTimeout = new CancellationTokenSource())
        {
            startTimeout.Token.Register(OnStartTimeout);
            startTimeout.CancelAfter(_options.StartTimeout);

            try
            {
                connection.WaitForConnection(startTimeout.Token);
            }
            catch (OperationCanceledException)
            {
                BeginEnd();
            }

            _ready.Task.GetAwaiter().GetResult();
        }
    }

    public Task<CompilationResult> Compile(CompilerData data, CancellationToken token)
    {
        TaskCompletionSource<CompilationResult> completion =
            new TaskCompletionSource<CompilationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;

        // References are marked as sent and written under one lock, so their bytes always arrive before a later
        // compilation refers to them by hash. The reader thread must never take this lock or a full pipe deadlocks
        lock (_sendLock)
        {
            MessageConnection? connection;
            lock (_lock)
            {
                if (_ending || _connection == null)
                {
                    throw new CompilerUnavailableException(CompilerSessionEndReason.Stopped, "The compiler is not running");
                }

                connection = _connection;
                id = _nextId++;
                _pending.Add(id, completion);
            }

            CompilerMessage message = new CompilerMessage
            {
                Id = id,
                Type = MessageType.Data,
                Payload = PayloadSerializer.Write(WithSentReferences(data))
            };

            try
            {
                connection.Send(message);
            }
            catch (Exception exception)
            {
                lock (_lock)
                {
                    _pending.Remove(id);
                }

                BeginEnd();
                throw new CompilerUnavailableException(CompilerSessionEndReason.Crashed,
                    "Failed to send the compilation to the compiler: " + exception.Message, exception);
            }
        }

        if (token.CanBeCanceled)
        {
            CancellationTokenRegistration registration = token.Register(() => Abandon(id, completion));
            completion.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        }

        return completion.Task;
    }

    public Task Stop()
    {
        lock (_lock)
        {
            _stopRequested = true;
        }

        BeginEnd();
        return _ended.Task;
    }

    private void Abandon(int id, TaskCompletionSource<CompilationResult> completion)
    {
        lock (_lock)
        {
            _pending.Remove(id);
        }

        completion.TrySetCanceled();
    }

    private CompilerData WithSentReferences(CompilerData data)
    {
        CompilerFile[] references = new CompilerFile[data.ReferenceFiles.Length];
        for (int i = 0; i < references.Length; i++)
        {
            CompilerFile file = data.ReferenceFiles[i];
            bool first = _sentReferences.Add(file.Name.ToUpperInvariant() + "|" + BitConverter.ToString(file.Sha256));
            references[i] = first ? file : new CompilerFile { Name = file.Name, Sha256 = file.Sha256, Data = null };
        }

        return new CompilerData
        {
            SourceFiles = data.SourceFiles,
            ReferenceFiles = references,
            Version = data.Version,
            Debug = data.Debug,
            Preprocessor = data.Preprocessor
        };
    }

    private void OnReceived(CompilerMessage message)
    {
        if (message.Type == MessageType.Ready)
        {
            CompilerVersion = Encoding.UTF8.GetString(message.Payload);

            lock (_lock)
            {
                _reachedReady = true;
            }

            _ready.TrySetResult(true);
            return;
        }

        if (message.Type != MessageType.Data && message.Type != MessageType.Error)
        {
            return;
        }

        TaskCompletionSource<CompilationResult> completion;
        lock (_lock)
        {
            if (!_pending.TryGetValue(message.Id, out completion))
            {
                return;
            }

            _pending.Remove(message.Id);
        }

        try
        {
            if (message.Type == MessageType.Data)
            {
                completion.TrySetResult(PayloadSerializer.ReadCompilationResult(message.Payload));
                return;
            }

            CompilerError[] errors = PayloadSerializer.ReadErrors(message.Payload);
            string error = "Unknown error occurred in compiler";
            if (errors.Length > 0 && !string.IsNullOrEmpty(errors[0].Message))
            {
                error = errors[0].Message;
            }

            completion.TrySetException(new CompilerJobException(error));
        }
        catch (InvalidDataException exception)
        {
            completion.TrySetException(new CompilerJobException("Compiler returned an invalid reply: " + exception.Message));
        }
    }

    private void OnClosed(ConnectionCloseReason reason, Exception? exception)
    {
        lock (_lock)
        {
            _closeReason = reason;
            _closeError = exception;
        }

        BeginEnd();
    }

    private void OnStartTimeout()
    {
        lock (_lock)
        {
            if (_reachedReady || _ending)
            {
                return;
            }

            _startError = new TimeoutException("The compiler did not report ready in time");
        }

        BeginEnd();
    }

    private void BeginEnd()
    {
        lock (_lock)
        {
            if (_ending)
            {
                return;
            }

            _ending = true;
        }

        ThreadPool.QueueUserWorkItem(_ => End());
    }

    private void End()
    {
        MessageConnection? connection;
        Process? process;
        lock (_lock)
        {
            connection = _connection;
            process = _process;
        }

        // Closing the pipe is what tells the compiler to shut down
        connection?.Dispose();

        int? exitCode = null;
        if (process != null)
        {
            exitCode = WaitForExit(process);
            process.Dispose();
        }

        CompilerSessionEndReason reason;
        Exception? error;
        List<TaskCompletionSource<CompilationResult>> pending;
        lock (_lock)
        {
            reason = Classify(exitCode);
            error = _startError ?? _closeError;
            pending = new List<TaskCompletionSource<CompilationResult>>(_pending.Values);
            _pending.Clear();
        }

        string message = Describe(reason, exitCode, _startError);
        CompilerUnavailableException unavailable = new CompilerUnavailableException(reason, message, error);

        _ready.TrySetException(unavailable);
        for (int i = 0; i < pending.Count; i++)
        {
            pending[i].TrySetException(unavailable);
        }

        _onEnded(this, new CompilerSessionEnded(reason, exitCode, message, error));
        _ended.TrySetResult(true);
    }

    private int? WaitForExit(Process process)
    {
        try
        {
            if (!process.WaitForExit((int)_options.ExitTimeout.TotalMilliseconds))
            {
                Kill(process);
                process.WaitForExit(5000);
            }

            return process.ExitCode;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
#if NET
            process.Kill(true);
#else
            process.Kill();
#endif
        }
        catch (Exception)
        {
        }
    }

    private CompilerSessionEndReason Classify(int? exitCode)
    {
        if (_stopRequested)
        {
            return CompilerSessionEndReason.Stopped;
        }

        if (exitCode == (int)CompilerExitCode.ProtocolMismatch || _closeReason == ConnectionCloseReason.ProtocolMismatch)
        {
            return CompilerSessionEndReason.Outdated;
        }

        // The first frame of a compiler from before this protocol doesn't parse
        if (!_reachedReady && _closeReason == ConnectionCloseReason.CorruptFrame)
        {
            return CompilerSessionEndReason.Outdated;
        }

        if (_startError != null || !_reachedReady)
        {
            return CompilerSessionEndReason.StartFailed;
        }

        if (exitCode == (int)CompilerExitCode.CorruptFrame || _closeReason == ConnectionCloseReason.CorruptFrame)
        {
            return CompilerSessionEndReason.CorruptFrame;
        }

        return CompilerSessionEndReason.Crashed;
    }

    private static string Describe(CompilerSessionEndReason reason, int? exitCode, Exception? startError)
    {
        string code = exitCode == null ? "unknown" : exitCode.Value.ToString();
        return reason switch
        {
            CompilerSessionEndReason.Stopped => "The compiler was stopped",
            CompilerSessionEndReason.StartFailed => startError != null
                ? "The compiler could not be started: " + startError.Message
                : "The compiler exited before it was ready (exit code " + code + ")",
            CompilerSessionEndReason.Outdated => "The compiler speaks another protocol version (exit code " + code + ")",
            CompilerSessionEndReason.CorruptFrame => "The compiler connection was corrupted (exit code " + code + ")",
            _ => "The compiler was closed unexpectedly (exit code " + code + ")"
        };
    }

    private string BuildArguments(string pipeName)
    {
        StringBuilder arguments = new StringBuilder();
        arguments.Append(CompilerSwitches.Parent + " " + Process.GetCurrentProcess().Id + " ");
        arguments.Append(CompilerSwitches.Pipe + " " + pipeName);

        if (!string.IsNullOrEmpty(_options.LibraryDirectory))
        {
            arguments.Append(" " + CompilerSwitches.Libraries + " \"" + _options.LibraryDirectory!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "\"");
        }

        if (!string.IsNullOrEmpty(_options.LogFile))
        {
            arguments.Append(" " + CompilerSwitches.LogFile + " \"" + _options.LogFile + "\"");
        }

        if (!string.IsNullOrEmpty(_options.Verbosity))
        {
            arguments.Append(" " + CompilerSwitches.Verbosity + " " + _options.Verbosity);
        }

        return arguments.ToString();
    }
}
