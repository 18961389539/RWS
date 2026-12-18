using System.Globalization;
using Abb.Rws.Client.Internal;

namespace Abb.Rws.Client;

/// <summary>文件访问类型。</summary>
public enum FileAccessKind
{
    Read,
    Write,
    Delete,
    Rename,
    Copy,
    CreateDirectory,
    List
}

/// <summary>文件传输选项。</summary>
public sealed class FileTransferOptions
{
    /// <summary>进度回调。</summary>
    public IProgress<FileTransferProgress>? Progress { get; set; }

    /// <summary>最大字节数；为空时使用客户端 MaxFileBytes。</summary>
    public long? MaxBytes { get; set; }

    /// <summary>是否允许断点续传（下载）。</summary>
    public bool AllowResume { get; set; }

    /// <summary>期望的 SHA-256 哈希（十六进制）。</summary>
    public string? ExpectedSha256 { get; set; }

    /// <summary>缓冲区大小。</summary>
    public int? BufferSize { get; set; }

    /// <summary>单次传输超时。</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>覆盖已有文件前的人工确认（RequireFileWriteConfirmation 开启时需要）。</summary>
    public bool ConfirmOverwrite { get; set; }
}

/// <summary>流式传输结果。</summary>
public sealed record FileTransferResult(
    string Path,
    long BytesTransferred,
    long? TotalBytes,
    bool Resumed,
    string? Sha256,
    string? ETag,
    bool Verified = true);

/// <summary>原子替换结果。</summary>
public sealed record AtomicFileReplaceResult(
    string Path,
    string TempPath,
    string? BackupPath,
    long BytesTransferred,
    string? Sha256,
    bool Replaced,
    bool RolledBack,
    string? Message);

/// <summary>
/// 文件服务安全策略：路径规范化、目录穿越防护、系统目录屏蔽、允许根目录、扩展名白名单、
/// 大小限制与写入确认。
/// </summary>
public static class RwsFilePolicy
{
    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw Reject("文件路径不能为空");
        }

        var normalized = path.Trim().Replace('\\', '/');
        if (normalized.Contains('\0'))
        {
            throw Reject($"文件路径包含非法字符：{path}");
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is ".." or "."))
        {
            throw Reject($"文件路径不允许包含相对路径片段：{path}");
        }

        return string.Join('/', segments);
    }

    public static string Validate(string path, RwsClientOptions options, FileAccessKind kind)
    {
        ArgumentNullException.ThrowIfNull(options);
        var normalized = NormalizePath(path);

        foreach (var blocked in options.BlockedFilePaths)
        {
            var prefix = NormalizePath(blocked).TrimEnd('/');
            if (prefix.Length == 0)
            {
                continue;
            }

            if (normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                throw Reject($"路径 {path} 位于禁止访问的系统目录 {blocked}");
            }
        }

        if (options.AllowedFileRoots.Count > 0)
        {
            var allowed = options.AllowedFileRoots.Any(root =>
            {
                var normalizedRoot = NormalizePath(root).TrimEnd('/');
                return normalized.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                       normalized.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase);
            });
            if (!allowed)
            {
                throw Reject($"路径 {path} 不在允许的文件根目录白名单内");
            }
        }

        if (kind is FileAccessKind.Read or FileAccessKind.Write && options.AllowedFileExtensions.Count > 0)
        {
            var extension = Path.GetExtension(normalized);
            var allowedExtension = !string.IsNullOrEmpty(extension) && options.AllowedFileExtensions.Any(item =>
            {
                var candidate = item.StartsWith('.') ? item : "." + item;
                return string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase);
            });
            if (!allowedExtension)
            {
                throw Reject($"文件扩展名 '{extension}' 不在允许的白名单内：{path}");
            }
        }

        return normalized;
    }

    public static void EnsureWriteConfirmation(bool confirmed, string action, string path,
        RwsClientOptions options)
    {
        if (options.RequireFileWriteConfirmation && !confirmed)
        {
            throw Reject($"{action} {path} 需要显式确认参数（RequireFileWriteConfirmation=true）");
        }
    }

    public static RwsOperationRejectedException Reject(string message) =>
        new(message)
        {
            Operation = RwsOperationType.FileWrite,
            Category = RwsErrorCategory.OperationRejected,
            IsRetryable = false,
            SuggestedAction = "检查文件路径、允许根目录、扩展名白名单与写入确认参数",
            Checks = [new RwsOperationCheck("FilePolicy", false, message)]
        };
}

