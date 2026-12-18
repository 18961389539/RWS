using System.Net;
using Abb.Rws.Client;
using Abb.Rws.Client.Internal;

namespace Abb.Rws.Client.UnitTests;

internal static class FakeResult
{
    public static RwsResult Items(params RwsItem[] items)
    {
        var result = new RwsResult();
        result.Items.AddRange(items);
        return result;
    }

    public static RwsItem Item(string? title, params (string Key, string Value)[] values)
    {
        var item = new RwsItem { Title = title };
        foreach (var (key, value) in values)
        {
            item.Values[key] = value;
        }

        return item;
    }

    public static RwsResult Single(string? title, params (string Key, string Value)[] values) =>
        Items(Item(title, values));
}

internal sealed class FakeRwsProtocol : IRwsProtocol
{
    public RwsProtocolVersion Version { get; set; } = RwsProtocolVersion.Rws2;

    public Uri BaseUri { get; set; } = new("https://127.0.0.1:443/");

    public string? ApiVersion => Version == RwsProtocolVersion.Rws1 ? null : "2.0";

    public CookieContainer Cookies { get; } = new();

    public RwsCertificateInfo? LastCertificate => null;

    public event Action<RwsRequestInfo>? RequestCompleted;

    public event Action<RwsCertificateInfo>? CertificateChanged
    {
        add { }
        remove { }
    }

    public string ControllerState { get; set; } = "motoron";

    public string OperationMode { get; set; } = "AUTO";

    public string SpeedRatio { get; set; } = "50";

    public string ExecState { get; set; } = "stopped";

    public string Cycle { get; set; } = "forever";

    public string MastershipState { get; set; } = "remote";

    public string EnableRequest { get; set; } = "enabled";

    public string MechUnitMode { get; set; } = "Activated";

    public string CurrentUser { get; set; } = "Default User";

    public HashSet<string> Grants { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        RwsGrants.RemoteModifyInManual, RwsGrants.RemoteModifyInAuto, RwsGrants.RemoteStartStopInAuto,
        RwsGrants.EditRapid, RwsGrants.EditConfiguration, RwsGrants.AccessSafety, RwsGrants.Backup,
        RwsGrants.FileAccess, RwsGrants.Calibration, RwsGrants.Admin
    };

    public List<(string Method, string Resource, IReadOnlyDictionary<string, string>? Form, string? RawBody)>
        Requests { get; } = [];

    public Dictionary<string, Func<RwsResult>> GetHandlers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Func<string, IReadOnlyDictionary<string, string>?, RwsResult>? OnPost { get; set; }

    public Func<string, string, RwsResult>? OnPostRaw { get; set; }

    public Func<string, byte[], RwsResult>? OnPutBytes { get; set; }

    public Func<string, byte[]>? OnGetBytes { get; set; }

    public List<(string Resource, IReadOnlyDictionary<string, string>? Form)> Writes => Requests
        .Where(request => request.Method is "POST" or "PUT" or "DELETE")
        .Select(request => (request.Resource, request.Form))
        .ToList();

    public string? CreateWebSocketAuthorization(Uri uri) => null;

    public Task<RwsResult> GetAsync(string resource, CancellationToken ct = default) =>
        GetAsync(resource, null, ct);

    public Task<RwsResult> GetAsync(string resource, string? accept, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(("GET", resource, null, null));
        var result = ResolveGet(resource);
        RequestCompleted?.Invoke(new RwsRequestInfo("GET", resource, 200, TimeSpan.Zero, true));
        return Task.FromResult(result);
    }

    public Task<RwsOptionsResult> OptionsAsync(string resource, CancellationToken ct = default)
    {
        Requests.Add(("OPTIONS", resource, null, null));
        return Task.FromResult(new RwsOptionsResult(["GET", "POST"], null));
    }

    public Task<RwsResult> PostAsync(string resource, IReadOnlyDictionary<string, string>? form,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(("POST", resource, form, null));
        return Task.FromResult(OnPost?.Invoke(resource, form) ?? FakeResult.Items());
    }

    public Task<RwsResult> PostRawAsync(string resource, string body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(("POST", resource, null, body));
        return Task.FromResult(OnPostRaw?.Invoke(resource, body) ?? FakeResult.Items());
    }

    public Task<RwsResult> PutFormAsync(string resource, IReadOnlyDictionary<string, string> form,
        CancellationToken ct = default)
    {
        Requests.Add(("PUT", resource, form, null));
        return Task.FromResult(FakeResult.Items());
    }

    public Task<RwsFileMetadata> HeadAsync(string resource, CancellationToken ct = default) =>
        Task.FromResult(new RwsFileMetadata(null, null, null, null));

    public Task<byte[]> GetBytesAsync(string resource, CancellationToken ct = default) =>
        GetBytesAsync(resource, null, ct);

    public Task<byte[]> GetBytesAsync(string resource, string? accept, CancellationToken ct = default)
    {
        Requests.Add(("GETBYTES", resource, null, null));
        return Task.FromResult(OnGetBytes?.Invoke(resource) ?? []);
    }

