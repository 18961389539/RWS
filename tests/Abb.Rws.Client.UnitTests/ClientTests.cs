using Xunit;

namespace Abb.Rws.Client.UnitTests;

public class ClientSafetyTests
{
    [Fact]
    public async Task DefaultOptions_AreReadOnly_AndBlockAllWrites()
    {
        var fake = new FakeRwsProtocol();
        var client = RwsClient.CreateForTesting(fake);

        Assert.Equal(RwsOperationMode.ReadOnly, client.Options.OperationMode);
        Assert.False(client.Options.AllowMotion);

        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetSpeedRatioAsync(50));
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetRapidVariableAsync("MainModule/count", "2"));
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetDigitalIoAsync("DO_1", true));
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.StartAsync());
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.RestartControllerAsync());
        Assert.Empty(fake.Writes);
    }

    [Fact]
    public async Task AuthorizedWrite_PassesValidationAndSendsRequest()
    {
        var fake = new FakeRwsProtocol();
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        await client.SetSpeedRatioAsync(60);

        Assert.Contains(fake.Writes, write => write.Resource.Contains("speedratio"));
    }

    [Fact]
    public async Task ValidateOperation_MotionRequiresManualModeAndMotorsOn()
    {
        var fake = new FakeRwsProtocol { OperationMode = "AUTO" };
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        var autoResult = await client.ValidateOperationAsync(RwsOperationType.Motion);
        Assert.False(autoResult.Allowed);
        Assert.Contains(autoResult.FailedChecks, check => check.Name == "ManualMode");

        fake.OperationMode = "MANR";
        fake.ControllerState = "motoroff";
        var motorOffResult = await client.ValidateOperationAsync(RwsOperationType.Motion);
        Assert.False(motorOffResult.Allowed);
        Assert.Contains(motorOffResult.FailedChecks, check => check.Name == "MotorsOn");

        fake.ControllerState = "motoron";
        var allowedResult = await client.ValidateOperationAsync(RwsOperationType.Motion);
        Assert.True(allowedResult.Allowed,
            string.Join(";", allowedResult.FailedChecks.Select(check => $"{check.Name}:{check.Detail}")));
    }

    [Fact]
    public async Task ValidateOperation_RapidStartRequiresAutoStoppedAndGrant()
    {
        var fake = new FakeRwsProtocol { OperationMode = "MANR", ExecState = "running" };
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        var result = await client.ValidateOperationAsync(RwsOperationType.RapidStart);
        Assert.False(result.Allowed);
        Assert.Contains(result.FailedChecks, check => check.Name == "AutoMode");
        Assert.Contains(result.FailedChecks, check => check.Name == "ProgramNotRunning");

        fake.OperationMode = "AUTO";
        fake.ExecState = "stopped";
        fake.Grants.Remove(RwsGrants.RemoteStartStopInAuto);
        var missingGrant = await client.ValidateOperationAsync(RwsOperationType.RapidStart);
        Assert.False(missingGrant.Allowed);
        Assert.Contains(missingGrant.FailedChecks,
            check => check.Name.StartsWith("Grant:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AdminClient_RequiresExplicitScopeAndConfirmation()
    {
        var fake = new FakeRwsProtocol();
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        Assert.Throws<RwsOperationRejectedException>(() =>
            RwsAdminClient.Create(client, new RwsAdminOptions()));
        Assert.Throws<RwsOperationRejectedException>(() =>
            RwsAdminClient.Create(client, new RwsAdminOptions { Scope = RwsAdminScope.SafetyOperations }));

        var admin = RwsAdminClient.Create(client, new RwsAdminOptions
        {
            Scope = RwsAdminScope.ControllerRestart | RwsAdminScope.SafetyOperations,
            ConfirmDangerousOperations = true
        });
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => admin.CreateBackupAsync("$HOME/backup"));
        await admin.RestartControllerAsync("restart");
        Assert.Contains(fake.Writes, write => write.Resource == "ctrl");

        Assert.Throws<RwsOperationRejectedException>(() => RwsSafetyAdminClient.Create(client, false));
        fake.GetHandlers["ctrl/safety/mode"] = () =>
            FakeResult.Single("mode", ("safetymode", "SafetyStop"), ("userdata", "1"));
        var safetyAdmin = RwsSafetyAdminClient.Create(client, true);
        var safetyMode = await safetyAdmin.GetSafetyModeAsync();
        Assert.Equal("SafetyStop", safetyMode.Mode);
    }

    [Fact]
    public async Task PanelCommand_ExecutesAndReportsRejections()
    {
        var fake = new FakeRwsProtocol { ControllerState = "motoroff" };
        var readOnlyClient = RwsClient.CreateForTesting(fake);
        var rejected = await readOnlyClient.ExecutePanelCommandAsync(PanelCommand.MotorOn());
        Assert.False(rejected.Accepted);
        Assert.Equal(PanelCommandState.Rejected, rejected.State);

        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });
        var result = await client.ExecutePanelCommandAsync(PanelCommand.MotorOn());
        Assert.True(result.Completed, result.Message);
        Assert.Equal(PanelCommandState.Completed, result.State);
        Assert.Contains(fake.Writes,
            write => write.Resource.Contains("ctrl-state") || write.Resource.Contains("ctrlstate"));

        var status = await client.GetPanelStatusAsync();
        Assert.Equal(ControllerState.MotorOff, status.ControllerState);
    }

    [Fact]
    public async Task PanelLanguage_TracksWrittenValueAndMapsEnum()
    {
        var fake = new FakeRwsProtocol();
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        await client.SetPanelLanguageAsync(PanelLanguage.ChineseSimplified);

        Assert.Equal("zh", client.LastPanelLanguageCode);
        Assert.Equal(PanelLanguage.ChineseSimplified, client.LastPanelLanguage);
        Assert.Contains(fake.Writes, write => write.Resource == "rw/panel/lang");
        Assert.Equal(11, RwsClient.PanelLanguages.Count);
    }
}

