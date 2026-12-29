using System;
using System.Collections.Generic;
using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 같이 다니는 사람들이다. 마을과 던전을 오가도 이어지고, 판을 시작할 때마다 세션을 새로 만든다.
/// 이벤트는 모두 <see cref="Poll"/> 안에서만 불린다.
/// </summary>
public abstract class Room : IDisposable
{
    private readonly Queue<Action> _news = new();
    private int? _calledRun; // 가겠다고 대답하고 시작을 기다리는 판
    private RunStart? _starting; // 시작을 받았고 게임을 불러오는 판
    private bool _isStartingAlone;
    private IRelaySession? _session;
    private int? _sessionRun;
    private int _sessionSeats;
    private bool _isHolding; // 줄이 끊겨서 하던 판을 붙들고 있다

    private protected RoomOptions Options { get; }

    public abstract bool IsHost { get; }
    public abstract bool IsOpen { get; }

    /// <summary>
    /// 이 방에서 내 번호다. 아직 못 들어갔으면 -1이다.
    /// </summary>
    public int MyId { get; private protected set; } = -1;

    /// <summary>
    /// 방에 있는 사람들이다. 방장이 맨 앞이고 나도 들어 있다. 아직 못 들어갔으면 비어 있다.
    /// </summary>
    public IReadOnlyList<RoomMember> Members { get; private protected set; } = [];

    /// <summary>
    /// 같이 떠나기로 하고 준비하는 중이다. 캐릭터를 이미 보냈으므로, 이 사이에 장비를 바꿔도 그 판에는 들고 가지 못한다.
    /// </summary>
    public bool IsDeparting => _calledRun != null || _starting != null;

    // 돌아갈 판이 있다. 하고 있거나, 시작을 받고 불러오는 중이다.
    private protected bool HoldsRun => _session != null || (_starting != null && !_isStartingAlone);

    /// <summary>
    /// 다 같이 판을 시작한다. 받은 내용으로 게임을 만들고 <see cref="Attach"/>를 부른다.
    /// </summary>
    public event Action<RunStart>? Started;

    public event Action<ERoomNews>? Heard;

    /// <summary>
    /// 다른 사람이 <see cref="SendNote"/>로 보낸 것이 왔다. 보낸 사람의 번호와 내용이다.
    /// </summary>
    public event Action<int, byte[]>? NoteReceived;

    /// <summary>
    /// 이 틱의 상태가 서로 달랐다. 그 판에 있던 모두에게 오므로, 각자 그 틱의 값을 파일로 남겨 견준다.
    /// </summary>
    public event Action<int>? DesyncFound;

    private protected Room(RoomOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
    }

    /// <summary>
    /// 모인 입력을 보내고 도착한 것을 처리한다. 매 프레임 틱을 돌리기 전에 부른다. 화면을 불러오는 중에도 불러야 끊기지 않는다.
    /// </summary>
    public void Poll()
    {
        _session?.Flush();
        PollLinks();
        while (_news.TryDequeue(out Action? news))
        {
            news();
        }
    }

    /// <summary>
    /// 받은 시작 정보로 만든 게임을 넘기고, 그 판을 돌릴 세션을 받는다. 모두가 부르면 첫 틱이 시작된다.
    /// 불러오는 사이에 두고 갔거나 끊겼으면 처음부터 혼자 하는 세션이 된다.
    /// </summary>
    public RelaySession<TInput> Attach<TInput>(RunStart start, ILockstepGame<TInput> game, IInputSerializer<TInput> serializer)
    {
        ArgumentNullException.ThrowIfNull(start);

        var session = new RelaySession<TInput>(this, start, Options, game, serializer);
        if (start != _starting || _isStartingAlone || !IsOpen)
        {
            _starting = start == _starting ? null : _starting;
            ((IRelaySession)session).GoAlone();
            return session;
        }

        _starting = null;
        _session = session;
        _sessionRun = start.Id;
        if (_isHolding)
        {
            _session.Hold();
        }
        else if (start.IsRejoin)
        {
            AskHistory();
        }
        else
        {
            SendReady(start.Id);
        }

        return session;
    }

