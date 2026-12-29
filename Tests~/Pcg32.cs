using System;
using System.Numerics;

namespace DeterministicLockstep.Tests;

/// <summary>
/// 고정 시퀀스를 사용하는 결정론적 PCG32 의사난수 생성기다.
/// 같은 시드나 <see cref="FromState"/>로 복원한 동일한 <see cref="State"/>에서는 항상 같은 수열을 생성한다.
/// </summary>
public sealed class Pcg32
{
    private const ulong MULTIPLIER = 6364136223846793005UL;
    private const ulong INCREMENT = (54UL << 1) | 1UL;

    private ulong _state;

    public ulong State => _state;

    public Pcg32(int seed)
    {
        _state = INCREMENT + unchecked((uint)seed);
        NextUInt32();
    }

    private Pcg32()
    {
    }

    /// <summary>
    /// 저장된 내부 <see cref="State"/> 값을 추가 전진 없이 그대로 복원한 인스턴스를 만든다.
    /// </summary>
    public static Pcg32 FromState(ulong state) => new() { _state = state };

    public int NextInt(int exclusiveMax)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(exclusiveMax);

        uint bound = (uint)exclusiveMax;
        uint threshold = unchecked(0U - bound) % bound;
        uint sample;
        do
        {
            sample = NextUInt32();
        }
        while (sample < threshold);

        return (int)(sample % bound);
    }

    private uint NextUInt32()
    {
        ulong previous = _state;
        _state = unchecked(previous * MULTIPLIER + INCREMENT);
        uint bits = unchecked((uint)(((previous >> 18) ^ previous) >> 27));
        int rotation = (int)(previous >> 59);
        return (bits >> rotation) | (bits << (-rotation & 31));
    }
}
