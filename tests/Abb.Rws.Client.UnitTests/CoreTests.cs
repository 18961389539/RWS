using Abb.Rws.Client.Internal;
using Xunit;

namespace Abb.Rws.Client.UnitTests;

public class PathAndRedactionTests
{
    [Fact]
    public void PathBuilder_EscapesSegmentsAndPaths()
    {
        Assert.Equal("a%20b", RwsPathBuilder.Escape("a b"));
        Assert.Equal("$HOME/dir/my%20file.mod", RwsPathBuilder.EscapePath("$HOME/dir/my file.mod"));
        Assert.Equal("Local/DRV_1/DO%201", RwsPathBuilder.SignalPath("Local", "DRV_1", "DO 1"));
        Assert.Equal("RAPID/T_ROB1/Main%20Module/var%201", RwsPathBuilder.NormalizeSymbolUrl("Main Module/var 1", "T_ROB1"));
        Assert.Equal("a=1&b=x%26y", RwsPathBuilder.BuildQuery(("a", "1"), ("b", "x&y"), ("skip", null)));
        Assert.Equal("rw/system?a=1&b=2", RwsPathBuilder.WithQuery("rw/system", ("a", "1"), ("b", "2")));
    }

    [Fact]
    public void SecretRedactor_MasksPasswordsAndAuthorization()
    {
        var text = "password=super-secret Authorization: Basic dXNlcjpwYXNz user=abc";
        var redacted = RwsSecretRedactor.Redact(text);
        Assert.DoesNotContain("super-secret", redacted);
        Assert.DoesNotContain("dXNlcjpwYXNz", redacted);
        Assert.Contains("user=abc", redacted);

        var form = RwsSecretRedactor.RedactForm(new Dictionary<string, string>
        {
            ["user"] = "admin",
            ["new-password"] = "secret",
            ["pin"] = "1234"
        });
        Assert.Equal("admin", form["user"]);
        Assert.Equal("***", form["new-password"]);
        Assert.Equal("***", form["pin"]);
    }

    [Fact]
    public void EnumMapper_MapsRawValuesAndKeepsUnknown()
    {
        Assert.Equal(ControllerOperationMode.Auto, RwsEnumMapper.MapOperationMode("AUTO"));
        Assert.Equal(ControllerOperationMode.Manual, RwsEnumMapper.MapOperationMode("MANR"));
        Assert.Equal(ControllerOperationMode.ManualFullSpeed, RwsEnumMapper.MapOperationMode("MANF"));
        Assert.Equal(ControllerOperationMode.Unknown, RwsEnumMapper.MapOperationMode("??"));
        Assert.Equal(ControllerState.GuardStop, RwsEnumMapper.MapControllerState("guardstop"));
        Assert.Equal(ControllerState.MotorOn, RwsEnumMapper.MapControllerState("motoron", "stopped"));
        Assert.Equal(ControllerState.Running, RwsEnumMapper.MapControllerState("motoron", "running"));
        Assert.Equal(RwsSafetyState.GuardStop, RwsEnumMapper.MapSafetyState("guardstop"));
        Assert.Equal(BackupState.InProgress, RwsEnumMapper.MapBackupState("Backup in progress"));
        Assert.Equal(BackupState.Completed, RwsEnumMapper.MapBackupState("Backup ready"));
        Assert.Equal(PanelLanguage.ChineseSimplified, RwsEnumMapper.FromPanelLanguageCode("zh"));
    }

    [Fact]
    public void CompatibilityMatrix_ReportsSupportAndVerification()
    {
        Assert.True(RwsCompatibilityMatrix.IsSupported("SystemInfo", RwsProtocolVersion.Rws2));
        Assert.Equal(RwsCapabilitySupport.Unverified, RwsCompatibilityMatrix.GetSupport("SystemInfo", RwsProtocolVersion.Rws21));
        Assert.Equal(RwsCapabilitySupport.Partial, RwsCompatibilityMatrix.GetSupport("EventLog", RwsProtocolVersion.Rws2));
        var rapidWrite = RwsCompatibilityMatrix.Find("RapidWrite");
        Assert.NotNull(rapidWrite);
        Assert.True(rapidWrite!.RequiresMastership);
        Assert.Equal(RwsGrants.EditRapid, rapidWrite.RequiredGrant);
    }
}