public class IoAndDeviceTests
{
    private static FakeRwsProtocol CreateIoProtocol()
    {
        var fake = new FakeRwsProtocol();
        fake.GetHandlers["rw/iosystem/signals/Local/DRV_1/DO_1"] = () =>
            FakeResult.Single("DO_1", ("name", "DO_1"), ("type", "DO"), ("lvalue", "0"), ("lstate", "normal"));
        fake.GetHandlers["rw/iosystem/signals/Local/DRV_1/DO_1/config"] = () =>
            FakeResult.Single("config", ("type", "DO"), ("writeaccess", "RW"), ("min", "0"), ("max", "1"));
        fake.GetHandlers["rw/iosystem/signals/Local/DRV_1/SAFE_1"] = () =>
            FakeResult.Single("SAFE_1", ("name", "SAFE_1"), ("type", "DO"), ("lvalue", "0"));
        fake.GetHandlers["rw/iosystem/signals/Local/DRV_1/SAFE_1/config"] = () =>
            FakeResult.Single("config", ("type", "DO"), ("writeaccess", "RW"), ("safety", "safety"));
        fake.GetHandlers["rw/iosystem/signals/Local/DRV_1/DI_1"] = () =>
            FakeResult.Single("DI_1", ("name", "DI_1"), ("type", "DI"), ("lvalue", "1"));
        fake.GetHandlers["rw/iosystem/signals/Local/DRV_1/DI_1/config"] = () =>
            FakeResult.Single("config", ("type", "DI"), ("writeaccess", "RO"));
        return fake;
    }

