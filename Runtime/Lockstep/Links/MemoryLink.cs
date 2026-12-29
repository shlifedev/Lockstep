using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace DeterministicLockstep;

/// <summary>
/// 한 프로그램 안에서 잇는 문이다. 통신 없이 여러 명이 하는 판을 테스트할 때 쓴다.
/// </summary>
public sealed class MemoryListener : ILinkListener
{
    private readonly Queue<ILink> _arrived = new();

    /// <summary>
    /// 새 줄을 잇고 들어가는 쪽 끝을 돌려준다.
    /// </summary>
    public ILink Connect()
    {
        var mine = new MemoryLink();
        var theirs = new MemoryLink();
        mine.Other = theirs;
        theirs.Other = mine;
        _arrived.Enqueue(theirs);
        return mine;
    }

    public bool TryAccept([NotNullWhen(true)] out ILink? link) => _arrived.TryDequeue(out link);

    public void Dispose()
    {
        while (_arrived.TryDequeue(out ILink? link))
        {
            link.Dispose();
        }
    }

    private sealed class MemoryLink : ILink
    {
        private readonly Queue<byte[]> _incoming = new();

        public MemoryLink Other = null!;

        public bool IsOpen { get; private set; } = true;

        public void Send(byte[] message)
        {
            if (IsOpen)
            {
                Other._incoming.Enqueue(message);
            }
        }

        public bool TryReceive([NotNullWhen(true)] out byte[]? message) => _incoming.TryDequeue(out message);

        public void Dispose()
        {
            IsOpen = false;
            Other.IsOpen = false;
        }
    }
}
