using Mirrly.Models;
using Mirrly.Services;

namespace Mirrly.Services.Compatibility;

internal static class CompatibilityPlatformFactory
{
    public static MirrlyPlatform CreatePlatform(
        ScrcpyWorkspaceService workspaceService,
        IProfileResolver profileResolver,
        IDiagnosticsManager diagnosticsManager,
        string details)
    {
        var services = CreateServices(workspaceService);
        return new MirrlyPlatform(
            services.Devices,
            services.Transport,
            services.Sessions,
            profileResolver,
            diagnosticsManager,
            new MirrlySessionBackendStatus
            {
                Kind = MirrlySessionBackendKind.LegacyExternalProcess,
                DisplayName = "Compatibility runtime",
                IsNativeBinaryLoaded = false,
                Details = details,
            });
    }

    public static CompatibilityServices CreateServices(ScrcpyWorkspaceService workspaceService) =>
        new(
            new LegacyScrcpyDeviceManager(workspaceService),
            new LegacyScrcpyTransportManager(workspaceService),
            new LegacyScrcpySessionManager(workspaceService));
}

internal sealed record CompatibilityServices(
    IDeviceManager Devices,
    ITransportManager Transport,
    ISessionManager Sessions);