public sealed partial class RwsClient
{
    /// <summary>流式下载控制器文件到目标流，支持进度、断点续传、最大大小、哈希校验与取消。</summary>
    public async Task<FileTransferResult> DownloadFileToStreamAsync(string path, Stream destination,
        FileTransferOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Read);
        var transfer = BuildTransferOptions(options);
        transfer.ResumeOffset = destination.CanSeek ? destination.Position : null;
        transfer.AllowResume = options?.AllowResume ?? false;
        var result = await _protocol
            .DownloadToStreamAsync("fileservice/" + EscapePath(normalized), destination, transfer, ct)
            .ConfigureAwait(false);
        RecordAudit("File", "Download", normalized, true, $"{result.BytesTransferred} bytes");
        return new FileTransferResult(normalized, result.BytesTransferred, result.TotalBytes, result.Resumed,
            result.Sha256, result.ETag);
    }

    /// <summary>流式下载控制器文件到本地文件，支持断点续传。</summary>
    public async Task<FileTransferResult> DownloadFileToFileAsync(string path, string localFilePath,
        FileTransferOptions? options = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localFilePath);
        var resume = options?.AllowResume ?? false;
        await using var stream = new FileStream(localFilePath,
            resume ? FileMode.OpenOrCreate : FileMode.Create,
            FileAccess.Write, FileShare.None, 81920, useAsync: true);
        if (resume && stream.Length > 0)
        {
            stream.SetLength(stream.Length);
            stream.Seek(0, SeekOrigin.End);
        }

        return await DownloadFileToStreamAsync(path, stream, options, ct).ConfigureAwait(false);
    }

    /// <summary>流式上传源流到控制器文件，支持进度、最大大小、哈希校验与取消。</summary>
    public async Task<FileTransferResult> UploadFileAsync(string path, Stream source,
        FileTransferOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Write);
        await EnsureOverwriteConfirmedAsync(normalized, options?.ConfirmOverwrite ?? false, ct).ConfigureAwait(false);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        var transfer = BuildTransferOptions(options);
        if (source.CanSeek && transfer.MaxBytes > 0 &&
            source.Length - source.Position > transfer.MaxBytes)
        {
            throw RwsFilePolicy.Reject($"文件大小超过限制 {transfer.MaxBytes} 字节：{normalized}");
        }

        var result = await _protocol
            .UploadFromStreamAsync("fileservice/" + EscapePath(normalized), source, transfer, ct)
            .ConfigureAwait(false);
        RecordAudit("File", "Upload", normalized, true, $"{result.BytesTransferred} bytes");
        return new FileTransferResult(normalized, result.BytesTransferred, result.TotalBytes, false,
            result.Sha256, result.ETag);
    }

    /// <summary>
    /// 原子替换控制器文件：上传临时文件并校验 → 备份原文件 → 重命名替换 → 失败自动回滚。
    /// </summary>
    public async Task<AtomicFileReplaceResult> ReplaceFileAtomicallyAsync(string path, Stream source,
        bool confirmOverwrite = false, FileTransferOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Write);
        RwsFilePolicy.EnsureWriteConfirmation(confirmOverwrite, "原子替换", normalized, _options);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);

        var slash = normalized.LastIndexOf('/');
        if (slash <= 0)
        {
            throw new ArgumentException("文件路径必须包含目录，例如 $HOME/mod.mod", nameof(path));
        }

        var parent = normalized[..slash];
        var fileName = normalized[(slash + 1)..];
        var extension = Path.GetExtension(fileName);
        var tempName = $"__rws_tmp_{Guid.NewGuid():N}{extension}";
        var backupName = $"__rws_bak_{Guid.NewGuid():N}{extension}";
        var tempPath = $"{parent}/{tempName}";
        var backupPath = $"{parent}/{backupName}";
        RwsFilePolicy.Validate(tempPath, _options, FileAccessKind.Write);
        RwsFilePolicy.Validate(backupPath, _options, FileAccessKind.Write);

        var existed = await FileExistsAsync(normalized, ct).ConfigureAwait(false);
        string? backupLocal = null;
        try
        {
            var upload = await UploadStreamCoreAsync(tempPath, source, options, ct).ConfigureAwait(false);
            try
            {
                var metadata = await GetFileMetadataAsync(tempPath, ct).ConfigureAwait(false);
                if (metadata.Length is { } length && length != upload.BytesTransferred)
                {
                    throw RwsFilePolicy.Reject(
                        $"临时文件长度校验失败：期望 {upload.BytesTransferred}，实际 {length}");
                }
            }
            catch (RwsException ex) when (ex.HttpStatusCode is 404 or 405)
            {
                // 某些版本不提供父目录列表
            }

            if (existed)
            {
                backupLocal = Path.Combine(Path.GetTempPath(), $"rws_bak_{Guid.NewGuid():N}{extension}");
                await using (var backupStream = File.Create(backupLocal))
                {
                    await DownloadFileToStreamAsync(normalized, backupStream,
                        new FileTransferOptions { AllowResume = false }, ct).ConfigureAwait(false);
                }

                await RenameFileCoreAsync(normalized, backupName, ct).ConfigureAwait(false);
            }

            try
            {
                await RenameFileCoreAsync(tempPath, fileName, ct).ConfigureAwait(false);
                await GetFileMetadataAsync(normalized, ct).ConfigureAwait(false);
            }
            catch
            {
                // 尝试把备份重命名回原文件；若重命名失败则用本地备份重新上传
                if (existed)
                {
                    try
                    {
                        await RenameFileCoreAsync(backupPath, fileName, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        if (backupLocal is not null)
                        {
                            try
                            {
                                await using var backupStream = File.OpenRead(backupLocal);
                                await UploadStreamCoreAsync(normalized, backupStream, null, CancellationToken.None)
                                    .ConfigureAwait(false);
                            }
                            catch
                            {
                            }
                        }
                    }
                }

                throw;
            }

            if (existed)
            {
                try
                {
                    await _protocol.DeleteAsync("fileservice/" + EscapePath(backupPath), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }

            RecordAudit("File", "AtomicReplace", normalized, true,
                $"sha256={upload.Sha256} size={upload.BytesTransferred}");
            return new AtomicFileReplaceResult(normalized, tempPath, existed ? backupPath : null,
                upload.BytesTransferred, upload.Sha256, true, false,
                existed ? "已替换原文件" : "已创建新文件");
        }
        catch (Exception ex)
        {
            try
            {
                await _protocol.DeleteAsync("fileservice/" + EscapePath(tempPath), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
            }

            RecordAudit("File", "AtomicReplace", normalized, false, RwsSecretRedactor.Redact(ex.Message));
            throw;
        }
        finally
        {
            if (backupLocal is not null)
            {
                try
                {
                    File.Delete(backupLocal);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>原子替换控制器文件（字节数组便捷重载）。</summary>
    public Task<AtomicFileReplaceResult> ReplaceFileAtomicallyAsync(string path, byte[] content,
        bool confirmOverwrite = false, FileTransferOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ReplaceFileAtomicallyAsync(path, new MemoryStream(content, writable: false), confirmOverwrite,
            options, ct);
    }

    /// <summary>删除文件（显式确认重载）。</summary>
    public async Task DeleteFileAsync(string path, bool confirmed, CancellationToken ct = default)
    {
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Delete);
        RwsFilePolicy.EnsureWriteConfirmation(confirmed, "删除文件", normalized, _options);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        await _protocol.DeleteAsync("fileservice/" + EscapePath(normalized), ct).ConfigureAwait(false);
        RecordAudit("File", "Delete", normalized, true);
    }

    private RwsTransferOptions BuildTransferOptions(FileTransferOptions? options)
    {
        var maxBytes = options?.MaxBytes ?? (_options.MaxFileBytes > 0 ? _options.MaxFileBytes : 0);
        if (maxBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxBytes 不能为负数");
        }

        return new RwsTransferOptions
        {
            Progress = options?.Progress,
            MaxBytes = maxBytes,
            AllowResume = options?.AllowResume ?? false,
            ExpectedSha256 = options?.ExpectedSha256,
            BufferSize = options?.BufferSize ??
                         (_options.FileTransferBufferSize > 0 ? _options.FileTransferBufferSize : 81920),
            Timeout = options?.Timeout
        };
    }

    private async Task EnsureOverwriteConfirmedAsync(string normalizedPath, bool confirmed, CancellationToken ct)
    {
        if (!_options.RequireFileWriteConfirmation || confirmed)
        {
            return;
        }

        if (await FileExistsAsync(normalizedPath, ct).ConfigureAwait(false))
        {
            throw RwsFilePolicy.Reject($"覆盖已有文件 {normalizedPath} 需要显式确认（ConfirmOverwrite=true）");
        }
    }

    private async Task<bool> FileExistsAsync(string normalizedPath, CancellationToken ct)
    {
        try
        {
            await GetFileMetadataAsync(normalizedPath, ct).ConfigureAwait(false);
            return true;
        }
        catch (RwsException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private async Task<FileTransferResult> UploadStreamCoreAsync(string normalizedPath, Stream source,
        FileTransferOptions? options, CancellationToken ct)
    {
        var transfer = BuildTransferOptions(options);
        if (source.CanSeek && transfer.MaxBytes > 0 &&
            source.Length - source.Position > transfer.MaxBytes)
        {
            throw RwsFilePolicy.Reject($"文件大小超过限制 {transfer.MaxBytes} 字节：{normalizedPath}");
        }

        var result = await _protocol
            .UploadFromStreamAsync("fileservice/" + EscapePath(normalizedPath), source, transfer, ct)
            .ConfigureAwait(false);
        return new FileTransferResult(normalizedPath, result.BytesTransferred, result.TotalBytes, false,
            result.Sha256, result.ETag);
    }

    private Task RenameFileCoreAsync(string path, string newName, CancellationToken ct)
    {
        var source = "fileservice/" + EscapePath(path);
        if (IsRws2Family)
        {
            var form = new Dictionary<string, string> { ["fs-newname"] = newName };
            return _protocol.PostAsync(source + "/rename", form, ct);
        }

        var rws1Form = new Dictionary<string, string>
        {
            ["fs-action"] = "rename",
            ["fs-newname"] = newName
        };
        return _protocol.PostAsync(source, rws1Form, ct);
    }
}
