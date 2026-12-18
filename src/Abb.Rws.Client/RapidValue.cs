using System.Collections;
using System.Globalization;
using System.Text;

namespace Abb.Rws.Client;

/// <summary>RAPID 值的通用树模型，支持标量、嵌套数组与记录。</summary>
public abstract record RapidValue
{
    public abstract string ToRapidString();

    public override string ToString() => ToRapidString();
}

public sealed record RapidNumber(double Value) : RapidValue
{
    public override string ToRapidString() => Value.ToString("G", CultureInfo.InvariantCulture);
}

public sealed record RapidBoolean(bool Value) : RapidValue
{
    public override string ToRapidString() => Value ? "TRUE" : "FALSE";
}

public sealed record RapidString(string Value) : RapidValue
{
    public override string ToRapidString() => "\"" + Value + "\"";
}

public sealed record RapidIdentifier(string Value) : RapidValue
{
    public override string ToRapidString() => Value;
}

public sealed record RapidArray(IReadOnlyList<RapidValue> Items) : RapidValue
{
    public override string ToRapidString() =>
        "[" + string.Join(", ", Items.Select(item => item.ToRapidString())) + "]";
}

/// <summary>RAPID 记录类型（按字段顺序保存）。</summary>
public sealed record RapidRecord(IReadOnlyList<RapidValue> Fields, string? Raw = null)
{
    public override string ToString() =>
        Raw ?? "[" + string.Join(", ", Fields.Select(field => field.ToRapidString())) + "]";
}

/// <summary>RAPID speeddata：[v_tool, v_ori, v_leax, v_reax, v_nobox]。</summary>
public sealed record RapidSpeedData(double VTool, double VOri, double VLeax, double VReax, double VNoBox)
{
    public override string ToString() => RapidValueCodec.Serialize(this);
}

/// <summary>RAPID zonedata：保留 fine 标记与全部数值分量。</summary>
public sealed record RapidZoneData(bool Fine, double[] Values, string Raw)
{
    public static RapidZoneData Parse(string text)
    {
        var value = RapidValueCodec.Parse(text);
        if (value is not RapidArray array)
        {
            throw new FormatException($"无法把 '{text}' 解析为 zonedata");
        }

        var fine = false;
        var numbers = new List<double>();
        foreach (var item in array.Items)
        {
            switch (item)
            {
                case RapidBoolean b:
                    fine = b.Value;
                    break;
                case RapidNumber n:
                    numbers.Add(n.Value);
                    break;
            }
        }

        return new RapidZoneData(fine, numbers.ToArray(), text);
    }

    public override string ToString() => Raw;
}

/// <summary>RAPID tooldata：[robhold, [trans, rot], load]。</summary>
public sealed record RapidToolData(
    bool RobHold,
    double[] TransMm,
    double[] RotQuaternion,
    RapidValue Load,
    string Raw)
{
    public override string ToString() => Raw;
}

/// <summary>RAPID wobjdata：[robhold, ufprog, ufmec, uframe, oframe]。</summary>
public sealed record RapidWobjData(
    bool RobHold,
    bool UfProg,
    string UfMec,
    double[] UfTransMm,
    double[] UfRotQuaternion,
    double[] UfOffsMm,
    double[] UfOffsQuaternion,
    string Raw)
{
    public override string ToString() => Raw;
}

/// <summary>RAPID 变量编解码：在字符串与强类型/RapidValue 树之间转换。</summary>
public static class RapidValueCodec
{
    public static RapidValue Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var index = 0;
        var value = ParseValue(text, ref index);
        SkipWhitespace(text, ref index);
        if (index < text.Length)
        {
            throw new FormatException($"RAPID 值在位置 {index} 处存在多余内容：{text[index..]}");
        }

