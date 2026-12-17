using Mirrly.Models;
using Mirrly.Services.Compatibility;

namespace Mirrly.Services;

public sealed class MirrlyPlatform
{
    internal const string DisableNativeEnvironmentVariable = "MIRRLY_DISABLE_NATIVE";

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
        EncoderObservationLogService encoderObservations) =>
        CreateDefault(
            workspace,
            workspaceService,
            errorLog,
            encoderObservations,
            getEnvironmentVariable: null);

    internal static MirrlyPlatform CreateDefault(
        WorkspaceContext workspace,
        ScrcpyWorkspaceService workspaceService,
        ErrorLogService errorLog,
        EncoderObservationLogService encoderObservations,
        Func<string, string?>? getEnvironmentVariable)
    {
        var profileResolver = new ScrcpyIniProfileResolver(workspaceService);
        var diagnosticsManager = new RuntimeDiagnosticsManager(errorLog);
        var compatibility = CompatibilityPlatformFactory.CreateServices(workspaceService);

        var envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var hasCompatibilityBinary = File.Exists(workspace.ScrcpyPath);
        var disableNativeRequested = string.Equals(
            envLookup(DisableNativeEnvironmentVariable)?.Trim(),
            "1",
            StringComparison.OrdinalIgnoreCase);

        var disableNativeApplied = disableNativeRequested && hasCompatibilityBinary;
        var disableNativeIgnored = disableNativeRequested && !hasCompatibilityBinary;
        var preferNative = !disableNativeApplied;
        string? nativeDetails = null;

        if (preferNative &&
            MirrlyNativeLibrary.TryLoad(workspace, out var nativeLibrary, out nativeDetails) &&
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

            var details = disableNativeIgnored
                ? string.Join(
                    " ",
                    new[]
                    {
                        nativeDetails,
                        "Переменная MIRRLY_DISABLE_NATIVE=1 проигнорирована: внешний scrcpy.exe отсутствует в runtime."
                    }.Where(static part => !string.IsNullOrWhiteSpace(part)))
                : nativeDetails ?? string.Empty;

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
                    HasCompatibilityFallback = hasCompatibilityBinary,
                    Details = details,
                    NativeVersion = nativeLibrary.Version,
                    LibraryPath = nativeLibrary.LibraryPath,
                });
        }

        if (hasCompatibilityBinary)
        {
            var compatibilityDetails = preferNative
                ? $"{nativeDetails} Используется совместимый fallback runtime."
                : "Native backend отключен через MIRRLY_DISABLE_NATIVE=1. Используется совместимый runtime.";

            return CompatibilityPlatformFactory.CreatePlatform(
                workspaceService,
                profileResolver,
                diagnosticsManager,
                compatibilityDetails);
        }

        var unavailableDetails = string.Join(
            " ",
            new[]
            {
                nativeDetails,
                disableNativeIgnored
                    ? "Переменная MIRRLY_DISABLE_NATIVE=1 проигнорирована, так как внешний scrcpy.exe не входит в portable runtime; трансляция работает только через Mirrly.Native.dll."
                    : "Внешний scrcpy.exe не входит в portable runtime; трансляция работает только через Mirrly.Native.dll."
            }.Where(static part => !string.IsNullOrWhiteSpace(part)));

        return CompatibilityPlatformFactory.CreateUnavailablePlatform(
            workspaceService,
            profileResolver,
            diagnosticsManager,
            errorLog,
            unavailableDetails);
    }
}
