using Mirrly.Models;

namespace Mirrly.Services.Compatibility;

internal sealed class UnavailableSessionManager : ISessionManager
{
    private readonly ISessionManager _adbFallback;
    private readonly ErrorLogService _errorLog;
    private readonly string _unavailableReason;

    public UnavailableSessionManager(
        ISessionManager adbFallback,
        ErrorLogService errorLog,
        string unavailableReason)
    {
        _adbFallback = adbFallback;
        _errorLog = errorLog;
        _unavailableReason = unavailableReason;
    }

    public Task<LaunchOutcome> LaunchProfileAsync(
        string profileId,
        string? serial,
        CancellationToken cancellationToken = default)
    {
        _errorLog.LogError("Session backend unavailable", _unavailableReason);
        return Task.FromResult(new LaunchOutcome(
            false,
            $"Движок трансляции недоступен: {_unavailableReason}",
            ConsoleText: _unavailableReason));
    }

    public Task<MirrlySessionInfo?> GetActiveSessionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<MirrlySessionInfo?>(null);

    public Task<bool> BringActiveSessionToFrontAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<bool> CloseActiveSessionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<OperationOutcome> SetVideoSurfaceAsync(
        MirrlyVideoSurfaceInfo surface,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(false, _unavailableReason));

    public Task<OperationOutcome> ResizeVideoSurfaceAsync(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(false, _unavailableReason));

    public Task<OperationOutcome> CaptureScreenshotAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _adbFallback.CaptureScreenshotAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendBackAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _adbFallback.SendBackAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendHomeAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _adbFallback.SendHomeAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendAppSwitchAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _adbFallback.SendAppSwitchAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendAndroidKeyAsync(
        string? serial,
        int androidKeycode,
        uint metaState = 0,
        CancellationToken cancellationToken = default) =>
        _adbFallback.SendAndroidKeyAsync(serial, androidKeycode, metaState, cancellationToken);

    public Task<OperationOutcome> SendTextAsync(
        string text,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(false, _unavailableReason));

    public Task<OperationOutcome> SendPointerAsync(
        long pointerId,
        MirrlyPointerAction action,
        float normalizedX,
        float normalizedY,
        uint buttons,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(false, _unavailableReason));

    public Task<OperationOutcome> SendScrollAsync(
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(false, _unavailableReason));

    public Task<OperationOutcome> SetDisplayBlankAsync(
        bool blank,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(false, _unavailableReason));
}