    [Fact]
    public async Task SignalDescriptor_AndGenericIo_ApplyWritePrechecks()
    {
        var fake = CreateIoProtocol();
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        var descriptor = await client.GetSignalDescriptorAsync("DO_1");
        Assert.Equal(AbbSignalKind.Digital, descriptor.Kind);
        Assert.Equal(SignalDirection.Output, descriptor.Direction);
        Assert.True(descriptor.CanWrite);
        Assert.Equal(1d, descriptor.Maximum);
        Assert.False(await client.GetSignalValueAsync<bool>("DO_1"));

        await client.SetSignalValueAsync("DO_1", true);
        Assert.Contains(fake.Writes, write => write.Resource.Contains("DO_1/set-value"));

        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetSignalValueAsync("DO_1", 5));
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetSignalValueAsync("SAFE_1", true));
        await Assert.ThrowsAsync<RwsOperationRejectedException>(() => client.SetSignalValueAsync("DI_1", false));
    }

    [Fact]
    public async Task BatchIo_ReturnsPerSignalResults()
    {
        var fake = CreateIoProtocol();
        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });

        var reads = await client.ReadSignalsAsync([new SignalAddress("DO_1"), new SignalAddress("MISSING")]);
        Assert.True(reads[0].Success);
        Assert.False(reads[1].Success);

        var writes = await client.WriteSignalsAsync([
            SignalWriteRequest.Digital("DO_1", true),
            SignalWriteRequest.Digital("SAFE_1", true)
        ]);
        Assert.True(writes[0].Success);
        Assert.False(writes[1].Success);
    }

    [Fact]
    public async Task DeviceTree_IsRecursiveCachedAndAnalyzesCapabilities()
    {
        var fake = new FakeRwsProtocol();
        fake.GetHandlers["rw/devices"] = () => FakeResult.Items(
            new Abb.Rws.Client.Internal.RwsItem
            {
                Type = "dev-id-li",
                Title = "HW_DEVICES"
            });
        fake.GetHandlers["rw/devices/HW_DEVICES"] = () => FakeResult.Items(
            new Abb.Rws.Client.Internal.RwsItem { Type = "dev-id-li", Title = "IO_SYSTEM" },
            new Abb.Rws.Client.Internal.RwsItem
            {
                Type = "dev-prop", Title = "type",
                Values = { ["name"] = "type", ["value"] = "hw-device" }
            },
            new Abb.Rws.Client.Internal.RwsItem
            {
                Type = "dev-prop", Title = "name",
                Values = { ["name"] = "name", ["value"] = "HW_DEVICES" }
            });
        fake.GetHandlers["rw/devices/HW_DEVICES/IO_SYSTEM"] = () => FakeResult.Items(
            new Abb.Rws.Client.Internal.RwsItem { Type = "dev-id-li", Title = "PROFINET_1" });

        var client = RwsClient.CreateForTesting(fake);
        var tree = await client.GetDeviceTreeAsync(maxDepth: 3);

        Assert.Single(tree.Roots);
        Assert.Equal("HW_DEVICES", tree.Roots[0].Name);
        Assert.Equal("IO_SYSTEM", tree.Roots[0].Children[0].Name);
        Assert.Equal("PROFINET_1", tree.Roots[0].Children[0].Children[0].Name);
        Assert.True(tree.Roots[0].Children[0].Capabilities.HasFlag(RwsDeviceCapabilities.Writable));
        Assert.True(tree.Roots[0].Children[0].Children[0].Capabilities.HasFlag(RwsDeviceCapabilities.Subscribable));

        var requestsBefore = fake.Requests.Count;
        var cached = await client.GetDeviceTreeAsync(maxDepth: 3);
        Assert.True(cached.FromCache);
        Assert.Equal(requestsBefore, fake.Requests.Count);
    }
}

