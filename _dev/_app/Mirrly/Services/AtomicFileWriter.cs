using System.Text;
using System.Text.Json;

namespace Mirrly.Services;

internal static class AtomicFileWriter
{
    public static async Task WriteAllLinesAtomicallyAsync(
        string destinationPath,
        IEnumerable<string> lines,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (fullDestinationPath, tempPath) = PrepareTempPath(destinationPath);

        try
        {
            await WriteLinesToTempFileAsync(tempPath, lines, encoding, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ReplaceFileAtomically(tempPath, fullDestinationPath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static async Task WriteAllLinesBatchAtomicallyAsync(
        IReadOnlyList<(string DestinationPath, IReadOnlyList<string> Lines)> files,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        if (files.Count == 0)
        {
            return;
        }

        if (files.Count == 1)
        {
            await WriteAllLinesAtomicallyAsync(files[0].DestinationPath, files[0].Lines, encoding, cancellationToken);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var stagedFiles = new List<(string DestinationPath, string TempPath, string BackupPath)>(files.Count);
        var committedFiles = new List<(string DestinationPath, string BackupPath, bool DestinationExisted)>(files.Count);

        try
        {
            foreach (var (destinationPath, lines) in files)
            {
                var (fullDestinationPath, tempPath) = PrepareTempPath(destinationPath);
                var directory = Path.GetDirectoryName(fullDestinationPath)!;
                var backupPath = Path.Combine(
                    directory,
                    $".{Path.GetFileName(fullDestinationPath)}.{Guid.NewGuid():N}.bak");

                stagedFiles.Add((fullDestinationPath, tempPath, backupPath));
                await WriteLinesToTempFileAsync(tempPath, lines, encoding, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();

            foreach (var (destinationPath, tempPath, backupPath) in stagedFiles)
            {
                if (File.Exists(destinationPath))
                {
                    try
                    {
                        File.Replace(tempPath, destinationPath, backupPath, ignoreMetadataErrors: true);
                        committedFiles.Add((destinationPath, backupPath, true));
                        continue;
                    }
                    catch (FileNotFoundException)
                    {
                        // Destination disappeared before File.Replace; fall through to File.Move.
                    }
                }

                File.Move(tempPath, destinationPath, overwrite: true);
                committedFiles.Add((destinationPath, backupPath, false));
            }

            foreach (var (_, backupPath, _) in committedFiles)
            {
                TryDeleteFile(backupPath);
            }
        }
        catch
        {
            for (var index = committedFiles.Count - 1; index >= 0; index--)
            {
                var (destinationPath, backupPath, destinationExisted) = committedFiles[index];
                try
                {
                    if (destinationExisted && File.Exists(backupPath))
                    {
                        ReplaceFileAtomically(backupPath, destinationPath);
                    }
                    else if (!destinationExisted)
                    {
                        TryDeleteFile(destinationPath);
                    }
                }
                catch
                {
                    // Best-effort rollback of prior files must continue so remaining files can still be restored.
                }
            }

            foreach (var (_, tempPath, backupPath) in stagedFiles)
            {
                TryDeleteFile(tempPath);
                TryDeleteFile(backupPath);
            }

            throw;
        }
    }

    private static async Task WriteLinesToTempFileAsync(
        string tempPath,
        IEnumerable<string> lines,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true);
        await using var writer = new StreamWriter(stream, encoding, bufferSize: 4096, leaveOpen: true);
        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }

        await writer.FlushAsync(cancellationToken);
        await stream.FlushAsync(cancellationToken);
        stream.Flush(flushToDisk: true);
    }

    public static async Task WriteJsonAtomicallyAsync<T>(
        string destinationPath,
        T value,
        JsonSerializerOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (fullDestinationPath, tempPath) = PrepareTempPath(destinationPath);

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, value, options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReplaceFileAtomically(tempPath, fullDestinationPath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static async Task WriteAllTextAtomicallyAsync(
        string destinationPath,
        string content,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (fullDestinationPath, tempPath) = PrepareTempPath(destinationPath);

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            await using (var writer = new StreamWriter(stream, encoding, bufferSize: 4096, leaveOpen: true))
            {
                await writer.WriteAsync(content.AsMemory(), cancellationToken);
                await writer.FlushAsync(cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReplaceFileAtomically(tempPath, fullDestinationPath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static void WriteAllTextAtomically(
        string destinationPath,
        string content,
        Encoding encoding)
    {
        var (fullDestinationPath, tempPath) = PrepareTempPath(destinationPath);

        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: false))
            using (var writer = new StreamWriter(stream, encoding, bufferSize: 4096, leaveOpen: true))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            ReplaceFileAtomically(tempPath, fullDestinationPath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static (string FullDestinationPath, string TempPath) PrepareTempPath(string destinationPath)
    {
        var fullDestinationPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullDestinationPath)
            ?? throw new InvalidOperationException($"Не удалось определить каталог для файла '{destinationPath}'.");
        Directory.CreateDirectory(directory);

        var tempFileName = $".{Path.GetFileName(fullDestinationPath)}.{Guid.NewGuid():N}.tmp";
        return (fullDestinationPath, Path.Combine(directory, tempFileName));
    }

    private static void ReplaceFileAtomically(string tempPath, string destinationPath)
    {
        if (File.Exists(destinationPath))
        {
            try
            {
                File.Replace(tempPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            catch (FileNotFoundException)
            {
                // Destination disappeared between File.Exists and File.Replace; fall through to File.Move.
            }
        }

        File.Move(tempPath, destinationPath, overwrite: true);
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
            // Best-effort temp cleanup must not mask the original error.
        }
    }
}
