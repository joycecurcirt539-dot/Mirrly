using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Mirrly.Services;

public sealed class ProcessRunner
{
    internal const int DefaultMaxStdOutChars = 1024 * 1024;
    internal const int DefaultMaxStdErrChars = 256 * 1024;
    private const int MaxProbeOutputChars = 64 * 1024;
    private const int StreamReadChunkChars = 4096;
    private const string TruncatedMarker = "...[truncated]";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan CancellationExitWaitTimeout = TimeSpan.FromSeconds(2);
    private readonly ConcurrentDictionary<int, Process> _detachedProbedProcesses = new();

    internal int ActiveDetachedProcessCount => _detachedProbedProcesses.Count;
    public Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory,
        CancellationToken cancellationToken) =>
        RunAsync(fileName, arguments, workingDirectory, environmentVariables: null, cancellationToken);

    public Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(
            fileName,
            arguments,
            workingDirectory,
            environmentVariables,
            DefaultMaxStdOutChars,
            DefaultMaxStdErrChars,
            standardInput: null,
            cancellationToken);

    public Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environmentVariables,
        string? standardInput,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(
            fileName,
            arguments,
            workingDirectory,
            environmentVariables,
            DefaultMaxStdOutChars,
            DefaultMaxStdErrChars,
            standardInput,
            cancellationToken);

    internal async Task<ProcessResult> RunCoreAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environmentVariables,
        int maxStdOutChars,
        int maxStdErrChars,
        CancellationToken cancellationToken) =>
        await RunCoreAsync(
            fileName,
            arguments,
            workingDirectory,
            environmentVariables,
            maxStdOutChars,
            maxStdErrChars,
            standardInput: null,
            cancellationToken).ConfigureAwait(false);

    internal async Task<ProcessResult> RunCoreAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environmentVariables,
        int maxStdOutChars,
        int maxStdErrChars,
        string? standardInput,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStdOutChars);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStdErrChars);
        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (standardInput is not null)
        {
            startInfo.StandardInputEncoding = Utf8NoBom;
        }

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
        if (!process.Start())
        {
            throw new InvalidOperationException($"Не удалось запустить процесс '{fileName}'.");
        }

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var runToken = runCts.Token;
        var exitTask = process.WaitForExitAsync(CancellationToken.None);
        var stdInTask = standardInput is null
            ? Task.CompletedTask
            : WriteStandardInputAsync(process.StandardInput, standardInput, runToken);
        var stdOutTask = ReadBoundedAndCancelOnFaultAsync(process.StandardOutput, maxStdOutChars, runCts, runToken);
        var stdErrTask = ReadBoundedAndCancelOnFaultAsync(process.StandardError, maxStdErrChars, runCts, runToken);
        try
        {
            await Task.WhenAll(stdInTask, stdOutTask, stdErrTask, exitTask.WaitAsync(runToken)).ConfigureAwait(false);

            return new ProcessResult(
                process.ExitCode,
                (await stdOutTask.ConfigureAwait(false)).Trim(),
                (await stdErrTask.ConfigureAwait(false)).Trim());
        }
        catch
        {
            TryTerminateProcess(process);
            await ObserveExitAfterTerminationAsync(exitTask).ConfigureAwait(false);
            await ObserveTaskCompletionAsync(stdInTask).ConfigureAwait(false);
            await ObserveTaskCompletionAsync(stdOutTask).ConfigureAwait(false);
            await ObserveTaskCompletionAsync(stdErrTask).ConfigureAwait(false);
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

    public Task<FileProcessResult> RunToFileAsync(
        string fileName,
        IEnumerable<string> arguments,
        string outputPath,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        CancellationToken cancellationToken = default) =>
        RunToFileCoreAsync(
            fileName,
            arguments,
            outputPath,
            workingDirectory,
            environmentVariables,
            openOutputStream: null,
            cancellationToken);

    internal async Task<FileProcessResult> RunToFileCoreAsync(
        string fileName,
        IEnumerable<string> arguments,
        string outputPath,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environmentVariables,
        Func<string, Stream>? openOutputStream,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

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

        // Open the output file before launching the child process so path/permission/lock
        // errors fail without spawning an orphaned process.
        var ownsOutputFile = openOutputStream is null;
        var outputStream = openOutputStream is not null
            ? openOutputStream(outputPath)
            : new FileStream(
                outputPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.Read,
                bufferSize: 81920,
                useAsync: true);

        var completed = false;
        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                throw new InvalidOperationException($"Не удалось запустить процесс '{fileName}'.");
            }

            using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var runToken = runCts.Token;
            var exitTask = process.WaitForExitAsync(CancellationToken.None);
            var stdOutTask = CopyStreamAndCancelOnFaultAsync(
                process.StandardOutput.BaseStream,
                outputStream,
                runCts,
                runToken);
            var stdErrTask = ReadBoundedAndCancelOnFaultAsync(
                process.StandardError,
                DefaultMaxStdErrChars,
                runCts,
                runToken);

            try
            {
                await Task.WhenAll(stdOutTask, stdErrTask, exitTask.WaitAsync(runToken)).ConfigureAwait(false);
                await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                completed = true;

                return new FileProcessResult(
                    process.ExitCode,
                    outputPath,
                    (await stdErrTask.ConfigureAwait(false)).Trim());
            }
            catch
            {
                TryTerminateProcess(process);
                await ObserveExitAfterTerminationAsync(exitTask).ConfigureAwait(false);
                await ObserveTaskCompletionAsync(stdOutTask).ConfigureAwait(false);
                await ObserveTaskCompletionAsync(stdErrTask).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            await outputStream.DisposeAsync().ConfigureAwait(false);
            if (!completed && ownsOutputFile)
            {
                TryDeleteFile(outputPath);
            }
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

        using var _ = Process.Start(startInfo);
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

        ApplyEnvironmentVariables(startInfo, environmentVariables);

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo };
        var transferOwnership = false;
        var outputSync = new object();
        var captureOutput = true;
        var stdOutTruncated = false;
        var stdErrTruncated = false;
        var stdOutBuilder = new StringBuilder();
        var stdErrBuilder = new StringBuilder();

        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is null)
            {
                return;
            }

            lock (outputSync)
            {
                if (!captureOutput)
                {
                    return;
                }

                AppendBoundedLine(stdOutBuilder, ref stdOutTruncated, args.Data, MaxProbeOutputChars);
            }
        };

        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is null)
            {
                return;
            }

            lock (outputSync)
            {
                if (!captureOutput)
                {
                    return;
                }

                AppendBoundedLine(stdErrBuilder, ref stdErrTruncated, args.Data, MaxProbeOutputChars);
            }
        };

        Task? exitTask = null;
        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var duration = probeDuration ?? TimeSpan.FromSeconds(2);
            exitTask = process.WaitForExitAsync(CancellationToken.None);
            using var probeDelayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delayTask = Task.Delay(duration, probeDelayCts.Token);

            var completedTask = await Task.WhenAny(exitTask, delayTask);
            if (completedTask == exitTask || process.HasExited)
            {
                probeDelayCts.Cancel();
                await exitTask;
                process.WaitForExit();

                string stdOut;
                string stdErr;
                lock (outputSync)
                {
                    captureOutput = false;
                    stdOut = stdOutBuilder.ToString().Trim();
                    stdErr = stdErrBuilder.ToString().Trim();
                }

                return new ProcessProbeResult(
                    IsRunningAfterProbe: false,
                    ExitCode: process.ExitCode,
                    ProcessId: process.Id,
                    StdOut: stdOut,
                    StdErr: stdErr);
            }

            cancellationToken.ThrowIfCancellationRequested();

            string capturedStdOut;
            string capturedStdErr;
            lock (outputSync)
            {
                captureOutput = false;
                capturedStdOut = stdOutBuilder.ToString().Trim();
                capturedStdErr = stdErrBuilder.ToString().Trim();
                stdOutBuilder.Clear();
                stdOutBuilder.Capacity = 0;
                stdErrBuilder.Clear();
                stdErrBuilder.Capacity = 0;
            }

            var processId = process.Id;
            TrackDetachedProcess(process, processId, exitTask);
            transferOwnership = true;

            return new ProcessProbeResult(
                IsRunningAfterProbe: true,
                ExitCode: null,
                ProcessId: processId,
                StdOut: capturedStdOut,
                StdErr: capturedStdErr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryTerminateProcess(process);
            if (exitTask is not null)
            {
                await ObserveExitAfterTerminationAsync(exitTask);
            }

            throw;
        }
        catch
        {
            if (exitTask is not null)
            {
                _ = ObserveExitAfterTerminationAsync(exitTask);
            }

            throw;
        }
        finally
        {
            if (!transferOwnership)
            {
                TryCancelOutputReads(process);
                process.Dispose();
            }
        }
    }

    private void TrackDetachedProcess(Process process, int processId, Task exitTask)
    {
        _detachedProbedProcesses[processId] = process;
        _ = MonitorDetachedProcessExitAsync(process, processId, exitTask);
    }

    private async Task MonitorDetachedProcessExitAsync(Process process, int processId, Task exitTask)
    {
        try
        {
            await exitTask.ConfigureAwait(false);
        }
        catch
        {
            // Background process exit observation must never trigger UnobservedTaskException.
        }
        finally
        {
            _detachedProbedProcesses.TryRemove(processId, out _);
            TryCancelOutputReads(process);
            try
            {
                process.Dispose();
            }
            catch
            {
                // Ignore disposal races when the process handle is already closed.
            }
        }
    }

    private static async Task WriteStandardInputAsync(
        StreamWriter standardInput,
        string content,
        CancellationToken cancellationToken)
    {
        try
        {
            await standardInput.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
            await standardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Child process may exit before reading stdin (broken pipe).
        }
        catch (ObjectDisposedException)
        {
            // Ignore disposal races if the child process exits concurrently.
        }
        finally
        {
            try
            {
                standardInput.Close();
            }
            catch
            {
                // Best-effort EOF signal.
            }
        }
    }

    private static async Task CopyStreamAndCancelOnFaultAsync(
        Stream source,
        Stream destination,
        CancellationTokenSource runCts,
        CancellationToken cancellationToken)
    {
        try
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryCancel(runCts);
            throw;
        }
    }

    private static async Task<string> ReadBoundedAndCancelOnFaultAsync(
        StreamReader reader,
        int maxChars,
        CancellationTokenSource runCts,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ReadBoundedAsync(reader, maxChars, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryCancel(runCts);
            throw;
        }
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        int maxChars,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder(Math.Min(maxChars, StreamReadChunkChars));
        var buffer = new char[StreamReadChunkChars];
        var truncated = false;

        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (truncated)
            {
                // Continue draining the OS pipe to EOF so the child process cannot block on write.
                continue;
            }

            var remaining = maxChars - builder.Length;
            if (remaining <= 0)
            {
                truncated = true;
            }
            else if (read <= remaining)
            {
                builder.Append(buffer, 0, read);
            }
            else
            {
                builder.Append(buffer, 0, remaining);
                truncated = true;
            }
        }

        if (truncated)
        {
            if (builder.Length > 0 && builder[^1] != '\n')
            {
                builder.Append('\n');
            }

            builder.Append(TruncatedMarker);
        }

        return builder.ToString();
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore races if the cancellation source is already disposed.
        }
    }

    private static async Task ObserveTaskCompletionAsync(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }

        try
        {
            await task.WaitAsync(CancellationExitWaitTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch
        {
            // Faulted/canceled background stream tasks are already handled by caller cleanup.
        }
    }

    private static async Task ObserveExitAfterTerminationAsync(Task exitTask)
    {
        try
        {
            await exitTask.WaitAsync(CancellationExitWaitTimeout).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort exit observation after cancellation/error.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of incomplete output files.
        }
    }

    private static void TryCancelOutputReads(Process process)
    {
        try
        {
            process.CancelOutputRead();
        }
        catch
        {
            // Ignore when output reading was not started or already ended.
        }

        try
        {
            process.CancelErrorRead();
        }
        catch
        {
            // Ignore when error reading was not started or already ended.
        }
    }

    private static void AppendBoundedLine(
        StringBuilder builder,
        ref bool truncated,
        string line,
        int maxChars)
    {
        if (truncated)
        {
            return;
        }

        var remaining = maxChars - builder.Length;
        if (remaining <= 0)
        {
            truncated = true;
            builder.AppendLine("...[truncated]");
            return;
        }

        if (line.Length >= remaining)
        {
            builder.Append(line.AsSpan(0, remaining));
            builder.AppendLine();
            builder.AppendLine("...[truncated]");
            truncated = true;
            return;
        }

        builder.AppendLine(line);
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