public class CfgDipcUasAndMotionTests
{
    [Fact]
    public async Task CfgDiff_AndTransactionalApply_WithRollbackProtection()
    {
        var fake = new FakeRwsProtocol();
        fake.GetHandlers["rw/cfg/EIO/UnitType"] = () =>
            FakeResult.Single("type", ("cfg-no-of-attributes", "2"), ("cfg-no-of-instances", "1"));
        fake.GetHandlers["rw/cfg/EIO/UnitType/instances"] = () =>
            FakeResult.Items(FakeResult.Item("Inst1", ("name", "Inst1")));
        fake.GetHandlers["rw/cfg/EIO/UnitType/instances/Inst1"] = () =>
            FakeResult.Single("inst", ("Name", "old"), ("Value", "1"));

        var client = RwsClient.CreateForTesting(fake,
            new RwsClientOptions { AllowAllDangerousOperations = true });
        var desired = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["Inst1"] = new Dictionary<string, string> { ["Name"] = "new", ["Value"] = "1" }
        };

        var diff = await client.CompareCfgAsync("EIO", "UnitType", desired);
        Assert.True(diff.HasChanges);
        Assert.Equal(1, diff.ModifiedAttributes);
        Assert.True(diff.RequiresRestart);

        await Assert.ThrowsAsync<RwsOperationRejectedException>(() =>
            client.ApplyCfgChangesTransactionalAsync("EIO", "UnitType", desired));

