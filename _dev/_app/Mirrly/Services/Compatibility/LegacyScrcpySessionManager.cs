using System.Security.Cryptography;
using System.Text;
using Mirrly.Models;
using Mirrly.Services;

namespace Mirrly.Services.Compatibility;

public sealed class LegacyScrcpySessionManager : ISessionManager
{
    private readonly ScrcpyWorkspaceService _workspaceService;

    public LegacyScrcpySessionManager(ScrcpyWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService;
    }

    public Task<LaunchOutcome> LaunchProfileAsync(
        string profileId,
        string? serial,
        CancellationToken cancellationToken = default)
    {
        var normalizedProfileId = NormalizeProfileId(profileId);
        return normalizedProfileId switch
        {
            "standard" => _workspaceService.LaunchStandardAsync(serial, cancellationToken),
            "max-quality" => _workspaceService.LaunchMaxQualityAsync(serial, cancellationToken),
            "hidden" => _workspaceService.LaunchHiddenAsync(serial, cancellationToken),
            "low-latency" => _workspaceService.LaunchLowLatencyAsync(serial, cancellationToken),
            "wifi" => _workspaceService.LaunchStandardAsync(serial, cancellationToken),
            _ => Task.FromResult(new LaunchOutcome(
                false,
                $"Профиль '{profileId}' пока не поддерживается режимом совместимости.")),
        };
    }

    public async Task<MirrlySessionInfo?> GetActiveSessionAsync(CancellationToken cancellationToken = default)
    {
        var legacySession = await _workspaceService.GetLegacySessionProcessStateAsync(cancellationToken);
        if (legacySession is null)
        {
            return null;
        }

        return new MirrlySessionInfo
        {
            SessionId = ComputeSessionId(legacySession),
            Serial = legacySession.Serial,
            DeviceStableIdentity = legacySession.Serial,
            ProfileId = NormalizeProfileId(legacySession.Profile),
            ProfileLabel = legacySession.ProfileLabel,
            State = MirrlySessionState.Running,
            StartedAt = legacySession.StartedAt,
            LastSeenAt = legacySession.LastSeenAt,
            DisplayInfo = new DeviceDisplayInfo
            {
                Width = legacySession.DisplayWidth,
                Height = legacySession.DisplayHeight,
                DensityDpi = legacySession.DensityDpi,
                Xdpi = legacySession.Xdpi,
                Ydpi = legacySession.Ydpi,
            },
            SupportsEmbeddedVideoSurface = false,
            SupportsNativeInputPlane = false,
        };
    }

    public Task<bool> BringActiveSessionToFrontAsync(CancellationToken cancellationToken = default) =>
        _workspaceService.BringLegacySessionToFrontAsync(cancellationToken);

    public Task<bool> CloseActiveSessionAsync(CancellationToken cancellationToken = default) =>
        _workspaceService.CloseLegacySessionAsync(cancellationToken);

    public Task<OperationOutcome> SetVideoSurfaceAsync(
        MirrlyVideoSurfaceInfo surface,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(
            false,
            "Режим совместимости не поддерживает Mirrly-owned video surface."));

    public Task<OperationOutcome> ResizeVideoSurfaceAsync(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(
            false,
            "Режим совместимости не поддерживает resize native surface."));

    public Task<OperationOutcome> CaptureScreenshotAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _workspaceService.CaptureScreenshotAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendBackAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SendBackAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendHomeAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SendHomeAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendAppSwitchAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SendAppSwitchAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendAndroidKeyAsync(
        string? serial,
        int androidKeycode,
        uint metaState = 0,
        CancellationToken cancellationToken = default) =>
        androidKeycode switch
        {
            3 => _workspaceService.SendHomeAsync(serial, cancellationToken),
            4 => _workspaceService.SendBackAsync(serial, cancellationToken),
            187 => _workspaceService.SendAppSwitchAsync(serial, cancellationToken),
            _ => Task.FromResult(new OperationOutcome(
                false,
                "Режим совместимости не поддерживает произвольные команды session input plane.")),
        };

    public Task<OperationOutcome> SendTextAsync(
        string text,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(
            false,
            "Режим совместимости не поддерживает Mirrly-owned text input plane."));

    public Task<OperationOutcome> SendPointerAsync(
        long pointerId,
        MirrlyPointerAction action,
        float normalizedX,
        float normalizedY,
        uint buttons,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(
            false,
            "Режим совместимости не поддерживает Mirrly-owned pointer input plane."));

    public Task<OperationOutcome> SendScrollAsync(
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationOutcome(
            false,
            "Режим совместимости не поддерживает Mirrly-owned scroll input plane."));

    public Task<OperationOutcome> SetDisplayBlankAsync(
        bool blank,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SetLegacySessionDisplayBlankAsync(blank, cancellationToken);

    private static string NormalizeProfileId(string? profileId) =>
        MirrlyProfileCatalog.Normalize(profileId);

    private static string ComputeSessionId(LegacySessionProcessState legacySession)
    {
        var payload = $"{legacySession.Serial}|{legacySession.Profile}|{legacySession.StartedAt.UtcTicks}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return $"legacy-{Convert.ToHexString(bytes[..8]).ToLowerInvariant()}";
    }
}
