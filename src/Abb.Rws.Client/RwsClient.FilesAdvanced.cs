namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    /// <summary>列出文件服务卷。</summary>
    public async Task<IReadOnlyList<FileVolumeInfo>> ListFileVolumesAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("fileservice", ct).ConfigureAwait(false);
        return result.Items.Select(item => new FileVolumeInfo(
            item.Title ?? item.Value("name") ?? string.Empty,
            item.Type)).ToList();
    }

    /// <summary>读取文件元数据（长度等）。基于父目录列表，避免 fileservice HEAD 406。</summary>
    public async Task<RwsFileMetadata> GetFileMetadataAsync(string path, CancellationToken ct = default)
    {
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Read);
        var trimmed = normalized.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        if (slash <= 0 || slash == trimmed.Length - 1)
        {
            throw new ArgumentException("需要文件路径，例如 $HOME/file.txt", nameof(path));
        }

        var parent = trimmed[..slash];
        var name = trimmed[(slash + 1)..];
        var files = await ListFilesAsync(parent, ct).ConfigureAwait(false);
        var file = files.FirstOrDefault(f => f.Name == name);
        if (file is null)
        {
            throw new RwsException($"文件不存在：{path}");
        }

        return new RwsFileMetadata(file.Size, null, null, null);
    }

    /// <summary>在指定目录下创建子目录。需要 FileWrite 授权。</summary>
    public async Task CreateDirectoryAsync(string parentPath, string name, CancellationToken ct = default)
    {
        ValidateChildName(name);
        var normalizedParent = RwsFilePolicy.Validate(parentPath, _options, FileAccessKind.CreateDirectory);
        var target = RwsFilePolicy.Validate($"{normalizedParent.TrimEnd('/')}/{name}", _options,
            FileAccessKind.CreateDirectory);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        var parent = "fileservice/" + EscapePath(normalizedParent);
        if (IsRws2Family)
        {
            var form = new Dictionary<string, string> { ["fs-newname"] = name };
            await _protocol.PostAsync(parent + "/create", form, ct).ConfigureAwait(false);
        }
        else
        {
            var rws1Form = new Dictionary<string, string>
            {
                ["fs-action"] = "create",
                ["fs-newname"] = name
            };
            await _protocol.PostAsync(parent, rws1Form, ct).ConfigureAwait(false);
        }

        RecordAudit("File", "CreateDirectory", target, true);
    }

    /// <summary>在同一目录内复制文件。需要 FileWrite 授权。</summary>
    public Task CopyFileAsync(string sourcePath, string newName, bool overwrite = false,
        CancellationToken ct = default) => CopyFileAsync(sourcePath, newName, overwrite, confirmed: false, ct);

    /// <summary>在同一目录内复制文件（显式确认重载）。</summary>
    public async Task CopyFileAsync(string sourcePath, string newName, bool overwrite, bool confirmed,
        CancellationToken ct = default)
    {
        ValidateChildName(newName);
        var normalized = RwsFilePolicy.Validate(sourcePath, _options, FileAccessKind.Copy);
        var slash = normalized.LastIndexOf('/');
        var target = slash > 0 ? $"{normalized[..slash]}/{newName}" : newName;
        RwsFilePolicy.Validate(target, _options, FileAccessKind.Copy);
        if (overwrite)
        {
            RwsFilePolicy.EnsureWriteConfirmation(confirmed, "覆盖复制", target, _options);
        }

        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        var source = "fileservice/" + EscapePath(normalized);
        if (IsRws2Family)
        {
            var form = new Dictionary<string, string>
            {
                ["fs-newname"] = newName,
                ["fs-overwrite"] = overwrite ? "true" : "false"
            };
            await _protocol.PostAsync(source + "/copy", form, ct).ConfigureAwait(false);
        }
        else
        {
            var rws1Form = new Dictionary<string, string>
            {
                ["fs-action"] = "copy",
                ["fs-newname"] = newName
            };
            await _protocol.PostAsync(source, rws1Form, ct).ConfigureAwait(false);
        }

        RecordAudit("File", "Copy", normalized, true, $"-> {newName}");
    }

    /// <summary>在同一目录内重命名文件。需要 FileWrite 授权。</summary>
    public Task RenameFileAsync(string path, string newName, CancellationToken ct = default) =>
        RenameFileAsync(path, newName, confirmed: false, ct);

    /// <summary>在同一目录内重命名文件（显式确认重载）。</summary>
    public async Task RenameFileAsync(string path, string newName, bool confirmed,
        CancellationToken ct = default)
    {
        ValidateChildName(newName);
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Rename);
        RwsFilePolicy.EnsureWriteConfirmation(confirmed, "重命名", normalized, _options);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        await RenameFileCoreAsync(normalized, newName, ct).ConfigureAwait(false);
        RecordAudit("File", "Rename", normalized, true, $"-> {newName}");
    }

    /// <summary>删除目录。需要 FileWrite 授权。</summary>
    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) =>
        DeleteDirectoryAsync(path, confirmed: false, ct);

    /// <summary>删除目录（显式确认重载）。</summary>
    public async Task DeleteDirectoryAsync(string path, bool confirmed, CancellationToken ct = default)
    {
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Delete);
        RwsFilePolicy.EnsureWriteConfirmation(confirmed, "删除目录", normalized, _options);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        await _protocol.DeleteAsync("fileservice/" + EscapePath(normalized), ct).ConfigureAwait(false);
        RecordAudit("File", "DeleteDirectory", normalized, true);
    }

    private static void ValidateChildName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\') ||
            name is "." or "..")
        {
            throw RwsFilePolicy.Reject($"非法文件名：{name}");
        }
    }
}
