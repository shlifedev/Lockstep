using System;
using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 줄 하나를 지켜본다. 조용할 때는 살아 있다고 알리고, 상대가 오래 조용하면 끊는다. 인터넷이 갑자기 끊긴 것은 줄만 봐서는 오래 지나야 안다.
/// </summary>
internal sealed class Peer : IDisposable
{
    private const double PING_SECONDS = 2;

    private readonly ILink _link;
    private readonly RoomOptions _options;
    private double _heardTime;
    private double _sentTime;

    public bool IsOpen => _link.IsOpen;

    public Peer(ILink link, RoomOptions options)
    {
        _link = link;
        _options = options;
        _heardTime = _sentTime = options.Clock();
    }

    public void Send(byte[] message)
    {
        _sentTime = _options.Clock();
        _link.Send(message);
    }

    /// <summary>
    /// 도착한 것을 모두 넘긴다. 약속과 다른 것이 오면 줄을 끊는다.
    /// </summary>
    public void Read(Action<EMessage, BinaryReader> handle)
    {
        try
        {
            while (_link.TryReceive(out byte[]? message))
            {
                _heardTime = _options.Clock();
                EMessage type = Message.Open(message, out BinaryReader body);
                if (type != EMessage.Ping)
                {
                    handle(type, body);
                }
            }
        }
        catch (Exception exception) when (exception is BadMessageException or EndOfStreamException)
        {
            _link.Dispose();
        }

        double now = _options.Clock();
        if (now - _heardTime > _options.SilenceSeconds)
        {
            _link.Dispose();
        }
        else if (now - _sentTime > PING_SECONDS)
        {
            Send(Message.Ping);
        }
    }

    public void Dispose() => _link.Dispose();
}
