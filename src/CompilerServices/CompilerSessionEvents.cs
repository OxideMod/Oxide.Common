using System;

namespace Oxide.CompilerServices;

public enum CompilerSessionEndReason
{
    Stopped,
    StartFailed,
    Crashed,
    CorruptFrame,
    Outdated
}

public sealed class CompilerSessionStarted
{
    public int ProcessId { get; }

    public string CompilerVersion { get; }

    public TimeSpan StartupTime { get; }

    public CompilerSessionStarted(int processId, string compilerVersion, TimeSpan startupTime)
    {
        ProcessId = processId;
        CompilerVersion = compilerVersion;
        StartupTime = startupTime;
    }
}

public sealed class CompilerSessionEnded
{
    public CompilerSessionEndReason Reason { get; }

    public int? ExitCode { get; }

    public Exception? Exception { get; }

    public string Message { get; }

    public CompilerSessionEnded(CompilerSessionEndReason reason, int? exitCode, string message, Exception? exception)
    {
        Reason = reason;
        ExitCode = exitCode;
        Message = message;
        Exception = exception;
    }
}

public sealed class CompilerUnavailableException : Exception
{
    public CompilerSessionEndReason Reason { get; }

    public CompilerUnavailableException(CompilerSessionEndReason reason, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
    }
}

// The compiler rejected one job, the session is still usable.
public sealed class CompilerJobException : Exception
{
    public CompilerJobException(string message) : base(message)
    {
    }
}
