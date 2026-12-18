using System.Globalization;
using System.Text.Json;

namespace Abb.Rws.Client;

/// <summary>运动安全门检查结果。</summary>
public sealed record MotionSafetyCheckResult(
    bool Safe,
    string MechUnit,
    IReadOnlyList<RwsOperationCheck> Checks,
    ControllerStatusSnapshot? Status)
{
    /// <summary>未通过的检查项（警告项不计入）。</summary>
    public IReadOnlyList<RwsOperationCheck> FailedChecks =>
        Checks.Where(check => !check.Passed && !check.IsWarning).ToList();

    internal static MotionSafetyCheckResult From(string mechUnit, IEnumerable<RwsOperationCheck> checks,
        ControllerStatusSnapshot? status)
    {
        var list = checks.ToList();
        return new MotionSafetyCheckResult(list.All(c => c.Passed || c.IsWarning), mechUnit, list, status);
    }
}

/// <summary>运动执行/预览结果（仿真模式下不发送真实运动指令）。</summary>
public sealed record MotionExecutionResult(
    bool Executed,
    bool Simulated,
    string Operation,
    string MechUnit,
    MotionSafetyCheckResult Safety,
    IReadOnlyDictionary<string, string> Request,
    JointTarget? Joints = null,
    RobTarget? Target = null,
    string? Message = null);

/// <summary>校准点集校验结果。</summary>
public sealed record CalibrationPointValidation(int PointCount, int MinPoints, bool Valid,
    IReadOnlyList<RwsOperationCheck> Checks);

/// <summary>校准前模拟计算结果。</summary>
public sealed record CalibrationSimulationResult(
    bool Feasible,
    string MechUnit,
    double Tolerance,
    int PointCount,
    double[] MeanPoint,
    double MaxDeviation,
    IReadOnlyList<RwsOperationCheck> Checks);

/// <summary>校准前备份（SMB 数据、电机校准名称与原始 JSON）。</summary>
public sealed record CalibrationBackup(
    string MechUnit,
    IReadOnlyDictionary<string, string> SmbData,
    IReadOnlyList<MotorCalibration> MotorCalibration,
    string RawJson,
    DateTimeOffset CapturedAt);

/// <summary>带备份与回滚的校准结果。</summary>
public sealed record CalibrationResult(
    bool Success,
    bool RolledBack,
    bool Simulated,
    string MechUnit,
    double Tolerance,
    int PointCount,
    CalibrationBackup? Backup,
    string? Message,
    Exception? Error = null);

/// <summary>位姿与运动参数校验器：四元数归一化、关节角范围、外部轴范围、配置数据合法性。</summary>
public static class PoseValidator
{
    public const int RobAxisCount = 6;
    public const int ExtAxisCount = 6;

    public static IReadOnlyList<RwsOperationCheck> ValidateJointAxes(double[]? axes,
        (double Min, double Max) limits, string name = "JointAxes")
    {
        var checks = new List<RwsOperationCheck>();
        if (axes is null || axes.Length == 0)
        {
            checks.Add(new RwsOperationCheck(name, false, "关节轴数据为空"));
            return checks;
        }

        checks.Add(new RwsOperationCheck($"{name}.Count", axes.Length == RobAxisCount,
            axes.Length == RobAxisCount ? "6 轴" : $"需要 {RobAxisCount} 个关节值，实际 {axes.Length}"));
        for (var i = 0; i < axes.Length; i++)
        {
            var value = axes[i];
            checks.Add(new RwsOperationCheck($"{name}[{i + 1}].Finite", double.IsFinite(value),
                double.IsFinite(value) ? "有限值" : "非有限值"));
            if (double.IsFinite(value))
            {
                checks.Add(new RwsOperationCheck($"{name}[{i + 1}].Range",
                    value >= limits.Min && value <= limits.Max,
                    $"值 {value.ToString("G", CultureInfo.InvariantCulture)}，允许范围 [{limits.Min}, {limits.Max}]"));
            }
        }

        return checks;
    }

