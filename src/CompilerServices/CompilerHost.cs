using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Oxide.CompilerServices;

public sealed class CompilerHost : IDisposable
{
    private readonly CompilerLaunchOptions _options;
    private readonly object _lock = new object();
    private CompilerSession? _session;
    private Task<CompilerSession>? _start;
    private bool _verifyBinary;
    private bool _disposed;
    private int _pendingCompilations;

    public event Action<CompilerSessionStarted>? SessionStarted;

    public event Action<CompilerSessionEnded>? SessionEnded;

    public int PendingCompilations => _pendingCompilations;

    public CompilerHost(CompilerLaunchOptions options)
    {
        _options = options;
    }

    public Task StartAsync()
    {
        return GetSession();
    }

    public async Task<CompilationResult> CompileAsync(CompilerData data, CancellationToken token)
    {
        Interlocked.Increment(ref _pendingCompilations);
        try
        {
            CompilerSession session = await GetSession().ConfigureAwait(false);
            return await session.Compile(data, token).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _pendingCompilations);
        }
    }

    public Task StopAsync()
    {
        CompilerSession? session;
        lock (_lock)
        {
            session = _session;
            _session = null;
            _start = null;
        }

        return session?.Stop() ?? Task.FromResult(true);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        StopAsync();
    }

    private Task<CompilerSession> GetSession()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(CompilerHost));
            }

            if (_start == null)
            {
                _start = Task.Run(new Func<CompilerSession>(StartSession));
            }

            return _start;
        }
    }

    private CompilerSession StartSession()
    {
        bool verifyBinary;
        lock (_lock)
        {
            verifyBinary = _verifyBinary;
        }

        if (_options.PrepareBinary != null && !_options.PrepareBinary(verifyBinary))
        {
            ClearStart(null);
            throw new CompilerUnavailableException(CompilerSessionEndReason.StartFailed,
                "The compiler binary is not available");
        }

        CompilerSession session = new CompilerSession(_options, OnSessionEnded);
        lock (_lock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(CompilerHost));
            }

            _session = session;
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        session.Start();

        lock (_lock)
        {
            _verifyBinary = false;
        }

        SessionStarted?.Invoke(new CompilerSessionStarted(session.ProcessId, session.CompilerVersion, stopwatch.Elapsed));
        return session;
    }

    private void OnSessionEnded(CompilerSession session, CompilerSessionEnded ended)
    {
        if (ended.Reason == CompilerSessionEndReason.Outdated)
        {
            lock (_lock)
            {
                _verifyBinary = true;
            }
        }

        ClearStart(session);
        SessionEnded?.Invoke(ended);
    }

    // A null session clears a start that failed before it had one.
    private void ClearStart(CompilerSession? session)
    {
        lock (_lock)
        {
            if (_session == session)
            {
                _session = null;
                _start = null;
            }
        }
    }
}
