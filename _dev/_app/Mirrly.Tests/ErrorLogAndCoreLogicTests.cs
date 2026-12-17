using Mirrly.Models;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class ErrorLogAndCoreLogicTests : IDisposable
{
    private readonly string _tempRoot;

    public ErrorLogAndCoreLogicTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ErrorLogMasksCompactsAndReturnsNewestEntriesFirst()
    {
        var logService = new ErrorLogService(_tempRoot, maxRetainedEntries: 5, trimBatchSlack: 2, maxLogBytes: 1024 * 1024);

        for (var i = 1; i <= 9; i++)
        {
            logService.LogError("TestSource", $"Error #{i} on 192.168.1.{i}");
        }

        var entries = logService.ReadEntries(20);
        Assert.True(entries.Count <= 7);
        Assert.Contains("#9", entries[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain("192.168.1.", entries[0].Message, StringComparison.Ordinal);
        Assert.True(logService.CompactionCount >= 1);
    }

    [Fact]
    public void DeviceSelectionResolverRejectsAmbiguousTargetUnlessUsbIsUnique()
    {
        var usb = new DeviceInfo { Serial = "USB123", Status = "device", UsbSerial = "USB123" };
        var wifi = new DeviceInfo { Serial = "192.168.1.20:5555", Status = "device", NetworkSerial = "192.168.1.20:5555" };

        var ambiguous = DeviceSelectionResolver.ResolveLaunchTarget(null, [usb, wifi], preferUsb: false);
        Assert.Null(ambiguous.Device);
        Assert.True(ambiguous.IsAmbiguous);

        var usbResolved = DeviceSelectionResolver.ResolveLaunchTarget(null, [usb, wifi], preferUsb: true);
        Assert.Same(usb, usbResolved.Device);
        Assert.False(usbResolved.IsAmbiguous);
    }

    [Fact]
    public void AppLaunchOptionsAndSettingsGuardNormalizeValues()
    {
        var parsed = AppLaunchOptions.Parse([
            "--diagnostics-autostart",
            "--diagnostics-matrix", "full",
            "--diagnostics-hold-seconds", "999",
            "--diagnostics-close-on-complete"
        ]);

        Assert.True(parsed.AutoRunDiagnostics);
        Assert.Equal("diagnostics", parsed.StartPageTag);
        Assert.Equal("full", parsed.DiagnosticsMatrix);
        Assert.Equal(180, parsed.DiagnosticsHoldSeconds);
        Assert.True(parsed.CloseOnDiagnosticsCompletion);

        Assert.Equal("h264", MirrlySettingsGuard.NormalizeVideoCodec("unknown"));
        Assert.Equal("h265", MirrlySettingsGuard.NormalizeVideoCodec(" H265 "));
        Assert.Equal("opus", MirrlySettingsGuard.NormalizeAudioCodec("invalid"));
        Assert.Equal("true", MirrlySettingsGuard.NormalizeBooleanString("True", false));
        Assert.Equal("false", MirrlySettingsGuard.NormalizeBooleanString("not-bool", false));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