    public Task PutBytesAsync(string resource, byte[] data, CancellationToken ct = default)
    {
        Requests.Add(("PUT", resource, null, $"bytes:{data.Length}"));
        OnPutBytes?.Invoke(resource, data);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string resource, CancellationToken ct = default)
    {
        Requests.Add(("DELETE", resource, null, null));
        return Task.CompletedTask;
    }

    public async Task<RwsTransferResult> DownloadToStreamAsync(string resource, Stream destination,
        RwsTransferOptions options, CancellationToken ct = default)
    {
        Requests.Add(("DOWNLOAD", resource, null, null));
        var bytes = OnGetBytes?.Invoke(resource) ?? [];
        await destination.WriteAsync(bytes, ct).ConfigureAwait(false);
        return new RwsTransferResult(bytes.Length, bytes.Length, false, null, null);
    }

    public async Task<RwsTransferResult> UploadFromStreamAsync(string resource, Stream source,
        RwsTransferOptions options, CancellationToken ct = default)
    {
        Requests.Add(("UPLOAD", resource, null, null));
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
        OnPutBytes?.Invoke(resource, buffer.ToArray());
        return new RwsTransferResult(buffer.Length, buffer.Length, false, null, null);
    }

    public void Dispose()
    {
    }

    private RwsResult ResolveGet(string resource)
    {
        if (GetHandlers.TryGetValue(resource, out var handler))
        {
            return handler();
        }

        var path = resource.Split('?')[0];
        if (GetHandlers.TryGetValue(path, out handler))
        {
            return handler();
        }

        return DefaultGet(path);
    }

    private RwsResult DefaultGet(string path)
    {
        if (path is "rw/panel/ctrl-state" or "rw/panel/ctrlstate")
        {
            return FakeResult.Single("ctrl-state", ("ctrlstate", ControllerState));
        }

        if (path == "rw/panel/opmode")
        {
            return FakeResult.Single("opmode", ("opmode", OperationMode));
        }

        if (path == "rw/panel/speedratio")
        {
            return FakeResult.Single("speedratio", ("speedratio", SpeedRatio));
        }

        if (path == "rw/panel/enreq")
        {
            return FakeResult.Single("enreq", ("enreq", EnableRequest));
        }

        if (path == "rw/rapid/execution")
        {
            return FakeResult.Single("execution", ("ctrlexecstate", ExecState), ("cycle", Cycle));
        }

        if (path.StartsWith("rw/motionsystem/mechunits/", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith("/coll-pred-model", StringComparison.OrdinalIgnoreCase))
        {
            return FakeResult.Single("model", ("model-name", "Default"), ("initialized-flag", "TRUE"));
        }

        if (path.StartsWith("rw/motionsystem/mechunits/", StringComparison.OrdinalIgnoreCase))
        {
            return FakeResult.Single("ROB_1", ("type", "IRB"), ("mode", MechUnitMode),
                ("tool-name", "tool0"), ("wobj-name", "wobj0"), ("payload-name", "load0"),
                ("axes", "6"), ("status", "Activated"));
        }

        if (path == "rw/motionsystem/collisionprediction")
        {
            return FakeResult.Single("collision-prediction-mode",
                ("collision-prediction-mode-enabled", "false"));
        }

        if (path.StartsWith("rw/mastership/", StringComparison.OrdinalIgnoreCase))
        {
            return FakeResult.Single("mastership", ("mastership", MastershipState));
        }

        if (path == "users/login-info")
        {
            return FakeResult.Single("login-info", ("user-name", CurrentUser),
                ("user-locale", "en"), ("user-application", "RWS"));
        }

        if (path is "uas/user/grants" or "users/grants")
        {
            return FakeResult.Items(Grants.Select(grant => FakeResult.Item(grant, ("grantname", grant))).ToArray());
        }

        if (path == "rw/rapid/tasks/T_ROB1/pcp")
        {
            return FakeResult.Single("progpointer", ("modulename", "MainModule"),
                ("routinename", "main"), ("beginposition", "1"), ("endposition", "10"),
                ("changecount", "1"));
        }

        if (path == "rw/rapid/tasks/T_ROB1/program/builderror")
        {
            return FakeResult.Items();
        }

        if (path == "rw/rapid/tasks/T_ROB1/modules")
        {
            return FakeResult.Items(FakeResult.Item("MainModule", ("name", "MainModule"),
                ("type", "Program"), ("filename", "MainModule.mod")));
        }

        if (path.StartsWith("rw/rapid/tasks/", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith("/modules/MainModule/text", StringComparison.OrdinalIgnoreCase))
        {
            return FakeResult.Single("module-text", ("module-text", "MODULE MainModule\nENDMODULE\n"));
        }

        if (path.StartsWith("rw/elog/", StringComparison.OrdinalIgnoreCase))
        {
            return FakeResult.Items();
        }

        if (path == "rw/system")
        {
            return FakeResult.Single("system", ("name", "Controller"), ("major", "7"), ("minor", "21"),
                ("build", "502"), ("revision", "0"));
        }

        return FakeResult.Items();
    }
}
