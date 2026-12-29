using System;
using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 친구가 들어간 방이다. 판은 방장이 고르고, 부르면 따라간다.
/// </summary>
public sealed class GuestRoom : Room
{
    private readonly Guid _key;
    private Peer _host;
    private byte[] _card;
    private bool _isClosed;

    public override bool IsHost => false;
    public override bool IsOpen => !_isClosed;

    /// <summary>
    /// 줄이 끊겨서 하던 판을 멈춰 두고 있다. 방장이 다시 받아 줄 때까지 참이다.
    /// </summary>
    public bool IsLost { get; private set; }

    /// <summary>
    /// 새 줄을 이어 <see cref="Reconnect"/>에 넘겨야 한다. 넘긴 줄로 방장의 대답을 기다리는 동안에는 거짓이다.
    /// </summary>
    public bool NeedsLink => IsLost && !_isClosed && !_host.IsOpen;

    /// <param name="card">방에서 보여 줄 내 카드. 이름이나 직업을 게임이 담는다</param>
    /// <param name="key">끊겼다가 돌아왔을 때 방장이 나를 알아보는 표다. 새로 들어갈 때마다 새로 만들고, 저장해 두면 게임을 껐다 켜도 하던 판으로 돌아간다.
    /// 넘기지 않으면 끊기는 대로 방이 끝난다</param>
    public GuestRoom(RoomOptions options, ILink link, byte[] card, Guid key = default) : base(options)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(card);

        _key = key;
        _card = card;
        _host = Greet(link);
    }

    /// <summary>
    /// 끊긴 방에 새 줄로 다시 들어간다. 방장이 받아 주면 끊긴 사이의 틱을 받아 하던 판을 이어 간다.
    /// </summary>
    public void Reconnect(ILink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (!NeedsLink)
        {
            throw new InvalidOperationException("줄이 끊겨 기다리는 방이 아닙니다.");
        }

        _host = Greet(link);
    }

    /// <summary>
    /// 더 기다리지 않는다. 방이 끝나고, 하던 판은 혼자 이어 간다.
    /// </summary>
    public void GiveUp()
    {
        if (IsLost && !_isClosed)
        {
            Close();
        }
    }

    public override void SetCard(byte[] card)
    {
        base.SetCard(card);
        _card = card;
    }

    public override void Dispose()
    {
        _isClosed = true;
        _host.Dispose();
        base.Dispose();
    }

    private protected override void PollLinks()
    {
        if (_isClosed)
        {
            return;
        }

        _host.Read(HandleFromHost);
        if (_isClosed || (_host.IsOpen && !IsLost))
        {
            return;
        }

        if (_key == Guid.Empty || !HoldsRun)
        {
            Close(); // 돌아갈 판이 없다.
        }
        else if (!IsLost)
        {
            IsLost = true;
            HoldRun();
            Tell(ERoomNews.Lost);
        }
    }

    private protected override void HandleFromHost(EMessage type, BinaryReader body)
    {
        switch (type)
        {
            case EMessage.Refused:
                Close(Message.ReadEnum<ERoomNews>(body));
                return;
            case EMessage.Closed:
                Close();
                return;
        }

        base.HandleFromHost(type, body);
        if (type == EMessage.Roster && IsLost)
        {
            IsLost = false;
            ResumeRun();
        }
    }

    private protected override void SendToHost(byte[] message) => _host.Send(message);

    private Peer Greet(ILink link)
    {
        var host = new Peer(link, Options);
        host.Send(Message.Write(EMessage.Hello, writer =>
        {
            Handshake.Write(writer, Options);
            Message.WriteBytes(writer, _card);
            Message.WriteKey(writer, _key);
        }));
        return host;
    }

    private void Close(ERoomNews reason = ERoomNews.Disconnected)
    {
        _isClosed = true;
        IsLost = false;
        _host.Dispose();
        LoseHost();
        Tell(reason);
    }
}
