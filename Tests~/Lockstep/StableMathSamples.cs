using System;
using DeterministicLockstep.Determinism;

namespace DeterministicLockstep.Tests;

/// <summary>
/// 넓은 범위의 입력으로 구한 결과를 함수마다 숫자 하나로 줄인다. 모든 기기에서 이 값이 같아야 한다.
/// </summary>
public static class StableMathSamples
{
    private const int COUNT = 200_000;

    public static ulong GetDigest(string function)
    {
        var log = new StateLog(1);
        ulong seed = 20261227;
        ulong digest = 0;
        for (int index = 0; index < COUNT; index++)
        {
            // 절반은 게임에서 흔한 크기, 절반은 아무 비트나 넣는다. 무한대와 NaN도 섞인다.
            bool isWild = (index & 1) != 0;
            double a = Next(ref seed, isWild);
            double b = Next(ref seed, isWild);
            double value = function switch
            {
                "Sin" => StableMath.Sin(a),
                "Cos" => StableMath.Cos(a),
                "Atan2" => StableMath.Atan2(a, b),
                "Exp" => StableMath.Exp(isWild ? a : a * 0.01),
                "Log" => StableMath.Log(isWild ? a : Math.Abs(a)),
                "Pow" => StableMath.Pow(isWild ? a : Math.Abs(a), isWild ? b : b * 0.01),
                "Lerp" => StableMath.Lerp(a, b, isWild ? a : b * 0.001),
                _ => throw new ArgumentOutOfRangeException(nameof(function))
            };
            log.Begin(index);
            log.Add("digest", digest);
            log.Add(function, value);
            digest = log.End();
        }

        return digest;
    }

    private static double Next(ref ulong seed, bool isWild)
    {
        // SplitMix64다.
        seed = unchecked(seed + 0x9E3779B97F4A7C15);
        ulong bits = seed;
        bits = unchecked((bits ^ (bits >> 30)) * 0xBF58476D1CE4E5B9);
        bits = unchecked((bits ^ (bits >> 27)) * 0x94D049BB133111EB);
        bits ^= bits >> 31;
        return isWild ? BitConverter.Int64BitsToDouble((long)bits) : ((long)(bits >> 12) - (1L << 51)) * (2000.0 / (1L << 52));
    }
}
