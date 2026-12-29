using System;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 어느 기기에서나 마지막 비트까지 같은 값을 내는 수학 함수다. <see cref="Math"/>의 같은 함수는 기기마다 끝자리가 달라서, 여러 기기가 같은 계산을 해야 하는 규칙에서는 이것을 쓴다.
/// IEEE 754가 결과를 하나로 정한 사칙연산, 나머지, 제곱근, 내림과 비트 연산만 쓴다. 이 파일을 고쳐 결과가 달라지면 VERSION을 올린다.
/// </summary>
public static class StableMath
{
    // DeterminismVersion이 게임 버전에 섞는다. 값이 다른 게임끼리는 같은 방에 들어가지 못한다.
    internal const int VERSION = 1;

    private const double TWO_PI = 6.283185307179586;
    private const double TWO_OVER_PI = 0.6366197723675814;

    // π/2를 셋으로 쪼갠 값이다. 앞의 둘은 33비트라서 2²⁰보다 작은 정수를 곱해도 반올림되지 않는다.
    private const double HALF_PI_1 = 1.5707963267341256;
    private const double HALF_PI_2 = 6.077100506303966e-11;
    private const double HALF_PI_3 = 2.0222662487959506e-21;
    private const double LARGEST_EXACT = 1_000_000;

    private const double PI_HIGH = 3.141592653589793;
    private const double PI_LOW = 1.2246467991473532e-16;
    private const double HALF_PI_HIGH = 1.5707963267948966;
    private const double HALF_PI_LOW = 6.123233995736766e-17;

    private const double LN2_HIGH = 0.6931471804855391;
    private const double LN2_LOW = 7.440617110012397e-11;
    private const double ONE_OVER_LN2 = 1.4426950408889634;

    private const long FRACTION_MASK = 0xF_FFFF_FFFF_FFFF;
    private const int EXPONENT_BIAS = 1023;
    private const int FRACTION_BITS = 52;

    // atan(0), atan(¼), atan(½), atan(¾), atan(1)과 거기서 반올림으로 잃은 나머지다.
    private static readonly double[] ATAN_HIGH = [0, 0.24497866312686414, 0.4636476090008061, 0.6435011087932844, 0.7853981633974483];
    private static readonly double[] ATAN_LOW = [0, 1.0698755618734451e-17, 2.2698777452961687e-17, 1.5834785051444286e-17, 3.061616997868383e-17];

    /// <param name="radians">라디안. 100만을 넘으면 결과가 기기마다 같기는 하지만 실제 값과 조금씩 멀어진다.</param>
    public static double Sin(double radians) => double.IsFinite(radians) ? Turn(radians, quarter: 0) : double.NaN;

    /// <inheritdoc cref="Sin"/>
    public static double Cos(double radians) => double.IsFinite(radians) ? Turn(radians, quarter: 1) : double.NaN;

    /// <summary>
    /// 원점에서 (x, y)를 바라보는 각도를 라디안으로 구한다. 범위는 -π부터 π까지다.
    /// </summary>
    public static double Atan2(double y, double x)
    {
        if (double.IsNaN(x) || double.IsNaN(y))
        {
            return double.NaN;
        }

        double width = Math.Abs(x);
        double height = Math.Abs(y);
        double longer = Math.Max(width, height);
        double shorter = Math.Min(width, height);
        double ratio = longer == 0 ? 0 : double.IsInfinity(shorter) ? 1 : shorter / longer;

        double angle = AtanOfRatio(ratio, out double rest);
        if (height > width)
        {
            angle = HALF_PI_HIGH - angle;
            rest = HALF_PI_LOW - rest;
        }

        if (double.IsNegative(x))
        {
            angle = PI_HIGH - angle;
            rest = PI_LOW - rest;
        }

        double result = angle + rest;
        return double.IsNegative(y) ? -result : result;
    }