        var applied = await client.ApplyCfgChangesTransactionalAsync("EIO", "UnitType", desired, confirmChanges: true);
        Assert.True(applied.Success);
        Assert.True(applied.Applied);
        Assert.Contains(fake.Requests, request => request.Method == "POST" && request.Resource.Contains("saveas"));
        Assert.Contains(fake.Requests, request =>
            request.Method == "POST" && request.Resource == "rw/cfg/EIO/UnitType/instances/Inst1");
    }

    [Fact]
    public async Task DipcQueue_ParsesCapacityAndState()
    {
        var fake = new FakeRwsProtocol();
        fake.GetHandlers["rw/dipc/my_queue"] = () => FakeResult.Single("queue",
            ("dipc-queue-name", "my_queue"), ("dipc-queue-size", "10"), ("dipc-max-msg-size", "100"),
            ("dipc-queue-count", "10"));
        var client = RwsClient.CreateForTesting(fake);

        var queue = await client.GetIpcQueueAsync("my_queue");

        Assert.Equal("my_queue", queue.Name);
        Assert.Equal(10, queue.Capacity);
        Assert.Equal(100, queue.MaxMessageLength);
        Assert.Equal(DipcQueueState.Full, queue.State);
        Assert.True(queue.IsFull);
    }

    [Fact]
    public async Task UasTemplate_CompareReportsMissingAndExtraGrants()
    {
        var fake = new FakeRwsProtocol();
        fake.GetHandlers["uas/roles/Operator/grants"] = () => FakeResult.Items(
            FakeResult.Item("UAS_REMOTE_MODIFY_IN_AUTO", ("grantname", "UAS_REMOTE_MODIFY_IN_AUTO")),
            FakeResult.Item("UAS_EXTRA", ("grantname", "UAS_EXTRA")));
        var client = RwsClient.CreateForTesting(fake);

        var result = await client.CompareUasRoleWithTemplateAsync("Operator", UasRoleTemplates.Operator);

        Assert.False(result.Compliant);
        Assert.Contains(RwsGrants.RemoteStartStopInAuto, result.MissingGrants);
        Assert.Contains("UAS_EXTRA", result.ExtraGrants);
        Assert.Equal(5, UasRoleTemplates.All.Count);
    }

    [Fact]
    public async Task JogSimulation_DoesNotSendMotionCommand()
    {
        var fake = new FakeRwsProtocol
        {
            OperationMode = "MANR",
            ControllerState = "motoron",
            ExecState = "stopped"
        };
        var client = RwsClient.CreateForTesting(fake, new RwsClientOptions
        {
            AllowAllDangerousOperations = true,
            MotionExecutionMode = MotionExecutionMode.Simulation
        });

        var result = await client.JogWithResultAsync("ROB_1", [1, 0, 0, 0, 0, 0]);

        Assert.True(result.Simulated);
        Assert.False(result.Executed);
        Assert.True(result.Safety.Safe,
            string.Join(";", result.Safety.FailedChecks.Select(check => $"{check.Name}:{check.Detail}")));
        Assert.DoesNotContain(fake.Requests, request => request.Method == "POST" && request.Resource.Contains("jog"));
        Assert.Equal("Jog", client.LastMotionExecution?.Operation);
    }

    [Fact]
    public async Task CalibrationSimulation_ValidatesPointsAndComputesDeviation()
    {
        var fake = new FakeRwsProtocol { OperationMode = "MANR", ControllerState = "motoroff" };
        var client = RwsClient.CreateForTesting(fake, new RwsClientOptions
        {
            AllowAllDangerousOperations = true,
            MotionExecutionMode = MotionExecutionMode.Simulation
        });
        var points = new List<double[]>
        {
            new double[] { 0, 0, 0, 1, 0, 0, 0, 0 },
            new double[] { 2, 0, 0, 1, 0, 0, 0, 0 },
            new double[] { 4, 0, 0, 1, 0, 0, 0, 0 }
        };

        var simulation = await client.SimulateCalibrationAsync("ROB_1", 0.1, points);
        Assert.True(simulation.Feasible,
            string.Join(";", simulation.Checks.Where(c => !c.Passed && !c.IsWarning).Select(c => $"{c.Name}:{c.Detail}")));
        Assert.Equal(2d, simulation.MeanPoint[0], 6);
        Assert.True(simulation.MaxDeviation > 1.9);

        var invalid = RwsClient.ValidateCalibrationPoints(0.1, new List<double[]> { new double[] { 1, 2, 3 } });
        Assert.False(invalid.Valid);

        var result = await client.CalibrateSingleUserLinWithRollbackAsync("ROB_1", 0.1, points, simulateOnly: true);
        Assert.True(result.Success);
        Assert.True(result.Simulated);
        Assert.NotNull(result.Backup);
    }

    [Fact]
    public async Task EventLogQuery_FiltersBySeverityTimeKeywordAndLatest()
    {
        var fake = new FakeRwsProtocol();
        var calls = 0;
        fake.GetHandlers["rw/elog/0"] = () =>
        {
            // 每页 3 条：第一次返回 3 条，第二次返回空页表示结束
            calls++;
            if (calls % 2 == 0)
            {
                return FakeResult.Items();
            }

            return FakeResult.Items(
                FakeResult.Item("elog/0/3", ("title", "Program stopped"), ("desc", "Task T_ROB1 stopped"),
                    ("code", "10001"), ("msgtype", "1"), ("tstamp", "2026-01-03T10:00:00Z")),
                FakeResult.Item("elog/0/2", ("title", "Low battery"), ("desc", "Check battery"),
                    ("code", "20002"), ("msgtype", "2"), ("tstamp", "2026-01-02T10:00:00Z")),
                FakeResult.Item("elog/0/1", ("title", "Motor on"), ("desc", "Motors on"),
                    ("code", "30003"), ("msgtype", "3"), ("tstamp", "2026-01-01T10:00:00Z")));
        };
        var client = RwsClient.CreateForTesting(fake);

        var errors = await client.QueryEventLogAsync(new EventLogQuery
        {
            PageSize = 3,
            Severity = EventSeverity.Error
        });
        Assert.Single(errors);
        Assert.Equal(10001, errors[0].Code);

        var keyword = await client.QueryEventLogAsync(new EventLogQuery
        {
            PageSize = 3,
            Keyword = "battery"
        });
        Assert.Single(keyword);
        Assert.Equal(20002, keyword[0].Code);

        var recent = await client.QueryEventLogAsync(new EventLogQuery
        {
            PageSize = 3,
            LatestCount = 2
        });
        Assert.Equal(2, recent.Count);
        Assert.Equal(20002, recent[0].Code);
    }
}
