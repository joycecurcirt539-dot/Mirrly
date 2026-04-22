using System.Diagnostics;
using System.Text;

namespace Mirrly.Services;

public sealed class ProcessRunner
{
    public Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory,
        CancellationToken cancellationToken) =>
        RunAsync(fileName, arguments, workingDirectory, environmentVariables: null, cancellationToken);

    public async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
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

        ApplyEnvironmentVariables(startInfo, environmentVariables);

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

    public Task<FileProcessResult> RunToFileAsync(
        string fileName,
        IEnumerable<string> arguments,
        string outputPath,
        string? workingDirectory,
        CancellationToken cancellationToken) =>
        RunToFileAsync(fileName, arguments, outputPath, workingDirectory, environmentVariables: null, cancellationToken);

    public async Task<FileProcessResult> RunToFileAsync(
        string fileName,
        IEnumerable<string> arguments,
        string outputPath,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        ApplyEnvironmentVariables(startInfo, environmentVariables);

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        await using var outputStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        var stdOutTask = process.StandardOutput.BaseStream.CopyToAsync(outputStream, cancellationToken);
        var stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await Task.WhenAll(stdOutTask, process.WaitForExitAsync(cancellationToken));
            await outputStream.FlushAsync(cancellationToken);

            return new FileProcessResult(
                process.ExitCode,
                outputPath,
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
            startInfo.CreateNoWindow = true;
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
        bool suppressConsoleWindow = false,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        TimeSpan? probeDuration = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = suppressConsoleWindow || hiddenWindow,
            WindowStyle = hiddenWindow ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        if (environmentVariables is not null)
        {
            foreach (var pair in environmentVariables)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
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
                    ProcessId: process.Id,
                    StdOut: (await standardOutput).Trim(),
                    StdErr: (await standardError).Trim());
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessProbeResult(
                IsRunningAfterProbe: !process.HasExited,
                ExitCode: process.HasExited ? process.ExitCode : null,
                ProcessId: process.Id,
                StdOut: string.Empty,
                StdErr: string.Empty);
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

    private static void ApplyEnvironmentVariables(
        ProcessStartInfo startInfo,
        IReadOnlyDictionary<string, string>? environmentVariables)
    {
        if (environmentVariables is null)
        {
            return;
        }

        foreach (var pair in environmentVariables)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }
    }
}

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public sealed record ProcessProbeResult(bool IsRunningAfterProbe, int? ExitCode, int ProcessId, string StdOut, string StdErr);

public sealed record FileProcessResult(int ExitCode, string OutputPath, string StdErr);