    public static IReadOnlyList<RwsOperationCheck> ValidateExternalAxes(double[]? axes,
        (double Min, double Max) limits, string name = "ExternalAxes")
    {
        var checks = new List<RwsOperationCheck>();
        if (axes is null || axes.Length == 0)
        {
            checks.Add(new RwsOperationCheck(name, true, "无外部轴"));
            return checks;
        }

        checks.Add(new RwsOperationCheck($"{name}.Count", axes.Length <= ExtAxisCount,
            axes.Length <= ExtAxisCount ? $"{axes.Length} 个外部轴" : $"外部轴数量超过 {ExtAxisCount}"));
        for (var i = 0; i < axes.Length; i++)
        {
            var value = axes[i];
            checks.Add(new RwsOperationCheck($"{name}[{i + 1}].Finite", double.IsFinite(value),
                double.IsFinite(value) ? "有限值" : "非有限值"));
            if (double.IsFinite(value))
            {
                checks.Add(new RwsOperationCheck($"{name}[{i + 1}].Range",
                    value >= limits.Min && value <= limits.Max,
                    $"值 {value.ToString("G", CultureInfo.InvariantCulture)}，允许范围 [{limits.Min}, {limits.Max}]"));
            }
        }

        return checks;
    }

    public static IReadOnlyList<RwsOperationCheck> ValidateQuaternion(double[]? quaternion,
        double tolerance = 1e-3, string name = "Quaternion")
    {
        var checks = new List<RwsOperationCheck>();
        if (quaternion is null || quaternion.Length != 4)
        {
            checks.Add(new RwsOperationCheck(name, false, "四元数必须包含 4 个分量 [w,x,y,z]"));
            return checks;
        }

        if (quaternion.Any(value => !double.IsFinite(value)))
        {
            checks.Add(new RwsOperationCheck(name, false, "四元数包含非有限值"));
            return checks;
        }

        var norm = Math.Sqrt(quaternion.Sum(value => value * value));
        checks.Add(new RwsOperationCheck($"{name}.Normalized", Math.Abs(norm - 1d) <= tolerance,
            $"模长 {norm.ToString("G", CultureInfo.InvariantCulture)}，容差 {tolerance.ToString("G", CultureInfo.InvariantCulture)}"));
        return checks;
    }

    public static IReadOnlyList<RwsOperationCheck> ValidateRobConf(double[]? conf, string name = "RobConf")
    {
        var checks = new List<RwsOperationCheck>();
        if (conf is null || conf.Length != 4)
        {
            checks.Add(new RwsOperationCheck(name, false, "配置数据必须包含 4 个分量 [cf1,cf4,cf6,cfx]"));
            return checks;
        }

        checks.Add(new RwsOperationCheck($"{name}.Finite", conf.All(double.IsFinite),
            conf.All(double.IsFinite) ? "有限值" : "包含非有限值"));
        checks.Add(new RwsOperationCheck($"{name}.Integral",
            conf.All(value => !double.IsFinite(value) || Math.Abs(value - Math.Round(value)) < 1e-9),
            "配置数据应为整数"));
        return checks;
    }

    public static IReadOnlyList<RwsOperationCheck> ValidateJointTarget(JointTarget? target,
        RwsClientOptions? options = null, string name = "JointTarget")
    {
        options ??= new RwsClientOptions();
        var checks = new List<RwsOperationCheck>();
        if (target is null)
        {
            checks.Add(new RwsOperationCheck(name, false, "关节目标为空"));
            return checks;
        }

        checks.AddRange(ValidateJointAxes(target.RobAxDeg, options.JointAxisLimits, $"{name}.RobAx"));
        checks.AddRange(ValidateExternalAxes(target.ExtAxDeg, options.ExternalAxisLimits, $"{name}.ExtAx"));
        return checks;
    }

