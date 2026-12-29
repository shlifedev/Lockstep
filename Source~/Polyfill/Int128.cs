using System.Numerics;

namespace System;

/// <summary>
/// .NET의 <c>UInt128</c> 가운데 스탯 계산이 쓰는 부분이다. 넘침은 .NET처럼 하위 128비트만 남긴다.
/// </summary>
internal readonly struct UInt128(ulong upper, ulong lower) : IEquatable<UInt128>, IComparable<UInt128>
{
    internal readonly ulong _upper = upper;
    internal readonly ulong _lower = lower;

    public static UInt128 LeadingZeroCount(UInt128 value) => (uint)(value._upper != 0
        ? BitOperations.LeadingZeroCount(value._upper) : 64 + BitOperations.LeadingZeroCount(value._lower));

    public static UInt128 TrailingZeroCount(UInt128 value) => (uint)(value._lower != 0
        ? BitOperations.TrailingZeroCount(value._lower) : 64 + BitOperations.TrailingZeroCount(value._upper));

    public static implicit operator UInt128(ulong value) => new(0, value);
    public static explicit operator UInt128(int value) => new((ulong)((long)value >> 63), (ulong)value);
    public static explicit operator int(UInt128 value) => (int)value._lower;
    public static explicit operator Int128(UInt128 value) => new(value._upper, value._lower);
    public static implicit operator BigInteger(UInt128 value) => ((BigInteger)value._upper << 64) + value._lower;

    public static UInt128 operator +(UInt128 left, UInt128 right)
    {
        ulong lower = left._lower + right._lower;
        return new(left._upper + right._upper + (lower < left._lower ? 1UL : 0UL), lower);
    }

    public static UInt128 operator -(UInt128 left, UInt128 right) =>
        new(left._upper - right._upper - (left._lower < right._lower ? 1UL : 0UL), left._lower - right._lower);

    public static UInt128 operator *(UInt128 left, UInt128 right)
    {
        // 하위 64비트끼리의 곱만 128비트로 펼친다. 나머지 곱은 상위 64비트에만 남는다.
        ulong a = left._lower >> 32, b = (uint)left._lower, c = right._lower >> 32, d = (uint)right._lower;
        ulong middle = a * d + ((b * d) >> 32);
        ulong carry = b * c + (uint)middle;
        ulong upper = a * c + (middle >> 32) + (carry >> 32);
        return new(upper + left._upper * right._lower + left._lower * right._upper, left._lower * right._lower);
    }

    public static UInt128 operator /(UInt128 left, UInt128 right) => DivRem(left, right).Quotient;
    public static UInt128 operator %(UInt128 left, UInt128 right) => DivRem(left, right).Remainder;

    public static UInt128 operator <<(UInt128 value, int shift) => (shift &= 127) switch
    {
        0 => value,
        >= 64 => new(value._lower << (shift - 64), 0),
        _ => new((value._upper << shift) | (value._lower >> (64 - shift)), value._lower << shift)
    };

    public static UInt128 operator >>(UInt128 value, int shift) => (shift &= 127) switch
    {
        0 => value,
        >= 64 => new(0, value._upper >> (shift - 64)),
        _ => new(value._upper >> shift, (value._lower >> shift) | (value._upper << (64 - shift)))
    };

    public static bool operator ==(UInt128 left, UInt128 right) => left._upper == right._upper && left._lower == right._lower;
    public static bool operator !=(UInt128 left, UInt128 right) => !(left == right);
    public static bool operator <(UInt128 left, UInt128 right) =>
        left._upper < right._upper || (left._upper == right._upper && left._lower < right._lower);
    public static bool operator >(UInt128 left, UInt128 right) => right < left;
    public static bool operator <=(UInt128 left, UInt128 right) => !(right < left);
    public static bool operator >=(UInt128 left, UInt128 right) => !(left < right);

    public bool Equals(UInt128 other) => this == other;
    public override bool Equals(object? obj) => obj is UInt128 other && this == other;
    public override int GetHashCode() => HashCode.Combine(_upper, _lower);
    public int CompareTo(UInt128 other) => this < other ? -1 : this > other ? 1 : 0;

    private static (UInt128 Quotient, UInt128 Remainder) DivRem(UInt128 left, UInt128 right)
    {
        if (right == 0)
        {
            throw new DivideByZeroException();
        }

        if (left < right)
        {
            return (0, left);
        }

        if (left._upper == 0)
        {
            return (left._lower / right._lower, left._lower % right._lower);
        }

        // 맨 위 비트를 맞춘 뒤 한 비트씩 뺀다. 몫의 비트 수만큼만 돈다.
        int shift = (int)LeadingZeroCount(right) - (int)LeadingZeroCount(left);
        UInt128 divisor = right << shift;
        UInt128 quotient = 0;
        for (; shift >= 0; shift--)
        {
            quotient <<= 1;
            if (left >= divisor)
            {
                left -= divisor;
                quotient += 1;
            }
            divisor >>= 1;
        }

        return (quotient, left);
    }
}