    public static double Exp(double value)
    {
        const double LARGEST = 709.782712893384;
        const double SMALLEST = -745.1332191019412;

        if (double.IsNaN(value))
        {
            return double.NaN;
        }

        if (value > LARGEST)
        {
            return double.PositiveInfinity;
        }

        if (value < SMALLEST)
        {
            return 0;
        }

        double turns = Math.Floor((value * ONE_OVER_LN2) + 0.5);
        double r = value - (turns * LN2_HIGH) - (turns * LN2_LOW);
        double tail = 1.0 / 6227020800;
        tail = (tail * r) + (1.0 / 479001600);
        tail = (tail * r) + (1.0 / 39916800);
        tail = (tail * r) + (1.0 / 3628800);
        tail = (tail * r) + (1.0 / 362880);
        tail = (tail * r) + (1.0 / 40320);
        tail = (tail * r) + (1.0 / 5040);
        tail = (tail * r) + (1.0 / 720);
        tail = (tail * r) + (1.0 / 120);
        tail = (tail * r) + (1.0 / 24);
        tail = (tail * r) + (1.0 / 6);
        tail = (tail * r) + 0.5;
        double fraction = 1 + (r + (r * r * tail));

        // 2의 거듭제곱을 한 번에 곱하면 지수가 double의 범위를 넘을 수 있어 둘로 나눈다.
        int exponent = (int)turns;
        int half = exponent / 2;
        return fraction * PowerOfTwo(half) * PowerOfTwo(exponent - half);
    }

    /// <summary>
    /// 자연로그다. 0이면 음의 무한대, 음수면 NaN이다.
    /// </summary>
    public static double Log(double value)
    {
        const double SMALLEST_NORMAL = 2.2250738585072014E-308;
        const double TWO_POW_54 = 18014398509481984;
        const double SQRT_TWO = 1.4142135623730951;

        if (double.IsNaN(value) || value < 0)
        {
            return double.NaN;
        }

        if (value == 0)
        {
            return double.NegativeInfinity;
        }

        if (double.IsInfinity(value))
        {
            return double.PositiveInfinity;
        }

        int exponent = -EXPONENT_BIAS;
        if (value < SMALLEST_NORMAL)
        {
            value *= TWO_POW_54;
            exponent -= 54;
        }

        long bits = BitConverter.DoubleToInt64Bits(value);
        exponent += (int)(bits >> FRACTION_BITS);
        double fraction = BitConverter.Int64BitsToDouble((bits & FRACTION_MASK) | ((long)EXPONENT_BIAS << FRACTION_BITS));
        if (fraction > SQRT_TWO)
        {
            fraction *= 0.5;
            exponent++;
        }

        // log(1 + f) = 2(s + s³/3 + s⁵/5 + …), s = f / (2 + f). f를 따로 빼 두어야 1 근처에서도 정확하다.
        double f = fraction - 1;
        double s = f / (2 + f);
        double z = s * s;
        double series = 2.0 / 23;
        series = (series * z) + (2.0 / 21);
        series = (series * z) + (2.0 / 19);
        series = (series * z) + (2.0 / 17);
        series = (series * z) + (2.0 / 15);
        series = (series * z) + (2.0 / 13);
        series = (series * z) + (2.0 / 11);
        series = (series * z) + (2.0 / 9);
        series = (series * z) + (2.0 / 7);
        series = (series * z) + (2.0 / 5);
        series = (series * z) + (2.0 / 3);
        series *= z;
        double halfSquare = f * f * 0.5;
        return (exponent * LN2_HIGH) - (halfSquare - ((s * (halfSquare + series)) + (exponent * LN2_LOW)) - f);
    }

    /// <summary>
    /// value를 exponent번 곱한다. 지수가 -64부터 64까지의 정수면 실제로 곱해서 구하므로 <c>Pow(10, 3)</c>은 정확히 1000이다.
    /// </summary>
    public static double Pow(double value, double exponent)
    {
        const double LARGEST_MULTIPLIED = 64;
        const double FIRST_ALWAYS_EVEN = 9007199254740992;

        if (exponent == 0 || value == 1)
        {
            return 1;
        }

        if (double.IsNaN(value) || double.IsNaN(exponent))
        {
            return double.NaN;
        }

        bool isWhole = exponent == Math.Floor(exponent);
        double size = Math.Abs(exponent);
        if (isWhole && size <= LARGEST_MULTIPLIED)
        {
            double product = Multiply(value, (int)size);
            return exponent < 0 ? 1 / product : product;
        }

        if (exponent == 0.5 && value > 0)
        {
            return Math.Sqrt(value);
        }

        if (value == -1 && double.IsInfinity(exponent))
        {
            return 1;
        }

        if (value < 0 && !isWhole && !double.IsInfinity(value))
        {
            return double.NaN;
        }

        double result = Exp(exponent * Log(Math.Abs(value)));
        bool isOdd = isWhole && size < FIRST_ALWAYS_EVEN && exponent % 2 != 0;
        return isOdd && double.IsNegative(value) ? -result : result;
    }