    public static IReadOnlyList<RwsOperationCheck> ValidateRobTarget(RobTarget? target,
        RwsClientOptions? options = null, string name = "RobTarget")
    {
        options ??= new RwsClientOptions();
        var checks = new List<RwsOperationCheck>();
        if (target is null)
        {
            checks.Add(new RwsOperationCheck(name, false, "笛卡尔目标为空"));
            return checks;
        }

        checks.Add(new RwsOperationCheck($"{name}.Trans.Count", target.TransMm.Length == 3,
            target.TransMm.Length == 3 ? "XYZ" : $"需要 3 个平移值，实际 {target.TransMm.Length}"));
        checks.Add(new RwsOperationCheck($"{name}.Trans.Finite", target.TransMm.All(double.IsFinite),
            target.TransMm.All(double.IsFinite) ? "有限值" : "包含非有限值"));
        checks.AddRange(ValidateQuaternion(target.RotQuaternion, options.QuaternionTolerance, $"{name}.Rot"));
        checks.AddRange(ValidateRobConf(target.RobConf, $"{name}.Conf"));
        checks.AddRange(ValidateExternalAxes(target.ExtAxDeg, options.ExternalAxisLimits, $"{name}.ExtAx"));
        return checks;
    }

    public static bool IsValid(IEnumerable<RwsOperationCheck> checks) =>
        checks.All(check => check.Passed || check.IsWarning);

    public static void ThrowIfInvalid(string operation, IEnumerable<RwsOperationCheck> checks,
        RwsOperationType type = RwsOperationType.Motion, Uri? address = null)
    {
        var failed = checks.Where(check => !check.Passed && !check.IsWarning).ToList();
        if (failed.Count == 0)
        {
            return;
        }

        var message = $"{operation} 参数校验未通过：" +
                      string.Join("；", failed.Select(check => $"{check.Name}({check.Detail})"));
        var exception = new RwsOperationRejectedException(message)
        {
            Operation = type,
            Category = RwsErrorCategory.OperationRejected,
            IsRetryable = false,
            SuggestedAction = "修正位姿/关节/四元数参数后重试",
            ControllerAddress = address
        };
        exception.Checks = failed;
        throw exception;
    }
}

public sealed partial class RwsClient
{
    /// <summary>最近一次运动执行/预览结果（仿真模式下保存完整请求）。</summary>
    public MotionExecutionResult? LastMotionExecution { get; private set; }

    /// <summary>
    /// 运动安全门检查：手动模式、电机上电、使能开关、安全停止、速度倍率、机械单元、
    /// Motion Mastership、碰撞预测、程序运行状态、UAS 授权。
    /// </summary>
    public async Task<MotionSafetyCheckResult> CheckMotionSafetyAsync(string mechUnit = "ROB_1",
        CancellationToken ct = default)
    {
        var checks = new List<RwsOperationCheck>
        {
            new("Connection", IsConnected, IsConnected ? "已连接" : $"当前状态 {ConnectionState}")
        };

        ControllerStatusSnapshot? status = null;
        try
        {
            status = await GetControllerStatusAsync(ct).ConfigureAwait(false);
            checks.Add(new RwsOperationCheck("ManualMode", status.IsManual,
                status.IsManual ? $"当前 {status.RawOperationMode}" : $"需要手动模式，当前 {status.RawOperationMode}"));
            checks.Add(new RwsOperationCheck("MotorsOn", status.MotorsOn,
                status.MotorsOn ? "电机已上电" : $"当前 {status.RawControllerState}"));
            checks.Add(new RwsOperationCheck("SafetyStop", status.IsSafetyNormal,
                status.IsSafetyNormal ? "无安全停止" : $"当前 {status.SafetyState}"));
            checks.Add(new RwsOperationCheck("ProgramNotRunning", !status.ProgramRunning,
                status.ProgramRunning ? "RAPID 程序正在运行" : "未运行程序"));
            checks.Add(new RwsOperationCheck("SpeedRatio", status.SpeedRatio is > 0 and <= 100,
                $"速度倍率 {status.SpeedRatio.ToString("G", CultureInfo.InvariantCulture)}%"));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("ControllerStatus", false,
                $"无法读取控制器状态：{RwsSecretRedactor.Redact(ex.Message)}"));
        }