    /// <summary>
    /// 하던 판이나 불러오던 판에서 빠진다. 방에는 남는다.
    /// </summary>
    public void LeaveRun()
    {
        if ((_sessionRun ?? _starting?.Id) is { } run)
        {
            _session?.Flush();
            SendToHost(EMessage.Quit, writer => writer.Write(run));
        }

        _starting = null;
        DropSession();
    }

    /// <summary>
    /// 방에서 보여 줄 내 카드를 바꾼다.
    /// </summary>
    public virtual void SetCard(byte[] card)
    {
        ArgumentNullException.ThrowIfNull(card);
        SendToHost(EMessage.Card, writer => Message.WriteBytes(writer, card));
    }

    /// <summary>
    /// 판과 상관없이 방의 다른 사람 모두에게 보낸다. 마을에서의 위치나 채팅처럼 조금 달라도 되는 것에 쓴다.
    /// </summary>
    public void SendNote(byte[] note)
    {
        ArgumentNullException.ThrowIfNull(note);
        SendToHost(EMessage.Note, writer => Message.WriteBytes(writer, note));
    }

    public virtual void Dispose()
    {
        _calledRun = null;
        _isStartingAlone = true;
        DropSession();
        _news.Clear();
    }

    internal void SendInputs(int run, IReadOnlyList<byte[]> inputs)
    {
        for (int sent = 0; sent < inputs.Count; sent += Message.MAX_INPUTS)
        {
            int from = sent;
            int count = Math.Min(inputs.Count - from, Message.MAX_INPUTS);
            SendToHost(EMessage.Input, writer =>
            {
                writer.Write(run);
                writer.Write((ushort)count);
                for (int index = from; index < from + count; index++)
                {
                    Message.WriteBytes(writer, inputs[index]);
                }
            });
        }
    }

    internal void SendChecksum(int run, int tick, ulong checksum) => SendToHost(EMessage.Checksum, writer =>
    {
        writer.Write(run);
        writer.Write(tick);
        writer.Write(checksum);
    });

    internal void SendReady(int run) => SendToHost(EMessage.Ready, writer => writer.Write(run));

    /// <summary>
    /// 방장이 조작을 돌려줬다.
    /// </summary>
    internal void TellRejoined() => Tell(ERoomNews.Rejoined);

    /// <summary>
    /// 돌릴 틱이 바닥났다. 방장이면 바로 하나 만든다.
    /// </summary>
    internal virtual void Pull(int run)
    {
    }

    private protected abstract void PollLinks();

    private protected abstract void SendToHost(byte[] message);

    private protected void Tell(ERoomNews news) => _news.Enqueue(() => Heard?.Invoke(news));

    // 방장이 보낸 것이다. 방장 자신도 자기에게 보내서 여기로 받는다.
    private protected virtual void HandleFromHost(EMessage type, BinaryReader body)
    {
        switch (type)
        {
            case EMessage.Roster:
                ReadRoster(body);
                break;
            case EMessage.Call:
                Answer(body.ReadInt32(), Message.ReadBytes(body));
                break;
            case EMessage.Start:
                ReadStart(body);
                break;
            case EMessage.Turn when body.ReadInt32() == _sessionRun:
                _session!.Receive(Message.ReadTurn(body, _sessionSeats));
                break;
            case EMessage.History when body.ReadInt32() == _sessionRun:
                ReadHistory(body);
                break;
            case EMessage.Desync:
                int tick = body.ReadInt32();
                _news.Enqueue(() => DesyncFound?.Invoke(tick));
                break;
            case EMessage.End:
                ReadEnd(body.ReadInt32(), Message.ReadEnum<ERoomNews>(body));
                break;
            case EMessage.Note:
                int member = body.ReadInt32();
                byte[] note = Message.ReadBytes(body);
                _news.Enqueue(() => NoteReceived?.Invoke(member, note));
                break;
        }
    }

    /// <summary>
    /// 방장과 끊겼다.
    /// </summary>
    private protected void LoseHost()
    {
        _calledRun = null;
        _isStartingAlone = true;
        DropSession();
        Members = [];
        MyId = -1;
    }

    /// <summary>
    /// 줄이 끊겼지만 하던 판을 붙들고 기다린다.
    /// </summary>
    private protected void HoldRun()
    {
        _calledRun = null;
        _isHolding = true;
        _session?.Hold();
    }