/// <summary>
/// .NET의 <c>Int128</c> 가운데 스탯 계산이 쓰는 부분이다. 2의 보수이고 넘침은 .NET처럼 하위 128비트만 남긴다.
/// </summary>
internal readonly struct Int128(ulong upper, ulong lower) : IEquatable<Int128>, IComparable<Int128>, IFormattable
{
    private readonly ulong _upper = upper;
    private readonly ulong _lower = lower;

    public static Int128 One => 1;
    public static Int128 MinValue => new(1UL << 63, 0);
    public static Int128 MaxValue => new(ulong.MaxValue >> 1, ulong.MaxValue);

    public static Int128 Clamp(Int128 value, Int128 min, Int128 max) => value < min ? min : value > max ? max : value;

    public static Int128 CreateSaturating(BigInteger value) =>
        value < (BigInteger)MinValue ? MinValue : value > (BigInteger)MaxValue ? MaxValue : (Int128)value;

    public static implicit operator Int128(int value) => (long)value;
    public static implicit operator Int128(long value) => new((ulong)(value >> 63), (ulong)value);
    public static explicit operator int(Int128 value) => (int)value._lower;
    public static explicit operator UInt128(Int128 value) => new(value._upper, value._lower);
    public static implicit operator BigInteger(Int128 value) => ((BigInteger)(long)value._upper << 64) + value._lower;
    public static explicit operator decimal(Int128 value) => (decimal)(BigInteger)value;

    public static explicit operator Int128(BigInteger value) => value >= (BigInteger)MinValue && value <= (BigInteger)MaxValue
        ? new((ulong)((value >> 64) & ulong.MaxValue), (ulong)(value & ulong.MaxValue))
        : throw new OverflowException();

    public static Int128 operator +(Int128 left, Int128 right) => (Int128)((UInt128)left + (UInt128)right);
    public static Int128 operator -(Int128 left, Int128 right) => (Int128)((UInt128)left - (UInt128)right);
    public static Int128 operator -(Int128 value) => (Int128)(0 - (UInt128)value);
    public static Int128 operator *(Int128 left, Int128 right) => (Int128)((UInt128)left * (UInt128)right);
    public static Int128 operator <<(Int128 value, int shift) => (Int128)((UInt128)value << shift);

    public static Int128 operator /(Int128 left, Int128 right)
    {
        var quotient = (Int128)(Magnitude(left) / Magnitude(right));
        return IsNegative(left) != IsNegative(right) ? -quotient : quotient;
    }

    public static bool operator ==(Int128 left, Int128 right) => left._upper == right._upper && left._lower == right._lower;
    public static bool operator !=(Int128 left, Int128 right) => !(left == right);
    public static bool operator <(Int128 left, Int128 right) =>
        (long)left._upper < (long)right._upper || (left._upper == right._upper && left._lower < right._lower);
    public static bool operator >(Int128 left, Int128 right) => right < left;
    public static bool operator <=(Int128 left, Int128 right) => !(right < left);
    public static bool operator >=(Int128 left, Int128 right) => !(left < right);

    public bool Equals(Int128 other) => this == other;
    public override bool Equals(object? obj) => obj is Int128 other && this == other;
    public override int GetHashCode() => HashCode.Combine(_upper, _lower);
    public int CompareTo(Int128 other) => this < other ? -1 : this > other ? 1 : 0;
    public override string ToString() => ToString(null, null);
    public string ToString(string? format, IFormatProvider? provider) => ((BigInteger)this).ToString(format, provider);

    private static bool IsNegative(Int128 value) => (long)value._upper < 0;
    private static UInt128 Magnitude(Int128 value) => (UInt128)(IsNegative(value) ? -value : value);
}
