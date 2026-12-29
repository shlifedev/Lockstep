using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace System
{
    /// <summary>
    /// 공유 소스가 쓰는 .NET 10 멤버 가운데 .NET Standard 2.1에 없는 것을 같은 이름으로 채운다.
    /// </summary>
    internal static class MissingApis
    {
        extension(Array)
        {
            public static int MaxLength => 0x7FFFFFC7;
        }

        extension(Enum)
        {
            public static bool IsDefined<TEnum>(TEnum value) where TEnum : struct, Enum =>
                Array.IndexOf(EnumCache<TEnum>.VALUES, value) >= 0;

            public static string? GetName<TEnum>(TEnum value) where TEnum : struct, Enum => Enum.GetName(typeof(TEnum), value);

            public static TEnum[] GetValues<TEnum>() where TEnum : struct, Enum => (TEnum[])Enum.GetValues(typeof(TEnum));
        }

        extension(char)
        {
            public static bool IsAsciiLetterOrDigit(char value) => value < 128 && char.IsLetterOrDigit(value);
        }

        extension(int)
        {
            public static int CreateSaturating(Int128 value) => (int)Int128.Clamp(value, int.MinValue, int.MaxValue);

            // NaN은 .NET처럼 0이다.
            public static int CreateSaturating(double value) =>
                double.IsNaN(value) ? 0 : value >= int.MaxValue ? int.MaxValue : value <= int.MinValue ? int.MinValue : (int)value;
        }

        extension(double)
        {
            public static double ExpM1(double value) => Math.Exp(value) - 1;
        }

        extension(Math)
        {
            public static double CopySign(double magnitude, double sign) => BitConverter.Int64BitsToDouble(
                (BitConverter.DoubleToInt64Bits(magnitude) & long.MaxValue) | (BitConverter.DoubleToInt64Bits(sign) & long.MinValue));

            public static double BitDecrement(double value)
            {
                long bits = BitConverter.DoubleToInt64Bits(value);
                if (double.IsNaN(value) || double.IsNegativeInfinity(value))
                {
                    return value;
                }

                return value == 0 ? -double.Epsilon : BitConverter.Int64BitsToDouble(value > 0 ? bits - 1 : bits + 1);
            }
        }

        extension(MathF)
        {
            public static float BitDecrement(float value)
            {
                int bits = BitConverter.SingleToInt32Bits(value);
                if (float.IsNaN(value) || float.IsNegativeInfinity(value))
                {
                    return value;
                }

                return value == 0 ? -float.Epsilon : BitConverter.Int32BitsToSingle(value > 0 ? bits - 1 : bits + 1);
            }
        }

        // 음수의 비트 수는 .NET과 셈이 다르다. 공유 소스는 0 이상만 넘긴다.
        public static long GetBitLength(this BigInteger value)
        {
            byte[] bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
            return value.IsZero ? 0 : bytes.Length * 8L - (BitOperations.LeadingZeroCount((ulong)bytes[0]) - 56);
        }

        public static bool Contains<T>(this ReadOnlySpan<T> span, T value) where T : IEquatable<T> => span.IndexOf(value) >= 0;

        private static class EnumCache<TEnum> where TEnum : struct, Enum
        {
            internal static readonly TEnum[] VALUES = Enum.GetValues<TEnum>();
        }
    }
}

namespace System.Linq
{
    internal static class MissingLinq
    {
        public static IEnumerable<T[]> Chunk<T>(this IEnumerable<T> source, int size) =>
            source.Select((item, index) => (item, index)).GroupBy(pair => pair.index / size, pair => pair.item).Select(group => group.ToArray());
    }
}

namespace System.Numerics
{
    internal static class BitOperations
    {
        public static uint RotateRight(uint value, int offset) => (value >> offset) | (value << (32 - offset));

        public static int LeadingZeroCount(ulong value)
        {
            int count = 64;
            while (value != 0)
            {
                value >>= 1;
                count--;
            }

            return count;
        }

        public static int TrailingZeroCount(ulong value) => value == 0 ? 64 : 63 - LeadingZeroCount(value & (0 - value));
    }
}

namespace System.Runtime.CompilerServices
{
    internal static class Unsafe
    {
        public static int SizeOf<T>() where T : unmanaged
        {
            Span<T> one = stackalloc T[1];
            return MemoryMarshal.AsBytes(one).Length;
        }
    }
}

namespace System.Runtime.InteropServices
{
    internal static class MissingMarshal
    {
        extension(MemoryMarshal)
        {
            public static void Write<T>(Span<byte> destination, in T value) where T : unmanaged
            {
                T copy = value;
                MemoryMarshal.Write(destination, ref copy);
            }
        }
    }

    internal static class CollectionsMarshal
    {
        // 목록 안의 배열을 꺼낼 공개 API가 없어 유니티 6에서는 사본을 준다.
        public static Span<T> AsSpan<T>(List<T> list) => list.ToArray();
    }
}