        try
        {
            var unit = await GetMechUnitAsync(mechUnit, ct).ConfigureAwait(false);
            var deactivated = unit.Mode.Contains("deactiv", StringComparison.OrdinalIgnoreCase) ||
                              (unit.Status?.Contains("deactiv", StringComparison.OrdinalIgnoreCase) ?? false);
            checks.Add(new RwsOperationCheck("MechUnitActive", !deactivated,
                deactivated ? $"机械单元 {mechUnit} 未激活（{unit.Mode}）" : $"机械单元 {mechUnit} 已激活"));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("MechUnitActive", false,
                $"无法读取机械单元 {mechUnit}：{RwsSecretRedactor.Redact(ex.Message)}"));
        }

        try
        {
            var enableRequest = await GetEnableRequestStateAsync(ct).ConfigureAwait(false);
            var disabled = enableRequest.Trim().ToLowerInvariant() is "disabled" or "off" or "0" or "false";
            checks.Add(new RwsOperationCheck("EnableSwitch", !disabled,
                string.IsNullOrEmpty(enableRequest) ? "使能开关状态未知" : $"使能请求状态：{enableRequest}",
                IsWarning: string.IsNullOrEmpty(enableRequest)));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("EnableSwitch", false,
                $"无法读取使能开关状态：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }

        try
        {
            var held = await IsMastershipHeldAsync(MastershipDomain.Motion, ct).ConfigureAwait(false);
            checks.Add(new RwsOperationCheck("MotionMastership", held, held ? "已持有 Motion 控制权" : "未持有 Motion 控制权"));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("MotionMastership", false,
                $"无法读取 Motion 控制权：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }

        try
        {
            var prediction = await GetCollisionPredictionAsync(ct).ConfigureAwait(false);
            if (prediction.Enabled)
            {
                var model = await GetCollisionPredictionModelAsync(mechUnit, ct).ConfigureAwait(false);
                checks.Add(new RwsOperationCheck("CollisionPrediction", model.Initialized,
                    model.Initialized ? $"已启用模型 {model.ModelName}" : "碰撞预测已启用但模型未初始化",
                    IsWarning: !model.Initialized));
            }
            else
            {
                checks.Add(new RwsOperationCheck("CollisionPrediction", true, "碰撞预测未启用"));
            }
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("CollisionPrediction", false,
                $"无法读取碰撞预测状态：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }

        try
        {
            var grant = await CheckGrantAsync(RwsGrants.RemoteModifyInManual, ct).ConfigureAwait(false);
            if (grant.Error is not null)
            {
                checks.Add(new RwsOperationCheck($"Grant:{RwsGrants.RemoteModifyInManual}", false,
                    $"无法读取 UAS 授权：{grant.Error}", IsWarning: true));
            }
            else
            {
                checks.Add(new RwsOperationCheck($"Grant:{RwsGrants.RemoteModifyInManual}", grant.HasGrant,
                    grant.HasGrant ? $"已授权（来源 {grant.Source}）" : $"缺少授权 {RwsGrants.RemoteModifyInManual}"));
            }
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck($"Grant:{RwsGrants.RemoteModifyInManual}", false,
                $"无法读取 UAS 授权：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }

        return MotionSafetyCheckResult.From(mechUnit, checks, status);
    }

    internal RwsSafetyException CreateMotionSafetyException(MotionSafetyCheckResult safety)
    {
        var failed = safety.FailedChecks;
        var message = $"运动安全门未通过（{safety.MechUnit}）：" +
                      string.Join("；", failed.Select(check => $"{check.Name}({check.Detail})"));
        var exception = new RwsSafetyException(message)
        {
            Category = RwsErrorCategory.Safety,
            IsRetryable = false,
            SuggestedAction = "切换手动模式、上电电机、按住使能键、确认无安全停止并获取 Motion 控制权",
            ControllerAddress = BaseUri
        };
        exception.Checks = failed;
        return exception;
    }

    /// <summary>校验笛卡尔目标，并检查机械单元是否激活、工具与工件坐标是否存在。</summary>
    public async Task<IReadOnlyList<RwsOperationCheck>> ValidateMotionTargetAsync(RobTarget target,
        string mechUnit = "ROB_1", string? tool = null, string? wobj = null, CancellationToken ct = default)
    {
        var checks = new List<RwsOperationCheck>();
        checks.AddRange(PoseValidator.ValidateRobTarget(target, _options));

        try
        {
            var unit = await GetMechUnitAsync(mechUnit, ct).ConfigureAwait(false);
            var deactivated = unit.Mode.Contains("deactiv", StringComparison.OrdinalIgnoreCase) ||
                              (unit.Status?.Contains("deactiv", StringComparison.OrdinalIgnoreCase) ?? false);
            checks.Add(new RwsOperationCheck("MechUnitActive", !deactivated,
                deactivated ? $"机械单元 {mechUnit} 未激活" : $"机械单元 {mechUnit} 已激活"));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("MechUnitActive", false,
                $"无法读取机械单元 {mechUnit}：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }

        if (!string.IsNullOrEmpty(tool) || !string.IsNullOrEmpty(wobj))
        {
            try
            {
                var symbols = await GetRapidSymbolsAsync("T_ROB1", persistentOnly: false, ct).ConfigureAwait(false);
                var names = symbols.Select(symbol => symbol.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(tool))
                {
                    checks.Add(new RwsOperationCheck("ToolExists", names.Contains(tool),
                        names.Contains(tool) ? $"工具 {tool} 存在" : $"未找到工具 {tool}"));
                }

                if (!string.IsNullOrEmpty(wobj))
                {
                    checks.Add(new RwsOperationCheck("WobjExists", names.Contains(wobj),
                        names.Contains(wobj) ? $"工件坐标 {wobj} 存在" : $"未找到工件坐标 {wobj}"));
                }
            }
            catch (Exception ex)
            {
                checks.Add(new RwsOperationCheck("ToolWobjExists", false,
                    $"无法读取 RAPID 符号：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
            }
        }

        return checks;
    }

    // ── 校准备份、模拟与回滚 ──────────────────────────────────────────────

    /// <summary>备份当前校准相关数据（SMB 数据与电机校准名称），用于校准失败时恢复。</summary>
    public async Task<CalibrationBackup> BackupCalibrationAsync(string mechUnit,
        CancellationToken ct = default)
    {
        var smb = await GetMechUnitSmbDataAsync(mechUnit, ct).ConfigureAwait(false);
        IReadOnlyList<MotorCalibration> motorCalib;
        try
        {
            motorCalib = await GetMechUnitMotorCalibrationAsync(mechUnit, ct).ConfigureAwait(false);
        }
        catch (RwsException)
        {
            motorCalib = [];
        }

        var json = JsonSerializer.Serialize(new
        {
            mechUnit,
            smbData = smb,
            motorCalibration = motorCalib,
            capturedAt = DateTimeOffset.UtcNow
        });
        return new CalibrationBackup(mechUnit, smb, motorCalib, json, DateTimeOffset.UtcNow);
    }

    /// <summary>校验校准点：至少 3 个点、每个点 8 个有限值、公差合理。</summary>
    public static CalibrationPointValidation ValidateCalibrationPoints(double tolerance,
        IReadOnlyList<double[]> points)
    {
        var checks = new List<RwsOperationCheck>();
        var count = points?.Count ?? 0;
        checks.Add(new RwsOperationCheck("PointCount", count >= 3, $"校准点数量 {count}，至少需要 3 个"));
        checks.Add(new RwsOperationCheck("Tolerance", double.IsFinite(tolerance) && tolerance > 0,
            $"公差 {tolerance.ToString("G", CultureInfo.InvariantCulture)} 必须为正数"));
        if (double.IsFinite(tolerance) && tolerance > 10)
        {
            checks.Add(new RwsOperationCheck("TolerancePrecision", true,
                $"公差 {tolerance.ToString("G", CultureInfo.InvariantCulture)} 偏大，请确认精度要求", IsWarning: true));
        }

        if (points is not null)
        {
            for (var i = 0; i < points.Count; i++)
            {
                var point = points[i];
                checks.Add(new RwsOperationCheck($"Point[{i + 1}].Length", point.Length == 8,
                    $"需要 8 个值 [x,y,z,q1,q2,q3,q4,axis]，实际 {point.Length}"));
                if (point.Length == 8)
                {
                    checks.Add(new RwsOperationCheck($"Point[{i + 1}].Finite", point.All(double.IsFinite),
                        point.All(double.IsFinite) ? "有限值" : "包含非有限值"));
                }
            }
        }

        return new CalibrationPointValidation(count, 3, checks.All(c => c.Passed || c.IsWarning), checks);
    }

    /// <summary>校准前模拟计算：校验操作前置条件与校准点，计算平均点与最大偏差，不写入控制器。</summary>
    public async Task<CalibrationSimulationResult> SimulateCalibrationAsync(string mechUnit, double tolerance,
        IReadOnlyList<double[]> points, CancellationToken ct = default)
    {
        var pointValidation = ValidateCalibrationPoints(tolerance, points);
        var checks = new List<RwsOperationCheck>(pointValidation.Checks);
        var operationValidation = await ValidateOperationAsync(RwsOperationType.Calibration, ct)
            .ConfigureAwait(false);
        checks.AddRange(operationValidation.Checks);

        double[] mean = [];
        var maxDeviation = 0d;
        if (pointValidation.Valid && points.Count > 0)
        {
            mean = new double[7];
            foreach (var point in points)
            {
                for (var i = 0; i < 7; i++)
                {
                    mean[i] += point[i];
                }
            }

            for (var i = 0; i < 7; i++)
            {
                mean[i] /= points.Count;
            }

            foreach (var point in points)
            {
                var sum = 0d;
                for (var i = 0; i < 7; i++)
                {
                    var delta = point[i] - mean[i];
                    sum += delta * delta;
                }

                maxDeviation = Math.Max(maxDeviation, Math.Sqrt(sum));
            }
        }

        var feasible = pointValidation.Valid && operationValidation.Allowed;
        return new CalibrationSimulationResult(feasible, mechUnit, tolerance, points?.Count ?? 0, mean,
            maxDeviation, checks);
    }

    /// <summary>
    /// 带备份、模拟、结果读取与失败恢复的 SingleUserLin 校准流程。
    /// simulateOnly=true 或 MotionExecutionMode.Simulation 时不发送真实校准指令。
    /// </summary>
    public async Task<CalibrationResult> CalibrateSingleUserLinWithRollbackAsync(string mechUnit, double tolerance,
        IReadOnlyList<double[]> points, bool simulateOnly = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mechUnit);
        ArgumentNullException.ThrowIfNull(points);

        try
        {
            await EnsureOperationReadyAsync(RwsOperationType.Calibration, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordAudit("Calibration", "SingleUserLin", mechUnit, false, ex.Message);
            return new CalibrationResult(false, false, false, mechUnit, tolerance, points.Count, null, ex.Message, ex);
        }

        CalibrationBackup? backup = null;
        try
        {
            backup = await BackupCalibrationAsync(mechUnit, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordAudit("Calibration", "Backup", mechUnit, false, ex.Message);
            return new CalibrationResult(false, false, false, mechUnit, tolerance, points.Count, null,
                $"校准前备份失败：{RwsSecretRedactor.Redact(ex.Message)}", ex);
        }

        var simulation = await SimulateCalibrationAsync(mechUnit, tolerance, points, ct).ConfigureAwait(false);
        if (!simulation.Feasible)
        {
            var failed = simulation.Checks.Where(check => !check.Passed && !check.IsWarning).ToList();
            var message = "校准前检查未通过：" +
                          string.Join("；", failed.Select(check => $"{check.Name}({check.Detail})"));
            RecordAudit("Calibration", "Simulate", mechUnit, false, message);
            var exception = new RwsOperationRejectedException(message)
            {
                Operation = RwsOperationType.Calibration,
                Category = RwsErrorCategory.OperationRejected,
                IsRetryable = false,
                ControllerAddress = BaseUri
            };
            exception.Checks = failed;
            return new CalibrationResult(false, false, false, mechUnit, tolerance, points.Count, backup,
                message, exception);
        }

        var simulated = simulateOnly || _options.MotionExecutionMode == MotionExecutionMode.Simulation;
        if (simulated)
        {
            RecordAudit("Calibration", "Simulate", mechUnit, true,
                $"points={points.Count} tolerance={tolerance.ToString("G", CultureInfo.InvariantCulture)}");
            return new CalibrationResult(true, false, true, mechUnit, tolerance, points.Count, backup,
                $"仿真模式：平均点 [{string.Join(", ", simulation.MeanPoint.Select(v => v.ToString("G4", CultureInfo.InvariantCulture)))}]，最大偏差 {simulation.MaxDeviation.ToString("G4", CultureInfo.InvariantCulture)}");
        }

        try
        {
            await CalibrateSingleUserLinAsync(mechUnit, tolerance, points, ct).ConfigureAwait(false);
            // 读取校准结果
            var calibration = await GetMechUnitMotorCalibrationAsync(mechUnit, ct).ConfigureAwait(false);
            var joints = await GetJointTargetAsync(mechUnit, ct).ConfigureAwait(false);
            RecordAudit("Calibration", "SingleUserLin", mechUnit, true,
                $"points={points.Count} tolerance={tolerance.ToString("G", CultureInfo.InvariantCulture)}");
            return new CalibrationResult(true, false, false, mechUnit, tolerance, points.Count, backup,
                $"校准完成：{calibration.Count} 条校准记录，当前关节 [{string.Join(", ", joints.RobAxDeg.Select(v => v.ToString("G4", CultureInfo.InvariantCulture)))}]");
        }
        catch (Exception ex)
        {
            var rolledBack = false;
            try
            {
                await RestoreCalibrationAsync(backup, CancellationToken.None).ConfigureAwait(false);
                rolledBack = true;
            }
            catch (Exception rollbackError)
            {
                RecordAudit("Calibration", "Rollback", mechUnit, false,
                    RwsSecretRedactor.Redact(rollbackError.Message));
            }

            RecordAudit("Calibration", "SingleUserLin", mechUnit, false,
                $"{RwsSecretRedactor.Redact(ex.Message)} rolledBack={rolledBack}");
            return new CalibrationResult(false, rolledBack, false, mechUnit, tolerance, points.Count, backup,
                RwsSecretRedactor.Redact(ex.Message), ex);
        }
    }

    /// <summary>
    /// 尝试用校准备份恢复校准数据。部分 RobotWare 版本可能不支持该恢复资源；
    /// 失败时备份仍保存在 <see cref="CalibrationResult.Backup"/> 中供人工恢复。
    /// </summary>
    public async Task RestoreCalibrationAsync(CalibrationBackup backup, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        EnsureOperationAllowed(RwsOperationType.Calibration);
        var form = new Dictionary<string, string>(backup.SmbData, StringComparer.OrdinalIgnoreCase)
        {
            ["calib-json"] = backup.RawJson
        };
        var resource = $"rw/motionsystem/mechunits/{Escape(backup.MechUnit)}/motorcalib?action=restore";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
        RecordAudit("Calibration", "Restore", backup.MechUnit, true);
    }
}
