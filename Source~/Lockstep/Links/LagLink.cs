using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace DeterministicLockstep;

/// <summary>
/// 멀리 있는 사람과 하는 것처럼 일부러 늦게 받는다. 한 컴퓨터에서 지연을 시험할 때 다른 줄에 덧씌운다. 받는 쪽만 늦으므로 왕복을 흉내 내려면 양쪽 끝에 씌운다.
/// </summary>
public sealed class LagLink : ILink
{
    private readonly ILink _link;
    private readonly LagProfile _profile;
    private readonly Func<double> _clock;
    private readonly Random _random;
    private readonly Queue<(double Time, byte[] Message)> _waiting = new();
    private double _lastTime;

    public bool IsOpen => _link.IsOpen || _waiting.Count > 0;

    /// <param name="clock">초로 재는 시계. <see cref="RoomOptions.Clock"/>과 같은 것을 쓴다</param>
    public LagLink(ILink link, LagProfile profile, Func<double> clock, int seed)
    {
        _link = link;
        _profile = profile;
        _clock = clock;
        _random = new Random(seed);
    }

    public void Send(byte[] message) => _link.Send(message);

    public bool TryReceive([NotNullWhen(true)] out byte[]? message)
    {
        while (_link.TryReceive(out byte[]? arrived))
        {
            double delay = _profile.Delay + (_random.NextDouble() * _profile.Jitter) + (_random.NextDouble() < _profile.Loss ? _profile.ResendDelay : 0);
            _lastTime = Math.Max(_lastTime, _clock() + delay); // 하나가 늦으면 뒤에 온 것도 같이 기다린다.
            _waiting.Enqueue((_lastTime, arrived));
        }

        message = _waiting.Count > 0 && _waiting.Peek().Time <= _clock() ? _waiting.Dequeue().Message : null;
        return message != null;
    }

    public void Dispose() => _link.Dispose();
}

/// <param name="Delay">한쪽으로 가는 데 걸리는 시간(초)</param>
/// <param name="Jitter">거기에 더해지는 흔들림의 최대(초)</param>
/// <param name="Loss">잃어버려서 다시 보내는 비율(0~1)</param>
public readonly record struct LagProfile(double Delay, double Jitter = 0, double Loss = 0)
{
    /// <summary>
    /// 잃어버린 것을 알아채고 다시 보내는 데 걸리는 시간이다. 보통 왕복 시간보다 조금 길다.
    /// </summary>
    public double ResendDelay => (Delay * 2) + 0.05;
}
