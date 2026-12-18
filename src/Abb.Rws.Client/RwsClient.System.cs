using System.Collections.Concurrent;
using System.Globalization;

namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    private readonly ConcurrentDictionary<string, (object Value, DateTimeOffset ExpiresAt)> _systemInfoCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _systemInfoCacheLock = new(1, 1);

    /// <summary>读取控制器系统信息（名称、RobotWare 版本等）。默认按 SystemInfoCacheDuration 缓存。</summary>
    public Task<RwsSystemInfo> GetSystemInfoAsync(CancellationToken ct = default) =>
        GetCachedSystemInfoAsync("system", async () =>
        {
            var result = await _protocol.GetAsync("rw/system", ct).ConfigureAwait(false);
            var item = result.First();
            // 兼容两种响应形态：单个条目包含全部属性，或每个属性一个条目。
            string? Get(string key) =>
                item.Value(key) ?? result.Items.Select(i => i.Value(key)).FirstOrDefault(v => v is not null);
            return new RwsSystemInfo(
                Get("name") ?? string.Empty,
                (int)ParseDoubleOrZero(Get("major")),
                (int)ParseDoubleOrZero(Get("minor")),
                (int)ParseDoubleOrZero(Get("build")),
                (int)ParseDoubleOrZero(Get("revision")),
                Get("title") ?? string.Empty,
                Get("type") ?? string.Empty,
                Get("description") ?? string.Empty,
                Get("date") ?? string.Empty,
                ParseInt(Get("sub-revision")),
                Get("buildtag"),
                ParseInt(Get("robapi-compatibility-revision")),
                Get("rwversion"),
                Get("sysid"),
                Get("starttm"),
                Get("rwversionname"),
                Get("rwdistributionversion"));
        }, ct);

    /// <summary>读取机器人型号。</summary>
    public Task<string> GetRobotTypeAsync(CancellationToken ct = default) =>
        GetCachedSystemInfoAsync("robottype", async () =>
        {
            var item = (await _protocol.GetAsync("rw/system/robottype", ct).ConfigureAwait(false)).First();
            return item.Value("robot-type") ?? item.Title ?? string.Empty;
        }, ct);

    /// <summary>读取已安装的 RobotWare 选项。</summary>
    public Task<IReadOnlyList<string>> GetOptionsAsync(CancellationToken ct = default) =>
        GetCachedSystemInfoAsync<IReadOnlyList<string>>("options", async () =>
        {
            var result = await _protocol.GetAsync("rw/system/options", ct).ConfigureAwait(false);
            return result.Items.Select(i => i.Value("option") ?? i.Title ?? string.Empty).ToList();
        }, ct);

    /// <summary>读取许可证编号。</summary>
    public Task<string> GetLicenseAsync(CancellationToken ct = default) =>
        GetCachedSystemInfoAsync("license", async () =>
        {
            var item = (await _protocol.GetAsync("rw/system/license", ct).ConfigureAwait(false)).First();
            return item.Value("license") ?? item.Title ?? string.Empty;
        }, ct);

    /// <summary>清空系统信息缓存并重新读取系统信息。</summary>
    public Task<RwsSystemInfo> RefreshSystemInfoAsync(CancellationToken ct = default)
    {
        _systemInfoCache.Clear();
        return GetSystemInfoAsync(ct);
    }

    /// <summary>清空系统信息缓存（不发起请求）。</summary>
    public void ClearSystemInfoCache() => _systemInfoCache.Clear();

    private async Task<T> GetCachedSystemInfoAsync<T>(string key, Func<Task<T>> loader,
        CancellationToken ct = default)
    {
        var duration = _options.SystemInfoCacheDuration;
        if (duration > TimeSpan.Zero &&
            _systemInfoCache.TryGetValue(key, out var entry) &&
            entry.ExpiresAt > DateTimeOffset.UtcNow &&
            entry.Value is T cached)
        {
            return cached;
        }

        await _systemInfoCacheLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (duration > TimeSpan.Zero &&
                _systemInfoCache.TryGetValue(key, out entry) &&
                entry.ExpiresAt > DateTimeOffset.UtcNow &&
                entry.Value is T cachedAgain)
            {
                return cachedAgain;
            }

            var value = await loader().ConfigureAwait(false);
            if (duration > TimeSpan.Zero)
            {
                _systemInfoCache[key] = (value!, DateTimeOffset.UtcNow + duration);
            }

            return value;
        }
        finally
        {
            _systemInfoCacheLock.Release();
        }
    }

    private static double ParseDoubleOrZero(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
