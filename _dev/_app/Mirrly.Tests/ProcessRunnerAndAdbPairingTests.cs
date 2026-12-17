using System.Text;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class ProcessRunnerAndAdbPairingTests : IDisposable
{
    private readonly string _tempRoot;

    public ProcessRunnerAndAdbPairingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-proc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_bin", "scrcpy"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "config"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "wifi-debug", "logs"));
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "adb.exe"), string.Empty);
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "scrcpy-server"), string.Empty);
    }

    [Fact]
    public async Task ProcessRunnerDeliversUtf8BomFreeStandardInput()
    {
        var runner = new ProcessRunner();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var result = await runner.RunAsync(
            "powershell.exe",
            ["-NoProfile", "-Command", "$s=[Console]::In.ReadToEnd(); [Console]::Write('GOT:' + $s.Length + ':' + $s.Trim())"],
            _tempRoot,
            environmentVariables: null,
            standardInput: "847291\n",
            cancellationToken: cts.Token);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("GOT:7:847291", result.StdOut);
    }

    [Fact]
    public async Task ProcessRunnerCancelsHungProcessCleanly()
    {
        var runner = new ProcessRunner();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(
                "powershell.exe",
                ["-NoProfile", "-Command", "Start-Sleep -Seconds 30"],
                _tempRoot,
                cts.Token));
    }

    [Fact]
    public async Task AdbPairRejectsInvalidInputsWithoutSpawning()
    {
        var ctx = WorkspaceContext.ForRoot(_tempRoot);
        var errorLog = new ErrorLogService(Path.Combine(_tempRoot, "logs"), 100, 10, 1024 * 1024);
        var wsService = new ScrcpyWorkspaceService(ctx, new ProcessRunner(), errorLog);

        Assert.False(await wsService.AdbPairAsync("-malicious", "123456"));
        Assert.False(await wsService.AdbPairAsync("192.168.1.10:37111", "123\n456"));
        Assert.False(await wsService.AdbPairAsync(string.Empty, "123456"));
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