public class RapidSyntaxAndCodecTests
{
    [Fact]
    public void RapidValueCodec_RoundTripsScalarsArraysAndTargets()
    {
        Assert.Equal(42.5, RapidValueCodec.Deserialize<double>("42.5"));
        Assert.True(RapidValueCodec.Deserialize<bool>("TRUE"));
        Assert.Equal("hello", RapidValueCodec.Deserialize<string>("\"hello\""));
        Assert.Equal([1d, 2d, 3d], RapidValueCodec.Deserialize<double[]>("[1, 2, 3]"));
        Assert.Equal([[1d, 2d], [3d, 4d]], RapidValueCodec.Deserialize<double[][]>("[[1,2],[3,4]]"));
        var matrix = RapidValueCodec.Deserialize<double[,]>("[[1,2],[3,4]]");
        Assert.Equal(4d, matrix[1, 1]);

        var target = new RobTarget([100, 200, 300], [1, 0, 0, 0], [0, 0, 0, 0], [0, 0, 0, 0, 0, 0]);
        var serialized = RapidValueCodec.Serialize(target);
        var parsed = RapidValueCodec.Deserialize<RobTarget>(serialized);
        Assert.Equal(target.TransMm, parsed.TransMm);
        Assert.Equal(target.RotQuaternion, parsed.RotQuaternion);

        var joint = new JointTarget([1, 2, 3, 4, 5, 6], [0, 0, 0, 0, 0, 0]);
        Assert.Equal(joint.RobAxDeg, RapidValueCodec.Deserialize<JointTarget>(RapidValueCodec.Serialize(joint)).RobAxDeg);

        var speed = new RapidSpeedData(100, 500, 5000, 1000, 1000);
        Assert.Equal(speed, RapidValueCodec.Deserialize<RapidSpeedData>(RapidValueCodec.Serialize(speed)));

        var zone = RapidZoneData.Parse("[FALSE, 10, 10, 10]");
        Assert.False(zone.Fine);
        Assert.Equal([10d, 10d, 10d], zone.Values);

        var tool = RapidValueCodec.Deserialize<RapidToolData>("[TRUE, [[0,0,100],[1,0,0,0]], [2, [0,0,0], [1,1,1]]]");
        Assert.True(tool.RobHold);
        Assert.Equal(100d, tool.TransMm[2]);

        var wobj = RapidValueCodec.Deserialize<RapidWobjData>(
            "[FALSE, TRUE, \"\", [[0,0,0],[1,0,0,0]], [[0,0,0],[1,0,0,0]]]");
        Assert.True(wobj.UfProg);
    }

    [Fact]
    public void RapidSourceParser_ParsesModuleRoutinesVariablesAndCalls()
    {
        const string source = """
            MODULE MainModule
                VAR num count := 1;
                PERS tooldata myTool := [TRUE, [[0,0,100],[1,0,0,0]], [2,[0,0,0],[1,1,1]]];
                PROC main()
                    VAR num localVar;
                    MoveL p1, v100, z10, myTool;
                    WaitDI di1, 1;
                ENDPROC
                FUNC num Add(num a, num b)
                    RETURN a + b;
                ENDFUNC
            ENDMODULE
            """;

        var result = RapidSourceParser.Parse(source);
        Assert.True(result.Success, string.Join(";", result.Errors));
        Assert.Equal("MainModule", result.Module!.Name);
        Assert.Equal(2, result.Module.Routines.Count);
        Assert.Contains(result.Module.Variables, v => v.Name == "count" && v.DataType == "num" && v.Storage == "VAR");
        var main = result.Module.Routines.Single(r => r.Name == "main");
        Assert.Equal(RapidRoutineKind.Procedure, main.Kind);
        Assert.Contains("MoveL", main.CalledRoutines);
        Assert.Contains("WaitDI", main.CalledRoutines);
        Assert.Contains(main.LocalVariables, v => v.Name == "localVar");
        var add = result.Module.Routines.Single(r => r.Name == "Add");
        Assert.Equal(RapidRoutineKind.Function, add.Kind);
        Assert.Equal("num", add.ReturnType);
        Assert.Contains("MoveL", result.Module.CalledRoutines);
    }

    [Fact]
    public void RapidSourceParser_ReportsSyntaxErrors()
    {
        var result = RapidSourceParser.Parse("MODULE Broken\n PROC main(\nENDMODULE");
        Assert.False(result.Success);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void RapidSourceDiff_DetectsAddedRemovedAndModifiedLines()
    {
        var diff = RapidSourceParser.Diff("a\nb\nc", "a\nB\nc\nd");
        Assert.True(diff.HasChanges);
        Assert.Equal(1, diff.Modified);
        Assert.Equal(1, diff.Added);
        Assert.Contains(diff.Lines, line => line.Kind == RapidDiffKind.Modified && line.OldText == "b" && line.Text == "B");
        Assert.Contains(diff.Lines, line => line.Kind == RapidDiffKind.Added && line.Text == "d");
    }

    [Fact]
    public void RapidSyntaxHighlighter_WrapsTokensAndEncodesHtml()
    {
        var html = RapidSyntaxHighlighter.ToHtml("PROC main()\n  ! <comment>\nENDPROC");
        Assert.Contains("rapid-keyword", html);
        Assert.Contains("rapid-comment", html);
        Assert.Contains("&lt;comment&gt;", html);
        Assert.DoesNotContain("<comment>", html);
    }
}

public class CfgAndDipcTests
{
    [Fact]
    public void CfgFormEncoder_EncodesSpecialCharactersAndRoundTrips()
    {
        const string value = "a&b=c[1],中文\nnext";
        var encoded = CfgFormEncoder.Encode(value);
        Assert.DoesNotContain("&", encoded);
        Assert.DoesNotContain("=", encoded);
        Assert.DoesNotContain("[", encoded);
        Assert.DoesNotContain("]", encoded);
        Assert.DoesNotContain(",", encoded);
        Assert.DoesNotContain("\n", encoded);
        Assert.Equal(value, CfgFormEncoder.Decode(encoded));

        var body = CfgFormEncoder.BuildRws2Body(new Dictionary<string, string> { ["Name"] = value });
        Assert.StartsWith("Name=[", body);
        Assert.EndsWith(",1]", body);
    }

