namespace Abb.Rws.Client;

/// <summary>流式传输选项。</summary>
public sealed class RwsTransferOptions
{
    /// <summary>进度回调（已传输字节数、总字节数）。</summary>
    public IProgress<FileTransferProgress>? Progress { get; set; }

    /// <summary>最大允许字节数（0 表示使用客户端 MaxFileBytes 或不限制）。</summary>
    public long MaxBytes { get; set; }

    /// <summary>是否允许断点续传（下载）。</summary>
    public bool AllowResume { get; set; }

    /// <summary>下载起始偏移；为空时根据目标流位置自动判断。</summary>
    public long? ResumeOffset { get; set; }

    /// <summary>自定义 Accept 头。</summary>
    public string? Accept { get; set; }

    /// <summary>单次传输超时。</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>期望的 SHA-256 哈希（十六进制）；非空时传输完成后校验。</summary>
    public string? ExpectedSha256 { get; set; }

    /// <summary>缓冲区大小。</summary>
    public int BufferSize { get; set; } = 81920;
}

/// <summary>文件传输进度。</summary>
public sealed record FileTransferProgress(long BytesTransferred, long? TotalBytes)
{
    public double? Percentage => TotalBytes is > 0 ? Math.Round(BytesTransferred * 100d / TotalBytes.Value, 2) : null;
}

/// <summary>流式传输结果。</summary>
public sealed record RwsTransferResult(
    long BytesTransferred,
    long? TotalBytes,
    bool Resumed,
    string? ETag,
    string? Sha256);
