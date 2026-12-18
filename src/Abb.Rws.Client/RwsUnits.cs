using System.Globalization;

namespace Abb.Rws.Client;

/// <summary>长度（毫米）。避免毫米与米混用。</summary>
public readonly record struct LengthMm(double Value)
{
    public static LengthMm FromMeters(double meters) => new(meters * 1000d);

    public double ToMeters() => Value / 1000d;

    public bool IsFinite => double.IsFinite(Value);

    public static LengthMm operator +(LengthMm left, LengthMm right) => new(left.Value + right.Value);

    public static LengthMm operator -(LengthMm left, LengthMm right) => new(left.Value - right.Value);

    public override string ToString() => Value.ToString("G", CultureInfo.InvariantCulture) + " mm";
}

/// <summary>角度（度）。避免角度与弧度混用。</summary>
public readonly record struct AngleDeg(double Value)
{
    public static AngleDeg FromRadians(double radians) => new(radians * 180d / Math.PI);

    public double ToRadians() => Value * Math.PI / 180d;

    public bool IsFinite => double.IsFinite(Value);

    /// <summary>归一化到 (-180, 180]。</summary>
    public AngleDeg Normalized()
    {
        var value = Value % 360d;
        if (value > 180d)
        {
            value -= 360d;
        }
        else if (value <= -180d)
        {
            value += 360d;
        }

        return new AngleDeg(value);
    }

    public static AngleDeg operator +(AngleDeg left, AngleDeg right) => new(left.Value + right.Value);

    public static AngleDeg operator -(AngleDeg left, AngleDeg right) => new(left.Value - right.Value);

    public override string ToString() => Value.ToString("G", CultureInfo.InvariantCulture) + " deg";
}

/// <summary>速度（毫米/秒）。</summary>
public readonly record struct SpeedMmPerSec(double Value)
{
    public static SpeedMmPerSec FromMetersPerSec(double metersPerSec) => new(metersPerSec * 1000d);

    public double ToMetersPerSec() => Value / 1000d;

    public bool IsFinite => double.IsFinite(Value);

    public override string ToString() => Value.ToString("G", CultureInfo.InvariantCulture) + " mm/s";
}

/// <summary>单位四元数 [w, x, y, z]。</summary>
public readonly record struct Quaternion(double W, double X, double Y, double Z)
{
    public static Quaternion Identity => new(1d, 0d, 0d, 0d);

    public double Norm => Math.Sqrt(W * W + X * X + Y * Y + Z * Z);

    public bool IsFinite =>
        double.IsFinite(W) && double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    /// <summary>判断是否为单位四元数（容差默认 1e-3）。</summary>
    public bool IsNormalized(double tolerance = 1e-3) =>
        IsFinite && Math.Abs(Norm - 1d) <= tolerance;

    public Quaternion Normalized()
    {
        var norm = Norm;
        if (!double.IsFinite(norm) || norm < 1e-12)
        {
            throw new ArgumentException("四元数模长为 0，无法归一化");
        }

        return new Quaternion(W / norm, X / norm, Y / norm, Z / norm);
    }

    public double Dot(Quaternion other) => W * other.W + X * other.X + Y * other.Y + Z * other.Z;

    public double[] ToArray() => [W, X, Y, Z];

    public static Quaternion FromArray(double[]? values)
    {
        if (values is null || values.Length != 4)
        {
            throw new ArgumentException("四元数必须包含 4 个分量 [w,x,y,z]", nameof(values));
        }

        return new Quaternion(values[0], values[1], values[2], values[3]);
    }

    public override string ToString() =>
        string.Join(", ", new[] { W, X, Y, Z }.Select(v => v.ToString("G", CultureInfo.InvariantCulture)));
}
