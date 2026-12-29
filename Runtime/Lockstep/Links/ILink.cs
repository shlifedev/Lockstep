using System;
using System.Diagnostics.CodeAnalysis;

namespace DeterministicLockstep;

/// <summary>
/// 다른 사람 한 명과 이어진 줄이다. 보낸 것은 보낸 순서대로 빠짐없이 도착해야 한다.
/// 스팀 같은 다른 통신을 쓰려면 이것과 <see cref="ILinkListener"/>를 만들어 끼운다.
/// </summary>
public interface ILink : IDisposable
{
    /// <summary>
    /// 아직 이어져 있는지다. 끊긴 뒤에도 먼저 도착해 있던 것은 꺼낼 수 있다.
    /// </summary>
    bool IsOpen { get; }

    void Send(byte[] message);

    /// <summary>
    /// 도착한 것을 하나 꺼낸다. 기다리지 않고 바로 돌아온다.
    /// </summary>
    bool TryReceive([NotNullWhen(true)] out byte[]? message);
}

/// <summary>
/// 방장이 친구를 받는 문이다.
/// </summary>
public interface ILinkListener : IDisposable
{
    bool TryAccept([NotNullWhen(true)] out ILink? link);
}