    /// <summary>
    /// start에서 end까지 amount만큼 간 값이다. 0이면 start, 1이면 end다.
    /// double.Lerp처럼 amount를 자르지 않으므로 1보다 크면 end를 지나간다. 0~1로 자르는 UnityEngine.Mathf.Lerp와 다르다.
    /// </summary>
    public static double Lerp(double start, double end, double amount) => (start * (1 - amount)) + (end * amount);

    // 각도를 π/2로 나눠 가장 가까운 배수를 빼고, 남은 -π/4~π/4만 급수로 구한다.
    private static double Turn(double radians, int quarter)
    {
        if (Math.Abs(radians) > LARGEST_EXACT)
        {
            radians %= TWO_PI;
        }

        double turns = Math.Floor((radians * TWO_OVER_PI) + 0.5);
        double r = radians - (turns * HALF_PI_1) - (turns * HALF_PI_2) - (turns * HALF_PI_3);
        return (((int)turns + quarter) & 3) switch
        {
            0 => SinNearZero(r),
            1 => CosNearZero(r),
            2 => -SinNearZero(r),
            _ => -CosNearZero(r)
        };
    }

    private static double SinNearZero(double r)
    {
        double z = r * r;
        double series = 1.0 / 355687428096000;
        series = (series * z) - (1.0 / 1307674368000);
        series = (series * z) + (1.0 / 6227020800);
        series = (series * z) - (1.0 / 39916800);
        series = (series * z) + (1.0 / 362880);
        series = (series * z) - (1.0 / 5040);
        series = (series * z) + (1.0 / 120);
        series = (series * z) - (1.0 / 6);
        return r + (r * z * series);
    }

    private static double CosNearZero(double r)
    {
        double z = r * r;
        double series = 1.0 / 20922789888000;
        series = (series * z) - (1.0 / 87178291200);
        series = (series * z) + (1.0 / 479001600);
        series = (series * z) - (1.0 / 3628800);
        series = (series * z) + (1.0 / 40320);
        series = (series * z) - (1.0 / 720);
        series = (series * z) + (1.0 / 24);

        // 1에서 z/2를 뺄 때 잃은 끝자리를 되찾아 더한다.
        double half = z * 0.5;
        double rough = 1 - half;
        return rough + ((1 - rough - half) + (z * z * series));
    }

    // 가장 가까운 ¼의 배수에서 시작해, 거기서 벗어난 만큼만 급수로 구한다.
    private static double AtanOfRatio(double ratio, out double rest)
    {
        int nearest = (int)((ratio * 4) + 0.5);
        double center = nearest * 0.25;
        double t = (ratio - center) / (1 + (ratio * center));
        double z = t * t;
        double series = -1.0 / 19;
        series = (series * z) + (1.0 / 17);
        series = (series * z) - (1.0 / 15);
        series = (series * z) + (1.0 / 13);
        series = (series * z) - (1.0 / 11);
        series = (series * z) + (1.0 / 9);
        series = (series * z) - (1.0 / 7);
        series = (series * z) + (1.0 / 5);
        series = (series * z) - (1.0 / 3);
        rest = ATAN_LOW[nearest] + (t * z * series) + (nearest == 0 ? 0 : t);
        return nearest == 0 ? t : ATAN_HIGH[nearest];
    }

    private static double Multiply(double value, int count)
    {
        double result = 1;
        while (count > 0)
        {
            if ((count & 1) != 0)
            {
                result *= value;
            }

            value *= value;
            count >>= 1;
        }

        return result;
    }

    private static double PowerOfTwo(int exponent) => BitConverter.Int64BitsToDouble((long)(exponent + EXPONENT_BIAS) << FRACTION_BITS);
}
