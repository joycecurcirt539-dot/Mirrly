using System.Diagnostics;
using System.Text;

namespace Mirrly.Services;

public sealed class ProcessRunner
{
    public async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdOutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);

            return new ProcessResult(
                process.ExitCode,
                (await stdOutTask).Trim(),
                (await stdErrTask).Trim());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryTerminateProcess(process);
            throw;
        }
    }

    public void StartDetached(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        bool hiddenWindow = false,
        bool useShellExecute = false)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = useShellExecute,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        if (!useShellExecute)
        {
            startInfo.CreateNoWindow = hiddenWindow;
            startInfo.WindowStyle = hiddenWindow ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process.Start(startInfo);
    }

    public async Task<ProcessProbeResult> StartAndProbeAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        bool hiddenWindow = false,
        TimeSpan? probeDuration = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = hiddenWindow,
            WindowStyle = hiddenWindow ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var duration = probeDuration ?? TimeSpan.FromSeconds(2);
        var delayTask = Task.Delay(duration, cancellationToken);
        var exitTask = process.WaitForExitAsync(cancellationToken);
        try
        {
            var completedTask = await Task.WhenAny(exitTask, delayTask);
            if (completedTask == exitTask)
            {
                await exitTask;
                return new ProcessProbeResult(
                    IsRunningAfterProbe: false,
                    ExitCode: process.ExitCode,
                    ProcessId: process.Id);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessProbeResult(
                IsRunningAfterProbe: !process.HasExited,
                ExitCode: process.HasExited ? process.ExitCode : null,
                ProcessId: process.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryTerminateProcess(process);
            throw;
        }
    }

    private static void TryTerminateProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Cancellation should not surface a second process-management error.
        }
    }
}

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public sealed record ProcessProbeResult(bool IsRunningAfterProbe, int? ExitCode, int ProcessId);
