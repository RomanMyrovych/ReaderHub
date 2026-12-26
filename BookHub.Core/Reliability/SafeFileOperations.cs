using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BookHub.Core.Reliability;

/// <summary>
/// Provides atomic, transactional, and resilient file operations on NTFS/FAT32
/// preventing half-written, zero-byte, or corrupted files in case of system crashes.
/// </summary>
public static class SafeFileOperations
{
    private const int MaxRetryAttempts = 3;
    private static readonly int[] RetryDelaysMs = [50, 150, 300];

    /// <summary>
    /// Writes content atomically using a temporary file in the target directory and an atomic replacement.
    /// In case of any error, the temporary file is deleted and target file remains untouched.
    /// </summary>
    public static async Task<OperationResult<string>> SafeWriteAtomicAsync(
        string targetFilePath,
        Func<Stream, Task> writeAction,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetFilePath))
            return OperationResult<string>.Failure("Target file path cannot be null or empty.");

        string? dir = Path.GetDirectoryName(Path.GetFullPath(targetFilePath));
        if (string.IsNullOrEmpty(dir))
            return OperationResult<string>.Failure("Invalid target directory path.");

        Directory.CreateDirectory(dir);

        // Keep temp file on the exact same volume/directory to allow atomic NTFS replace/move
        string tempFilePath = Path.Combine(dir, $"{Path.GetFileName(targetFilePath)}.tmp_{Guid.NewGuid():N}");

        try
        {
            await using (var fs = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await writeAction(fs);
                await fs.FlushAsync(ct);
            }

            // Atomic commit via file replace or move
            var replaceResult = AtomicReplace(tempFilePath, targetFilePath);
            if (!replaceResult.IsSuccess)
            {
                TryDelete(tempFilePath);
                return OperationResult<string>.Failure(replaceResult.ErrorMessage ?? "Failed to commit atomic replacement.");
            }

            return OperationResult<string>.Success(targetFilePath);
        }
        catch (Exception ex)
        {
            TryDelete(tempFilePath);
            return OperationResult<string>.Failure($"Atomic write failed: {ex.Message}", ex);
        }
    }

    public static OperationResult<string> SafeWriteAllText(string targetFilePath, string text, Encoding? encoding = null)
    {
        if (string.IsNullOrWhiteSpace(targetFilePath))
            return OperationResult<string>.Failure("Target file path cannot be empty.");

        try
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(targetFilePath))!;
            Directory.CreateDirectory(dir);
            string tempFilePath = Path.Combine(dir, $"{Path.GetFileName(targetFilePath)}.tmp_{Guid.NewGuid():N}");

            File.WriteAllText(tempFilePath, text, encoding ?? Encoding.UTF8);
            var repRes = AtomicReplace(tempFilePath, targetFilePath);
            if (!repRes.IsSuccess)
            {
                TryDelete(tempFilePath);
                return OperationResult<string>.Failure(repRes.ErrorMessage ?? "Failed atomic replace.");
            }
            return OperationResult<string>.Success(targetFilePath);
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Failure(ex.Message, ex);
        }
    }

    public static OperationResult<string> SafeAppendText(string targetFilePath, string text, Encoding? encoding = null)
    {
        if (string.IsNullOrWhiteSpace(targetFilePath))
            return OperationResult<string>.Failure("Target file path cannot be empty.");

        try
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(targetFilePath))!;
            Directory.CreateDirectory(dir);

            if (!File.Exists(targetFilePath))
            {
                return SafeWriteAllText(targetFilePath, text, encoding);
            }

            string tempFilePath = Path.Combine(dir, $"{Path.GetFileName(targetFilePath)}.tmp_{Guid.NewGuid():N}");
            File.Copy(targetFilePath, tempFilePath, true);
            File.AppendAllText(tempFilePath, text, encoding ?? Encoding.UTF8);

            var repRes = AtomicReplace(tempFilePath, targetFilePath);
            if (!repRes.IsSuccess)
            {
                TryDelete(tempFilePath);
                return OperationResult<string>.Failure(repRes.ErrorMessage ?? "Failed atomic replace.");
            }
            return OperationResult<string>.Success(targetFilePath);
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Failure(ex.Message, ex);
        }
    }

    /// <summary>
    /// Atomically replaces or moves temp file into target destination.
    /// Guarantees that target is never left in a partially overwritten state.
    /// </summary>
    public static OperationResult AtomicReplace(string sourceTempFile, string destinationTargetFile, string? backupFile = null)
    {
        try
        {
            if (!File.Exists(sourceTempFile))
                return OperationResult.Failure($"Source temp file does not exist: {sourceTempFile}");

            if (File.Exists(destinationTargetFile))
            {
                // NTFS atomic replacement
                File.Replace(sourceTempFile, destinationTargetFile, backupFile);
                if (!string.IsNullOrWhiteSpace(backupFile) && File.Exists(backupFile))
                {
                    TryDelete(backupFile);
                }
            }
            else
            {
                File.Move(sourceTempFile, destinationTargetFile);
            }

            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            return OperationResult.Failure($"Atomic replacement failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Safely deletes a file with retry and exponential backoff to handle transient antivirus/indexer locks.
    /// </summary>
    public static bool TryDelete(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return true;

        for (int i = 0; i < MaxRetryAttempts; i++)
        {
            try
            {
                File.Delete(filePath);
                return true;
            }
            catch (IOException)
            {
                if (i < MaxRetryAttempts - 1)
                    Thread.Sleep(RetryDelaysMs[i]);
            }
            catch (UnauthorizedAccessException)
            {
                try
                {
                    File.SetAttributes(filePath, FileAttributes.Normal);
                    File.Delete(filePath);
                    return true;
                }
                catch (Exception ex)
                {
                    AppLogger.Debug(ex, "SafeFileOperations retry attempt failed.");
                    if (i < MaxRetryAttempts - 1)
                        Thread.Sleep(RetryDelaysMs[i]);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn(ex, "SafeFileOperations operation failed.");
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Safely computes the SHA-256 hash of a file with read sharing.
    /// </summary>
    public static OperationResult<string> ComputeFileSha256(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
                return OperationResult<string>.Failure("File not found.");

            using var sha256 = SHA256.Create();
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] hashBytes = sha256.ComputeHash(stream);
            return OperationResult<string>.Success(Convert.ToHexString(hashBytes).ToLowerInvariant());
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Failure($"Failed to compute SHA-256: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Cleans up orphaned .tmp_* files in the specified directory that are older than the threshold (e.g. 30 mins).
    /// </summary>
    public static int CleanupOrphanedTempFiles(string directoryPath, TimeSpan olderThan)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return 0;

        int deletedCount = 0;
        DateTime cutoff = DateTime.UtcNow - olderThan;

        try
        {
            var files = Directory.GetFiles(directoryPath, "*.tmp_*", SearchOption.TopDirectoryOnly);
            foreach (var file in files)
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.LastWriteTimeUtc < cutoff)
                    {
                        if (TryDelete(file))
                            deletedCount++;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Debug(ex, "SafeFileOperations temp file cleanup skipped (locked).");
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug(ex, "SafeFileOperations temp directory enumeration failed.");
        }

        return deletedCount;
    }

    /// <summary>
    /// Moves a file to the Windows Recycle Bin using SHFileOperationW if available.
    /// Falls back to standard deletion if shell operation fails.
    /// </summary>
    public static bool SendToRecycleBin(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return true;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                var shf = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = filePath + '\0' + '\0',
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT
                };

                int result = SHFileOperation(ref shf);
                if (result == 0 && !shf.fAnyOperationsAborted)
                    return true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn(ex, "SafeFileOperations recycle-bin delete failed; falling back to normal delete.");
            }
        }

        return TryDelete(filePath);
    }

    private const int FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
