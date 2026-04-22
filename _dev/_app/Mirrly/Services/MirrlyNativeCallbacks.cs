namespace Mirrly.Services;

internal sealed class MirrlyNativeCallbacks
{
    public Action<MirrlyNativeLogLevel, string>? OnLog { get; init; }

    public Action<string>? OnClipboard { get; init; }

    public Action<string>? OnSessionEvent { get; init; }
}

internal enum MirrlyNativeLogLevel
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warn = 3,
    Error = 4,
}
