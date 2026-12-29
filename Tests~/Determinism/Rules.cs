using System;
using System.IO;
using System.Runtime.CompilerServices;
using DeterministicLockstep.Determinism;
using M = System.Math;
using static System.Math;

[assembly: Deterministic]

public static class Rules
{
    private static int _sequence;

    public static void Main(string[] args)
    {
        // 이 호출은 코드 수정, 자동 치환 어느 쪽으로 빌드해도 동일해야 한다.
        using var output = new StringWriter();
        using (new DeterminismTrace(output))
        {
            float time = 0.1f;
            double distance = 0.1;
            Func<double, double> cosine = M.Cos;
            Equal(cosine(distance), StableMath.Cos(distance));
            Equal(Math.Sin(Cos(distance)), StableMath.Sin(StableMath.Cos(distance)));
            Equal(double.Log(double.Exp(distance)), StableMath.Log(StableMath.Exp(distance)));
            Equal(M.Pow(y: Next(), x: Next()), 2);
            Equal(float.Atan2(time, 1), StableMathF.Atan2(time, 1));
            Equal(System.MathF.Pow(time, time), StableMathF.Pow(time, time));
            float position = MathF.Sin(time + time) * 3 + 0.25f;
            Equal(position, StableMathF.Sin(time + time) * 3 + 0.25f);
            Equal(float.Cos(0.5f), StableMathF.Cos(0.5f));
            Equal(Other.Sin(time), 42);
            Equal(new Damage() + new Damage(), 7);
            Equal(5 / 2, 2);
            Equal((float)(time + 1), time + 1);
            // 곱셈을 반올림하지 않고 뺄셈과 합치면 두 결과 모두 0이 아니다.
            float a = MathF.ScaleB(1, -13);
            double b = Math.ScaleB(1, -28);
            Equal((1f + a) * (1f - a) - 1f, 0);
            Equal((1d + b) * (1d - b) - 1d, 0);
            double? missing = null;
            if (missing + distance != null || _sequence != 2 || nameof(M.Sin) != "Sin" ||
                $"angle {Math.Sin(distance):F4}" != $"angle {StableMath.Sin(distance):F4}" ||
                !FilePath().EndsWith("Rules.cs") || FilePath().Contains("Deterministic" + Path.DirectorySeparatorChar))
            {
                throw new InvalidOperationException("식의 타입, 부수 효과, 원본 위치 또는 보간 결과가 달라졌습니다.");
            }
            Equal(double.Lerp(1, 3, distance), StableMath.Lerp(1, 3, distance));
            Equal(float.Lerp(amount: time, value1: 1, value2: 3), StableMathF.Lerp(1, 3, time));
            Equal(distance.DTLerp(3, 0.5), StableMath.Lerp(distance, 3, 0.5));
        }

        if (args is ["version"])
        {
            Console.WriteLine(DeterminismVersion.Combine(14, typeof(Rules).Assembly));
            return;
        }

        string trace = output.ToString();
        bool capture = args is ["trace"];
        if (capture != (trace.Length > 0) ||
            (capture && !(trace.Contains("Rules.cs:") && trace.Contains(" Sin f32 ") && trace.Contains(" Cos f64 ") &&
                          trace.Contains(" + f32 ") && trace.Contains(" * f64 "))))
        {
            throw new InvalidDataException("수학 추적 설정이 다릅니다.\n" + trace);
        }
        Console.WriteLine("OK");
        Console.Write(trace);
    }

    private static string FilePath([CallerFilePath] string path = "") => path;
    private static double Next() => ++_sequence;

    private static void Equal(double value, double expected)
    {
        if (BitConverter.DoubleToInt64Bits(value) != BitConverter.DoubleToInt64Bits(expected))
        {
            throw new InvalidOperationException($"{value:R} != {expected:R}");
        }
    }

    private static class Other
    {
        public static float Sin(float x) => 42;
    }

    private struct Damage
    {
        public static double operator +(Damage a, Damage b) => 7;
    }
}
