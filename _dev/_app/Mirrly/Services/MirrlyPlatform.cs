using Mirrly.Models;
using Mirrly.Services.Compatibility;

namespace Mirrly.Services;

public sealed class MirrlyPlatform
{
    public MirrlyPlatform(
        IDeviceManager devices,
        ITransportManager transport,
        ISessionManager sessions,
        IProfileResolver profiles,
        IDiagnosticsManager diagnostics,
        MirrlySessionBackendStatus sessionBackend)
    {
        Devices = devices;
        Transport = transport;
        Sessions = sessions;
        Profiles = profiles;
        Diagnostics = diagnostics;
        SessionBackend = sessionBackend;
    }

    public IDeviceManager Devices { get; }

    public ITransportManager Transport { get; }

    public ISessionManager Sessions { get; }

    public IProfileResolver Profiles { get; }

    public IDiagnosticsManager Diagnostics { get; }

    public MirrlySessionBackendStatus SessionBackend { get; }

    public static MirrlyPlatform CreateLegacy(
        ScrcpyWorkspaceService workspaceService,
        ErrorLogService errorLog) =>
        CompatibilityPlatformFactory.CreatePlatform(
            workspaceService,
            new ScrcpyIniProfileResolver(workspaceService),
            new RuntimeDiagnosticsManager(errorLog),
            "Используется совместимый внешний runtime.");

    public static MirrlyPlatform CreateDefault(
        WorkspaceContext workspace,
        ScrcpyWorkspaceService workspaceService,
        ErrorLogService errorLog,
        EncoderObservationLogService encoderObservations)
    {
        var profileResolver = new ScrcpyIniProfileResolver(workspaceService);
        var diagnosticsManager = new RuntimeDiagnosticsManager(errorLog);
        var compatibility = CompatibilityPlatformFactory.CreateServices(workspaceService);

        var disableNative = string.Equals(
            Environment.GetEnvironmentVariable("MIRRLY_DISABLE_NATIVE"),
            "1",
            StringComparison.OrdinalIgnoreCase);

        var preferNative = !disableNative;

        if (preferNative &&
            MirrlyNativeLibrary.TryLoad(workspace, out var nativeLibrary, out var nativeDetails) &&
            nativeLibrary is not null)
        {
            var nativeSessionManager = new MirrlyNativeSessionManager(
                workspace,
                nativeLibrary,
                compatibility.Sessions,
                profileResolver,
                errorLog,
                encoderObservations,
                workspaceService.AdbServerPort);

            return new MirrlyPlatform(
                compatibility.Devices,
                compatibility.Transport,
                nativeSessionManager,
                profileResolver,
                diagnosticsManager,
                new MirrlySessionBackendStatus
                {
                    Kind = MirrlySessionBackendKind.NativeHeadlessEngine,
                    DisplayName = "Mirrly.Native headless",
                    IsNativeBinaryLoaded = true,
                    Details = nativeDetails,
                    NativeVersion = nativeLibrary.Version,
                    LibraryPath = nativeLibrary.LibraryPath,
                });
        }

        return CompatibilityPlatformFactory.CreatePlatform(
            workspaceService,
            profileResolver,
            diagnosticsManager,
            preferNative
                ? "Native backend запрошен, но недоступен. Используется совместимый fallback runtime."
                : "Native backend отключен через MIRRLY_DISABLE_NATIVE=1. Используется совместимый runtime.");
    }
}
