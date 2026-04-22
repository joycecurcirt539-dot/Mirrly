using Mirrly.Models;

namespace Mirrly.Services;

public interface ISessionManager
{
    Task<LaunchOutcome> LaunchProfileAsync(
        string profileId,
        string? serial,
        CancellationToken cancellationToken = default);

    Task<MirrlySessionInfo?> GetActiveSessionAsync(CancellationToken cancellationToken = default);

    Task<bool> BringActiveSessionToFrontAsync(CancellationToken cancellationToken = default);

    Task<bool> CloseActiveSessionAsync(CancellationToken cancellationToken = default);

    Task<OperationOutcome> SetVideoSurfaceAsync(
        MirrlyVideoSurfaceInfo surface,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> ResizeVideoSurfaceAsync(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> CaptureScreenshotAsync(
        string? serial,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendBackAsync(
        string? serial,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendHomeAsync(
        string? serial,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendAppSwitchAsync(
        string? serial,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendAndroidKeyAsync(
        string? serial,
        int androidKeycode,
        uint metaState = 0,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendTextAsync(
        string text,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendPointerAsync(
        long pointerId,
        MirrlyPointerAction action,
        float normalizedX,
        float normalizedY,
        uint buttons,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SendScrollAsync(
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta,
        CancellationToken cancellationToken = default);

    Task<OperationOutcome> SetDisplayBlankAsync(
        bool blank,
        CancellationToken cancellationToken = default);
}