        return value;
    }

    public static bool TryParse(string text, out RapidValue? value)
    {
        try
        {
            value = Parse(text);
            return true;
        }
        catch
        {
            value = null;
            return false;
        }
    }

    public static string Serialize<T>(T value) => ToRapidValue(value).ToRapidString();

    public static string SerializeObject(object? value) => ToRapidValue(value).ToRapidString();

    public static T Deserialize<T>(string text) => FromRapidValue<T>(Parse(text));

    public static RapidValue ToRapidValue(object? value)
    {
        switch (value)
        {
            case null:
                throw new ArgumentNullException(nameof(value), "RAPID 值不能为 null");
            case RapidValue rapid:
                return rapid;
            case RapidRecord record:
                return new RapidArray(record.Fields);
            case bool b:
                return new RapidBoolean(b);
            case string s:
                return new RapidString(s);
            case double d:
                return new RapidNumber(d);
            case float f:
                return new RapidNumber(f);
            case decimal m:
                return new RapidNumber((double)m);
            case int i:
                return new RapidNumber(i);
            case long l:
                return new RapidNumber(l);
            case uint ui:
                return new RapidNumber(ui);
            case short sh:
                return new RapidNumber(sh);
            case byte by:
                return new RapidNumber(by);
            case RobTarget robTarget:
                return new RapidArray([
                    NumberArray(Pad(robTarget.TransMm, 3)),
                    NumberArray(Pad(robTarget.RotQuaternion, 4)),
                    NumberArray(Pad(robTarget.RobConf, 4)),
                    NumberArray(Pad(robTarget.ExtAxDeg, 6))
                ]);
            case JointTarget jointTarget:
                return new RapidArray([
                    NumberArray(Pad(jointTarget.RobAxDeg, 6)),
                    NumberArray(Pad(jointTarget.ExtAxDeg, 6))
                ]);
            case RapidSpeedData speed:
                return new RapidArray([
                    new RapidNumber(speed.VTool),
                    new RapidNumber(speed.VOri),
                    new RapidNumber(speed.VLeax),
                    new RapidNumber(speed.VReax),
                    new RapidNumber(speed.VNoBox)
                ]);
            case RapidZoneData zone:
                return new RapidArray(
                    new[] { (RapidValue)new RapidBoolean(zone.Fine) }
                        .Concat(zone.Values.Select(v => (RapidValue)new RapidNumber(v)))
                        .ToList());
            case RapidToolData tool:
                return new RapidArray([
                    new RapidBoolean(tool.RobHold),
                    new RapidArray([NumberArray(Pad(tool.TransMm, 3)), NumberArray(Pad(tool.RotQuaternion, 4))]),
                    tool.Load
                ]);
            case RapidWobjData wobj:
                return new RapidArray([
                    new RapidBoolean(wobj.RobHold),
                    new RapidBoolean(wobj.UfProg),
                    new RapidIdentifier(wobj.UfMec),
                    new RapidArray([NumberArray(Pad(wobj.UfTransMm, 3)), NumberArray(Pad(wobj.UfRotQuaternion, 4))]),
                    new RapidArray([NumberArray(Pad(wobj.UfOffsMm, 3)), NumberArray(Pad(wobj.UfOffsQuaternion, 4))])
                ]);
            case IEnumerable enumerable:
            {
                var items = new List<RapidValue>();
                foreach (var item in enumerable)
                {
                    items.Add(ToRapidValue(item));
                }

                return new RapidArray(items);
            }
            default:
                throw new NotSupportedException($"不支持的 RAPID 值类型：{value.GetType().Name}");
        }
    }

    public static T FromRapidValue<T>(RapidValue value) => (T)FromRapidValue(value, typeof(T));

    public static object FromRapidValue(RapidValue value, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (type == typeof(RapidValue))
        {
            return value;
        }

        if (type == typeof(RapidArray))
        {
            return value as RapidArray ?? throw new FormatException($"期望数组，实际为 {value.GetType().Name}");
        }

        if (type == typeof(RapidRecord))
        {
            var array = value as RapidArray ?? throw new FormatException("期望记录（数组形式）");
            return new RapidRecord(array.Items, value.ToRapidString());
        }

        if (type == typeof(RapidZoneData))
        {
            return RapidZoneData.Parse(value.ToRapidString());
        }

        if (type == typeof(RapidSpeedData))
        {
            var numbers = Numbers(value, 5, "speeddata");
            return new RapidSpeedData(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4]);
        }

        if (type == typeof(RapidToolData))
        {
            return ParseToolData(value);
        }

        if (type == typeof(RapidWobjData))
        {
            return ParseWobjData(value);
        }

        if (type == typeof(RobTarget))
        {
            return RwsClient.ParseRobTarget(value.ToRapidString(), "value");
        }

        if (type == typeof(JointTarget))
        {
            return RwsClient.ParseJointTarget(value.ToRapidString(), "value");
        }

        if (type == typeof(string))
        {
            return value switch
            {
                RapidString s => s.Value,
                RapidIdentifier id => id.Value,
                _ => value.ToRapidString()
            };
        }

        if (type == typeof(bool))
        {
            return value switch
            {
                RapidBoolean b => b.Value,
                RapidNumber n => Math.Abs(n.Value) > double.Epsilon,
                _ => throw new FormatException($"无法把 '{value.ToRapidString()}' 解析为 bool")
            };
        }

        if (type == typeof(double))
        {
            return Scalar(value);
        }

        if (type == typeof(float))
        {
            return (float)Scalar(value);
        }

        if (type == typeof(int))
        {
            return checked((int)Scalar(value));
        }

        if (type == typeof(long))
        {
            return checked((long)Scalar(value));
        }

        if (type == typeof(uint))
        {
            return checked((uint)Scalar(value));
        }

        if (type == typeof(short))
        {
            return checked((short)Scalar(value));
        }

        if (type == typeof(decimal))
        {
            return (decimal)Scalar(value);
        }

        if (type.IsArray)
        {
            var elementType = type.GetElementType()!;
            if (type.GetArrayRank() == 2)
            {
                var array = value as RapidArray ?? throw new FormatException("期望二维数组");
                var rows = array.Items.Count;
                var cols = rows == 0 ? 0 : (array.Items[0] as RapidArray)?.Items.Count ?? 0;
                var result = Array.CreateInstance(elementType, rows, cols);
                for (var r = 0; r < rows; r++)
                {
                    var row = array.Items[r] as RapidArray ?? throw new FormatException("期望二维数组");
                    for (var c = 0; c < Math.Min(cols, row.Items.Count); c++)
                    {
                        result.SetValue(FromRapidValue(row.Items[c], elementType), r, c);
                    }
                }

                return result;
            }

            var items = value as RapidArray ?? throw new FormatException($"期望数组，实际为 {value.GetType().Name}");
            var oneDimensional = Array.CreateInstance(elementType, items.Items.Count);
            for (var i = 0; i < items.Items.Count; i++)
            {
                oneDimensional.SetValue(FromRapidValue(items.Items[i], elementType), i);
            }

            return oneDimensional;
        }

        if (type == typeof(object))
        {
            return ConvertToPlain(value);
        }

        throw new NotSupportedException($"不支持的 RAPID 目标类型：{type.Name}");
    }

    private static object ConvertToPlain(RapidValue value) => value switch
    {
        RapidNumber n => n.Value,
        RapidBoolean b => b.Value,
        RapidString s => s.Value,
        RapidIdentifier id => id.Value,
        RapidArray a => a.Items.Select(ConvertToPlain).ToList(),
        _ => value.ToRapidString()
    };

    private static double Scalar(RapidValue value) => value switch
    {
        RapidNumber n => n.Value,
        RapidIdentifier id when double.TryParse(id.Value, NumberStyles.Float, CultureInfo.InvariantCulture,
            out var parsed) => parsed,
        _ => throw new FormatException($"无法把 '{value.ToRapidString()}' 解析为数字")
    };

    private static double[] Numbers(RapidValue value, int count, string typeName)
    {
        var array = value as RapidArray ?? throw new FormatException($"期望 {typeName} 数组");
        if (array.Items.Count < count)
        {
            throw new FormatException($"{typeName} 需要 {count} 个分量，实际 {array.Items.Count}");
        }

        return array.Items.Take(count).Select(Scalar).ToArray();
    }

    private static RapidToolData ParseToolData(RapidValue value)
    {
        var array = value as RapidArray ?? throw new FormatException("期望 tooldata 数组");
        var robHold = array.Items.Count > 0 && FromRapidValue<bool>(array.Items[0]);
        var trans = Array.Empty<double>();
        var rot = Array.Empty<double>();
        if (array.Items.Count > 1 && array.Items[1] is RapidArray frame && frame.Items.Count >= 2)
        {
            trans = Numbers(frame.Items[0], 3, "tooldata.trans");
            rot = Numbers(frame.Items[1], 4, "tooldata.rot");
        }

        var load = array.Items.Count > 2 ? array.Items[2] : new RapidArray([]);
        return new RapidToolData(robHold, trans, rot, load, value.ToRapidString());
    }

    private static RapidWobjData ParseWobjData(RapidValue value)
    {
        var array = value as RapidArray ?? throw new FormatException("期望 wobjdata 数组");
        var robHold = array.Items.Count > 0 && FromRapidValue<bool>(array.Items[0]);
        var ufProg = array.Items.Count > 1 && FromRapidValue<bool>(array.Items[1]);
        var ufMec = array.Items.Count > 2 && array.Items[2] is RapidIdentifier id ? id.Value : string.Empty;
        double[] ufTrans = [], ufRot = [], ofTrans = [], ofRot = [];
        if (array.Items.Count > 3 && array.Items[3] is RapidArray uframe && uframe.Items.Count >= 2)
        {
            ufTrans = Numbers(uframe.Items[0], 3, "wobjdata.uframe.trans");
            ufRot = Numbers(uframe.Items[1], 4, "wobjdata.uframe.rot");
        }

        if (array.Items.Count > 4 && array.Items[4] is RapidArray oframe && oframe.Items.Count >= 2)
        {
            ofTrans = Numbers(oframe.Items[0], 3, "wobjdata.oframe.trans");
            ofRot = Numbers(oframe.Items[1], 4, "wobjdata.oframe.rot");
        }

        return new RapidWobjData(robHold, ufProg, ufMec, ufTrans, ufRot, ofTrans, ofRot,
            value.ToRapidString());
    }

    private static double[] Pad(double[]? values, int length)
    {
        var result = new double[length];
        if (values is not null)
        {
            Array.Copy(values, result, Math.Min(values.Length, length));
        }

        return result;
    }

    private static RapidArray NumberArray(double[] values) =>
        new(values.Select(v => (RapidValue)new RapidNumber(v)).ToList());

    private static RapidValue ParseValue(string text, ref int index)
    {
        SkipWhitespace(text, ref index);
        if (index >= text.Length)
        {
            throw new FormatException("RAPID 值不完整");
        }

        var current = text[index];
        if (current == '[')
        {
            index++;
            var items = new List<RapidValue>();
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ']')
            {
                index++;
                return new RapidArray(items);
            }

            while (true)
            {
                items.Add(ParseValue(text, ref index));
                SkipWhitespace(text, ref index);
                if (index >= text.Length)
                {
                    throw new FormatException("RAPID 数组缺少 ']'");
                }

                if (text[index] == ',')
                {
                    index++;
                    continue;
                }

                if (text[index] == ']')
                {
                    index++;
                    return new RapidArray(items);
                }

                throw new FormatException($"RAPID 数组在位置 {index} 处出现意外字符 '{text[index]}'");
            }
        }

        if (current == '"')
        {
            index++;
            var builder = new StringBuilder();
            while (index < text.Length)
            {
                var ch = text[index++];
                if (ch == '"')
                {
                    return new RapidString(builder.ToString());
                }

                builder.Append(ch);
            }

            throw new FormatException("RAPID 字符串未闭合");
        }

        var start = index;
        while (index < text.Length && text[index] != ',' && text[index] != ']' && !char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        var token = text[start..index];
        if (token.Length == 0)
        {
            throw new FormatException($"RAPID 值在位置 {start} 处为空");
        }

        if (token.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
        {
            return new RapidBoolean(true);
        }

        if (token.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
        {
            return new RapidBoolean(false);
        }

        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return new RapidNumber(number);
        }

        return new RapidIdentifier(token);
    }

    private static void SkipWhitespace(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }
    }
}
