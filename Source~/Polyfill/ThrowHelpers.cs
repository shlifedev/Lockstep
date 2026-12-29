using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace System;

/// <summary>
/// .NET 10의 예외 도우미를 같은 이름으로 채운다. 공유 소스는 <c>ArgumentNullException.ThrowIfNull(x)</c>를 그대로 쓴다.
/// </summary>
internal static class ThrowHelpers
{
    extension(ArgumentNullException)
    {
        public static void ThrowIfNull(object? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
        {
            if (argument is null)
            {
                throw new ArgumentNullException(paramName);
            }
        }
    }

    extension(ArgumentException)
    {
        public static void ThrowIfNullOrEmpty(string? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
        {
            ArgumentNullException.ThrowIfNull(argument, paramName);
            if (argument!.Length == 0)
            {
                throw new ArgumentException("The value cannot be an empty string.", paramName);
            }
        }

        public static void ThrowIfNullOrWhiteSpace(string? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
        {
            ArgumentNullException.ThrowIfNull(argument, paramName);
            if (string.IsNullOrWhiteSpace(argument))
            {
                throw new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.", paramName);
            }
        }
    }

    extension(ArgumentOutOfRangeException)
    {
        public static void ThrowIfNegative<T>(T value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
            where T : struct, IComparable<T> =>
            ThrowUnless(value.CompareTo(default) >= 0, value, paramName, "a non-negative");

        public static void ThrowIfNegativeOrZero<T>(T value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
            where T : struct, IComparable<T> =>
            ThrowUnless(value.CompareTo(default) > 0, value, paramName, "a non-negative and non-zero");

        public static void ThrowIfLessThan<T>(T value, T other, [CallerArgumentExpression(nameof(value))] string? paramName = null)
            where T : IComparable<T> =>
            ThrowUnless(value.CompareTo(other) >= 0, value, paramName, $"greater than or equal to '{other}' as");

        public static void ThrowIfGreaterThan<T>(T value, T other, [CallerArgumentExpression(nameof(value))] string? paramName = null)
            where T : IComparable<T> =>
            ThrowUnless(value.CompareTo(other) <= 0, value, paramName, $"less than or equal to '{other}' as");

        public static void ThrowIfGreaterThanOrEqual<T>(T value, T other, [CallerArgumentExpression(nameof(value))] string? paramName = null)
            where T : IComparable<T> =>
            ThrowUnless(value.CompareTo(other) < 0, value, paramName, $"less than '{other}' as");
    }

    private static void ThrowUnless(bool isValid, object? value, string? paramName, string expected)
    {
        if (!isValid)
        {
            throw new ArgumentOutOfRangeException(paramName, value, $"{paramName} ('{value}') must be {expected} value.");
        }
    }
}
