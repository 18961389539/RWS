using Xunit;

namespace Abb.Rws.Client.IntegrationTests;

/// <summary>
/// 虚拟控制器 / 真机只读集成测试。仅当设置环境变量 RWS_VC_HOST 时执行，否则直接返回。
/// 可选环境变量：RWS_VC_PORT、RWS_VC_USER、RWS_VC_PASSWORD、RWS_VC_VERSION（Rws1/Rws2/Rws21/Auto）、
/// RWS_VC_HTTPS（true/false）。
/// </summary>
public class VirtualControllerReadOnlyTests
{
    private static RwsClientOptions? TryBuildOptions()
    {
        var host = Environment.GetEnvironmentVariable("RWS_VC_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var options = new RwsClientOptions
        {
            Host = host,
            Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
            Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
            OperationMode = RwsOperationMode.ReadOnly,
            EnforceOperationChecks = true
        };
        if (int.TryParse(Environment.GetEnvironmentVariable("RWS_VC_PORT"), out var port))
        {
            options.Port = port;
        }

        var https = Environment.GetEnvironmentVariable("RWS_VC_HTTPS");
        if (bool.TryParse(https, out var useHttps))
        {
            options.UseHttps = useHttps;
        }

        options.Version = Environment.GetEnvironmentVariable("RWS_VC_VERSION")?.ToLowerInvariant() switch
        {
            "rws1" => RwsProtocolVersion.Rws1,
            "rws2" => RwsProtocolVersion.Rws2,
            "rws21" => RwsProtocolVersion.Rws21,
            _ => RwsProtocolVersion.Auto
        };
        return options;
    }

    [Fact]
    public async Task Connect_ReadSystemInfoAndState_OnVirtualController()
    {
        var options = TryBuildOptions();
        if (options is null)
        {
            return;
        }

        var result = await RwsClient.ConnectWithDiagnosticsAsync(options);
        using var client = result.Client;

        Assert.True(client.IsConnected);
        Assert.NotEmpty(result.Attempts);
        var system = await client.GetSystemInfoAsync();
        Assert.False(string.IsNullOrEmpty(system.Name));

        var status = await client.GetControllerStatusAsync();
        Assert.NotNull(status.RawControllerState);

        var modules = await client.GetRapidModulesAsync();
        Assert.NotNull(modules);

        var devices = await client.GetDeviceTreeAsync(maxDepth: 2);
        Assert.NotNull(devices.Roots);

        // 只读模式下写操作必须被客户端拒绝
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetSpeedRatioAsync(50));
    }
}

/// <summary>
/// 危险操作集成测试：必须同时设置 RWS_VC_HOST 与 RWS_ALLOW_DANGEROUS_TESTS=1 才会执行。
/// </summary>
public class VirtualControllerDangerousTests
{
    [Fact]
    public async Task ValidateOperation_And_ExecutePanelCommand_OnVirtualController()
    {
        var host = Environment.GetEnvironmentVariable("RWS_VC_HOST");
        var allow = Environment.GetEnvironmentVariable("RWS_ALLOW_DANGEROUS_TESTS") == "1";
        if (string.IsNullOrWhiteSpace(host) || !allow)
        {
            return;
        }

        var options = new RwsClientOptions
        {
            Host = host,
            Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
            Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
            AllowAllDangerousOperations = true,
            EnforceOperationChecks = true
        };
        if (int.TryParse(Environment.GetEnvironmentVariable("RWS_VC_PORT"), out var port))
        {
            options.Port = port;
        }

        var https = Environment.GetEnvironmentVariable("RWS_VC_HTTPS");
        if (bool.TryParse(https, out var useHttps))
        {
            options.UseHttps = useHttps;
        }

        using var client = await RwsClient.ConnectAsync(options);
        var validation = await client.ValidateOperationAsync(RwsOperationType.ControllerControl);
        Assert.NotNull(validation.Checks);

        var currentSpeed = await client.GetSpeedRatioAsync();
        var command = PanelCommand.SetSpeedRatio(currentSpeed);
        var result = await client.ExecutePanelCommandAsync(command);
        Assert.NotNull(result.Message);
    }
}