    /// <summary>
    /// 줄이 다시 이어졌다. 끊긴 사이의 틱을 달라고 한다. 아직 불러오는 중이면 <see cref="Attach"/>에서 한다.
    /// </summary>
    private protected void ResumeRun()
    {
        _isHolding = false;
        if (_session != null)
        {
            AskHistory();
        }
        else if (_starting != null)
        {
            _starting.IsRejoin = true;
        }
    }

    private void AskHistory()
    {
        int run = _sessionRun!.Value;
        int next = _session!.ReceivedTicks;
        SendToHost(EMessage.Rejoin, writer =>
        {
            writer.Write(run);
            writer.Write(next);
        });
    }

    private void ReadHistory(BinaryReader body)
    {
        // 60틱으로 하루가 넘는 판은 없다. 잘못된 수를 받고 메모리를 통째로 잡는 일을 막는다.
        const int MAX_TICKS = 60 * 60 * 60 * 24;

        int from = body.ReadInt32();
        int to = body.ReadInt32();
        int end = body.ReadInt32();
        int count = body.ReadInt32();
        if (from != _session!.ReceivedTicks || to < from || end < to || end > MAX_TICKS || count < 0 || count > to - from)
        {
            throw new BadMessageException("지난 틱이 이어지지 않는다.");
        }

        var turns = new List<(int, TurnItem[])>(count);
        for (int next = from; count > 0; count--)
        {
            int tick = body.ReadInt32();
            if (tick < next || tick >= to)
            {
                throw new BadMessageException("지난 틱의 순서가 맞지 않는다.");
            }

            turns.Add((tick, Message.ReadTurn(body, _sessionSeats)));
            next = tick + 1;
        }

        _session.ReceiveHistory(to, end, turns);
    }

    private void Answer(int run, byte[] plan)
    {
        byte[]? answer = Options.Answer(plan);
        _calledRun = answer == null ? null : run;
        SendToHost(EMessage.Answer, writer =>
        {
            writer.Write(run);
            writer.Write(answer != null);
            if (answer != null)
            {
                Message.WriteBytes(writer, answer);
            }
        });
    }

    private void ReadStart(BinaryReader body)
    {
        int run = body.ReadInt32();
        bool isRejoin = body.ReadBoolean();
        if (isRejoin && run == (_sessionRun ?? _starting?.Id))
        {
            return; // 하던 판을 그대로 들고 있다. 처음부터 다시 만들 필요가 없다.
        }

        int seat = body.ReadByte();
        var members = new int[body.ReadByte()];
        for (int index = 0; index < members.Length; index++)
        {
            members[index] = body.ReadInt32();
        }

        var start = new RunStart(run, seat, members, Message.ReadBytes(body)) { IsRejoin = isRejoin };
        if (seat >= members.Length)
        {
            throw new BadMessageException("없는 자리다.");
        }

        LeaveRun(); // 하던 판이 있으면 그 판은 두고 간다.
        _calledRun = null;
        _starting = start;
        _isStartingAlone = false;
        _sessionSeats = members.Length;
        _news.Enqueue(() => Started?.Invoke(start));
    }

    private void ReadEnd(int run, ERoomNews reason)
    {
        if (run == _calledRun)
        {
            _calledRun = null;
        }
        else if (run == _starting?.Id)
        {
            _isStartingAlone = true;
        }
        else if (run == _sessionRun)
        {
            DropSession();
        }
        else
        {
            return;
        }

        Tell(reason);
    }

    private void ReadRoster(BinaryReader body)
    {
        int previousId = MyId;
        MyId = body.ReadInt32();
        var members = new RoomMember[body.ReadByte()];
        for (int index = 0; index < members.Length; index++)
        {
            members[index] = new RoomMember(body.ReadInt32(), Message.ReadBytes(body));
        }

        int previousCount = Members.Count;
        Members = members;
        Tell(previousId != MyId ? ERoomNews.Entered
            : members.Length > previousCount ? ERoomNews.Joined
            : members.Length < previousCount ? ERoomNews.Left
            : ERoomNews.CardChanged);
    }

    private void DropSession()
    {
        IRelaySession? session = _session;
        _session = null;
        _sessionRun = null;
        session?.GoAlone();
    }

    private void SendToHost(EMessage type, Action<BinaryWriter> body) => SendToHost(Message.Write(type, body));
}