    [Fact]
    public void DipcEnvelope_RoundTripsMetadata()
    {
        var header = new DipcEnvelopeHeader("id-1", "corr-1", "request", DateTimeOffset.Parse("2026-01-01T00:00:00Z"),
            "reply_queue", "source_queue");
        var encoded = DipcEnvelopeCodec.Serialize(header, "payload");
        var (parsed, payload) = DipcEnvelopeCodec.Parse(encoded);
        Assert.NotNull(parsed);
        Assert.Equal("id-1", parsed!.Id);
        Assert.Equal("corr-1", parsed.CorrelationId);
        Assert.Equal("reply_queue", parsed.ReplyTo);
        Assert.Equal("payload", payload);

        var (plainHeader, plainPayload) = DipcEnvelopeCodec.Parse("plain");
        Assert.Null(plainHeader);
        Assert.Equal("plain", plainPayload);
    }
}

public class FileAndPoseTests
{
    [Fact]
    public void FilePolicy_BlocksTraversalSystemPathsAndExtensions()
    {
        var options = new RwsClientOptions();
        Assert.Throws<RwsOperationRejectedException>(() =>
            RwsFilePolicy.Validate("$HOME/../$SYSTEM/x", options, FileAccessKind.Read));
        Assert.Throws<RwsOperationRejectedException>(() =>
            RwsFilePolicy.Validate("$SYSTEM/robcfg.cfg", options, FileAccessKind.Read));
        Assert.Equal("$HOME/Test.mod", RwsFilePolicy.Validate("$HOME\\Test.mod", options, FileAccessKind.Write));

        options.AllowedFileRoots.Add("$HOME");
        options.AllowedFileExtensions.Add(".mod");
        Assert.Throws<RwsOperationRejectedException>(() =>
            RwsFilePolicy.Validate("$TEMP/Test.mod", options, FileAccessKind.Write));
        Assert.Throws<RwsOperationRejectedException>(() =>
            RwsFilePolicy.Validate("$HOME/Test.txt", options, FileAccessKind.Write));
        Assert.Equal("$HOME/Test.mod", RwsFilePolicy.Validate("$HOME/Test.mod", options, FileAccessKind.Write));
    }

    [Fact]
    public void PoseValidator_ChecksQuaternionRangeAndConf()
    {
        Assert.True(PoseValidator.IsValid(PoseValidator.ValidateQuaternion([1, 0, 0, 0])));
        Assert.False(PoseValidator.IsValid(PoseValidator.ValidateQuaternion([1, 1, 0, 0])));

        var options = new RwsClientOptions { JointAxisLimits = (-180, 180) };
        Assert.True(PoseValidator.IsValid(PoseValidator.ValidateJointTarget(
            new JointTarget([0, 10, 20, 30, 40, 50], [0, 0, 0, 0, 0, 0]), options)));
        Assert.False(PoseValidator.IsValid(PoseValidator.ValidateJointTarget(
            new JointTarget([0, 10, 20, 30, 40, 500], [0, 0, 0, 0, 0, 0]), options)));

        Assert.True(PoseValidator.IsValid(PoseValidator.ValidateRobTarget(
            new RobTarget([0, 0, 0], [1, 0, 0, 0], [0, 0, 0, 0], [0, 0, 0, 0, 0, 0]), options)));
        Assert.False(PoseValidator.IsValid(PoseValidator.ValidateRobTarget(
            new RobTarget([0, 0, 0], [0, 0, 0, 0], [0, 0, 0, 0], [0, 0, 0, 0, 0, 0]), options)));

        Assert.Throws<RwsOperationRejectedException>(() =>
            PoseValidator.ThrowIfInvalid("Jog", PoseValidator.ValidateQuaternion([0, 0, 0, 0])));
    }

    [Fact]
    public void Units_ConvertAndNormalize()
    {
        Assert.Equal(1d, LengthMm.FromMeters(1).ToMeters());
        Assert.Equal(1000d, LengthMm.FromMeters(1).Value);
        Assert.Equal(180d, AngleDeg.FromRadians(Math.PI).Value, 6);
        Assert.Equal(-170d, new AngleDeg(190).Normalized().Value, 6);
        Assert.Equal(1d, SpeedMmPerSec.FromMetersPerSec(1).ToMetersPerSec());
        var q = new Quaternion(1, 1, 0, 0).Normalized();
        Assert.True(q.IsNormalized());
        Assert.Equal(1d, q.Dot(q), 6);
    }
}
