using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DeterministicLockstep;

/// <summary>
/// 방장이 연 방이다. 친구를 받고, 판을 시작하고, 틱마다 모두의 입력을 묶어 나눠 준다.
/// 방장이 판에서 빠져도 방이 열려 있는 동안에는 남은 친구들의 틱을 계속 만든다.
/// </summary>
public sealed class HostRoom : Room
{
    // 방장의 게임이 이만큼(초) 틱을 청하지 않으면 멈춘 것으로 보고, 친구들을 위해 시계로 틱을 만든다.
    private const double GRACE_SECONDS = 0.25;

    private readonly ILinkListener _listener;
    private readonly List<Member> _members = new();
    private readonly List<Run> _runs = new();
    private readonly Member _me;
    private Calling? _calling;
    private int _lastMember;
    private int _lastRun;
    private bool _isClosed;

    private sealed class Member
    {
        public required int Id;

        // 방장 자신은 줄이 없다.
        public Peer? Peer;

        // 인사를 마치기 전에는 없다.
        public byte[]? Card;

        // 끊겼다가 돌아온 사람을 알아보는 표다. 비어 있으면 돌아올 수 없다.
        public Guid Key;

        // 줄이 끊겼지만 하던 판에 자리가 남아 있어서 명단에 둔다.
        public bool IsAway;

        public double HelloDeadline;
    }

    /// <summary>
    /// 다 같이 갈지 물어보고 대답을 모으는 중이다.
    /// </summary>
    private sealed class Calling
    {
        public required int Run;
        public required Func<IReadOnlyList<byte[]>, byte[]> CreateStart;
        public required double Deadline;

        // 못 간다고 한 사람은 비어 있다.
        public readonly Dictionary<Member, byte[]?> Answers = new();
    }

    private sealed class Run
    {
        public required int Id;
        public required Member[] Seats;
        public required TurnRelay Relay;
        public required byte[] Data;
        public required byte[] EmptyTurn;
        public required double LoadingDeadline;
        public bool HasBegun;
        public double NextTickTime;

        // 모두 끊겨서 멈춘 시각이다.
        public double? DesertedTime;
    }

    public override bool IsHost => true;
    public override bool IsOpen => !_isClosed;

    /// <param name="card">방에서 보여 줄 내 카드. 이름이나 직업을 게임이 담는다</param>
    public HostRoom(RoomOptions options, ILinkListener listener, byte[] card) : base(options)
    {
        ArgumentNullException.ThrowIfNull(listener);
        ArgumentNullException.ThrowIfNull(card);

        _listener = listener;
        _me = new Member { Id = 0, Card = card };
        _members.Add(_me);
        MyId = _me.Id;
        Members = [new RoomMember(_me.Id, card)];
    }

    /// <summary>
    /// 다 같이 판을 시작한다. 갈지는 나를 포함해 각자의 <see cref="RoomOptions.Answer"/>가 정하고, 대답이 늦는 사람은 두고 간다.
    /// </summary>
    /// <param name="plan">어떤 판인지 게임이 담은 바이트. 대답할 때 본다</param>
    /// <param name="createStart">가기로 한 사람들의 대답을 자리 순서로 받아 시작 정보를 만든다. 시드도 여기서 정한다</param>
    public void Call(byte[] plan, Func<IReadOnlyList<byte[]>, byte[]> createStart)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(createStart);

        int run = ++_lastRun;
        _calling = new Calling { Run = run, CreateStart = createStart, Deadline = Options.Clock() + Options.AnswerSeconds };
        Broadcast(Message.Write(EMessage.Call, writer =>
        {
            writer.Write(run);
            Message.WriteBytes(writer, plan);
        }));
    }

    public override void Dispose()
    {
        _isClosed = true;
        _listener.Dispose();
        foreach (Member member in _members)
        {
            member.Peer?.Send(Message.Write(EMessage.Closed)); // 방이 없어졌다는 것을 알아야 헛되이 다시 잇지 않는다.
            member.Peer?.Dispose();
        }

        _members.Clear();
        _runs.Clear();
        _calling = null;
        base.Dispose();
    }

    /// <summary>
    /// 방장은 자기 틱을 기다리지 않는다. 그래서 방장의 조작은 바로 반영된다.
    /// </summary>
    internal override void Pull(int id)
    {
        if (_runs.Find(run => run.Id == id) is { Relay.IsLoading: false } run)
        {
            run.HasBegun = true;
            run.NextTickTime = Options.Clock() + GRACE_SECONDS;
            Advance(run);
        }
    }

    private protected override void PollLinks()
    {
        if (_isClosed)
        {
            return;
        }

        const double HELLO_SECONDS = 5;

        double now = Options.Clock();
        while (_listener.TryAccept(out ILink? link))
        {
            _members.Add(new Member { Id = ++_lastMember, Peer = new Peer(link, Options), HelloDeadline = now + HELLO_SECONDS });
        }

        foreach (Member member in _members.ToArray())
        {
            if (member.Peer is not { } peer || member.IsAway || !_members.Contains(member))
            {
                continue;
            }

            // 돌아온 사람이면 인사를 마치고 이 줄의 주인이 예전 자리로 바뀐다.
            peer.Read((type, body) => HandleFrom(FindOwner(peer), type, body));
            Member owner = FindOwner(peer);
            if (!peer.IsOpen || (owner.Card == null && now >= owner.HelloDeadline))
            {
                Lose(owner);
            }
        }

        if (_calling != null && (now >= _calling.Deadline || _members.TrueForAll(member => member.Card == null || member.IsAway || _calling.Answers.ContainsKey(member))))
        {
            Launch(_calling);
        }

        foreach (Run run in _runs)
        {
            Drive(run, now);
        }

        if (_runs.RemoveAll(run => run.Relay.IsEmpty || now - run.DesertedTime > Options.RejoinSeconds) > 0
            && _members.RemoveAll(member => member.IsAway && !HasPlaceToReturn(member)) > 0)
        {
            SendRoster();
        }
    }

    private protected override void SendToHost(byte[] message)
    {
        if (!_isClosed)
        {
            EMessage type = Message.Open(message, out BinaryReader body);
            HandleFrom(_me, type, body);
        }
    }

    private void Deliver(Member member, byte[] message)
    {
        if (member.Peer != null)
        {
            member.Peer.Send(message);
        }
        else
        {
            EMessage type = Message.Open(message, out BinaryReader body);
            HandleFromHost(type, body);
        }
    }

    private void Broadcast(byte[] message, Member? except = null)
    {
        foreach (Member member in _members)
        {
            if (member.Card != null && member != except)
            {
                Deliver(member, message);
            }
        }
    }

    private void HandleFrom(Member member, EMessage type, BinaryReader body)
    {
        if (member.Card == null)
        {
            Welcome(member, type, body);
            return;
        }

        switch (type)
        {
            case EMessage.Card:
                member.Card = Message.ReadBytes(body);
                SendRoster();
                break;
            case EMessage.Note:
                byte[] note = Message.ReadBytes(body);
                Broadcast(Message.Write(EMessage.Note, writer =>
                {
                    writer.Write(member.Id);
                    Message.WriteBytes(writer, note);
                }), except: member);
                break;
            case EMessage.Answer:
                int called = body.ReadInt32();
                byte[]? answer = body.ReadBoolean() ? Message.ReadBytes(body) : null;
                if (called == _calling?.Run)
                {
                    _calling.Answers[member] = answer;
                }
                else if (answer != null)
                {
                    End(member, called, ERoomNews.LeftBehind);
                }

                break;
            case EMessage.Ready when FindRun(member, body, out int seat) is { } run:
                run.Relay.SetReady(seat);
                break;
            case EMessage.Input when FindRun(member, body, out int seat) is { } run:
                ReadInputs(run, seat, body);
                break;
            case EMessage.Checksum when FindRun(member, body, out int seat) is { } run:
                run.Relay.Report(seat, body.ReadInt32(), body.ReadUInt64());
                Judge(run);
                break;
            case EMessage.Rejoin:
                Resume(member, body.ReadInt32(), body.ReadInt32());
                break;
            case EMessage.Quit when FindRun(member, body, out int seat) is { } run:
                run.Relay.Drop(seat);
                run.NextTickTime = member == _me ? Options.Clock() : run.NextTickTime;
                break;
        }
    }

    private void Welcome(Member member, EMessage type, BinaryReader body)
    {
        if (type != EMessage.Hello)
        {
            throw new BadMessageException("인사를 먼저 해야 한다.");
        }

        ERoomNews? refusal = Handshake.Check(body, Options);
        byte[] card = refusal == null ? Message.ReadBytes(body) : [];
        Guid key = refusal == null ? Message.ReadKey(body) : Guid.Empty;
        if (key != Guid.Empty && _members.Find(other => other.Key == key) is { } old)
        {
            Restore(old, member.Peer!, card);
            _members.Remove(member);
            SendRoster();
            OfferRun(old);
            return;
        }

        refusal ??= _members.Count(static other => other.Card != null) >= Options.MaxMembers ? ERoomNews.Full : null;
        if (refusal is { } reason)
        {
            member.Peer!.Send(Message.Write(EMessage.Refused, writer => writer.Write((byte)reason)));
            member.Peer.Dispose();
            return;
        }

        member.Card = card;
        member.Key = key;
        SendRoster();
    }

    // 방장은 줄이 끊긴 것을 아직 모를 수 있다. 그때는 여기서 끊긴 것으로 치고 새 줄로 바꾼다.
    private void Restore(Member member, Peer peer, byte[] card)
    {
        if (!member.IsAway)
        {
            member.Peer!.Dispose();
            LeaveSeats(member);
        }

        member.Peer = peer;
        member.Card = card;
        member.IsAway = false;
    }

    // 게임을 껐다 켰으면 처음부터 다시 만들어야 하므로 시작 정보를 또 보낸다. 판을 그대로 들고 있는 사람은 무시한다.
    private void OfferRun(Member member)
    {
        if (_runs.FindLast(run => FindAwaySeat(run, member) >= 0) is { } run)
        {
            SendStart(run, FindAwaySeat(run, member), isRejoin: true);
        }
    }

    // 끊긴 사이의 틱을 보내고, 이 뒤로는 남들과 똑같이 틱을 보낸다. 조작은 다 따라잡았다고 할 때 돌려준다.
    private void Resume(Member member, int id, int from)
    {
        Run? run = _runs.Find(run => run.Id == id);
        int seat = run == null ? -1 : FindAwaySeat(run, member);
        if (seat < 0 || from < 0 || from > run!.Relay.Tick)
        {
            End(member, id, ERoomNews.RunOver);
            return;
        }

        run.Relay.Resume(seat);
        SendHistory(run, member, from);
    }

    // 오래 한 판이면 한 메시지에 다 들어가지 않는다.
    private void SendHistory(Run run, Member member, int from)
    {
        const int CHUNK_BYTES = 1 << 16;

        int end = run.Relay.Tick;
        var turns = run.Relay.History;
        int sent = run.Relay.FirstHistoryIndex(from);
        do
        {
            int first = sent;
            for (int bytes = 0; sent < turns.Count && bytes < CHUNK_BYTES; sent++)
            {
                bytes += Message.GetTurnSize(turns[sent].Items);
            }

            int start = from;
            int to = sent < turns.Count ? turns[sent].Tick : end;
            Deliver(member, Message.Write(EMessage.History, writer =>
            {
                writer.Write(run.Id);
                writer.Write(start);
                writer.Write(to);
                writer.Write(end);
                writer.Write(sent - first);
                for (int index = first; index < sent; index++)
                {
                    writer.Write(turns[index].Tick);
                    Message.WriteTurn(writer, turns[index].Items);
                }
            }));
            from = to;
        }
        while (from < end);
    }

    private void SendRoster()
    {
        Member[] members = _members.FindAll(static member => member.Card != null).ToArray();
        foreach (Member target in members)
        {
            Deliver(target, Message.Write(EMessage.Roster, writer =>
            {
                writer.Write(target.Id);
                writer.Write((byte)members.Length);
                foreach (Member member in members)
                {
                    writer.Write(member.Id);
                    Message.WriteBytes(writer, member.Card!);
                }
            }));
        }
    }

    private void Launch(Calling calling)
    {
        _calling = null;
        Member[] seats = _members.FindAll(member => !member.IsAway && calling.Answers.GetValueOrDefault(member) != null).ToArray();
        if (seats.Length == 0)
        {
            return;
        }

        byte[] data = calling.CreateStart(Array.ConvertAll(seats, member => calling.Answers[member]!));
        var run = new Run
        {
            Id = calling.Run,
            Seats = seats,
            Relay = new TurnRelay(seats.Length, Options.CheckInterval),
            // 게임이 시작 정보를 만들던 배열을 재사용해도 재접속에는 처음 보낸 값을 쓴다.
            Data = (byte[])data.Clone(),
            EmptyTurn = WriteTurn(calling.Run, []),
            LoadingDeadline = Options.Clock() + Options.LoadingSeconds
        };
        _runs.Add(run);
        for (int seat = 0; seat < seats.Length; seat++)
        {
            SendStart(run, seat, isRejoin: false);
        }
    }

    private void SendStart(Run run, int seat, bool isRejoin) => Deliver(run.Seats[seat], Message.Write(EMessage.Start, writer =>
    {
        writer.Write(run.Id);
        writer.Write(isRejoin);
        writer.Write((byte)seat);
        writer.Write((byte)run.Seats.Length);
        foreach (Member member in run.Seats)
        {
            writer.Write(member.Id);
        }

        Message.WriteBytes(writer, run.Data);
    }));

    // 방장이 스스로 틱을 청하고 있으면 다음 시각이 계속 뒤로 밀려서 여기서는 만들지 않는다.
    private void Drive(Run run, double now)
    {
        const double LONGEST_CATCH_UP_SECONDS = 0.25;

        if (run.Relay.IsLoading)
        {
            if (now < run.LoadingDeadline)
            {
                return;
            }

            for (int seat = 0; seat < run.Seats.Length; seat++)
            {
                if (run.Relay.IsLoadingAt(seat))
                {
                    Expel(run, seat, ERoomNews.LeftBehind);
                }
            }
        }

        // 모두 끊겼으면 돌아올 때까지 멈춰 둔다. 아무도 안 보는 사이에 판이 흘러가 버리면 안 된다.
        if (run.Relay.IsDeserted)
        {
            run.DesertedTime ??= now;
            return;
        }

        run.DesertedTime = null;
        if (!run.HasBegun)
        {
            run.HasBegun = true;
            run.NextTickTime = Array.IndexOf(run.Seats, _me) is >= 0 and var mine && run.Relay.IsPresent(mine) ? now + GRACE_SECONDS : now;
        }

        // 방장의 게임이 오래 멈췄다 돌아와도 밀린 틱을 한꺼번에 만들지 않는다.
        run.NextTickTime = Math.Max(run.NextTickTime, now - LONGEST_CATCH_UP_SECONDS);
        while (run.NextTickTime <= now)
        {
            run.NextTickTime += 1.0 / Options.TickRate;
            Advance(run);
        }

        DropLaggards(run);
    }

    // 계속 밀리는 사람은 조작이 몇십 초씩 늦고, 상태가 달라져도 뒤늦게 안다. 같이 하는 척 두지 않고 알려 준다.
    private void DropLaggards(Run run)
    {
        for (int seat = 0; seat < run.Seats.Length; seat++)
        {
            if (run.Relay.IsPresent(seat) && run.Relay.GetLag(seat) > Options.LagSeconds * Options.TickRate)
            {
                Expel(run, seat, ERoomNews.FellBehind);
            }
        }
    }

    private void Advance(Run run)
    {
        TurnItem[] items = run.Relay.Take();
        byte[] message = items.Length == 0 ? run.EmptyTurn : WriteTurn(run.Id, items);
        for (int seat = 0; seat < run.Seats.Length; seat++)
        {
            if (run.Relay.IsPresent(seat))
            {
                Deliver(run.Seats[seat], message);
            }
        }
    }

    private void ReadInputs(Run run, int seat, BinaryReader body)
    {
        int count = body.ReadUInt16();
        if (count > Message.MAX_INPUTS)
        {
            throw new BadMessageException("입력이 너무 많다.");
        }

        for (int index = 0; index < count; index++)
        {
            run.Relay.Receive(seat, Message.ReadBytes(body, Message.MAX_INPUT_BYTES));
        }
    }

    private void Judge(Run run)
    {
        while (run.Relay.TryFindDesync(out int tick, out int[] odd))
        {
            byte[] message = Message.Write(EMessage.Desync, writer => writer.Write(tick));
            for (int seat = 0; seat < run.Seats.Length; seat++)
            {
                if (run.Relay.IsPresent(seat))
                {
                    Deliver(run.Seats[seat], message);
                }
            }

            foreach (int seat in odd)
            {
                Expel(run, seat, ERoomNews.Desynced);
            }
        }
    }

    // 그 판에서만 뺀다. 방에는 남아서 다음 판에 같이 간다.
    private void Expel(Run run, int seat, ERoomNews reason)
    {
        run.Relay.Drop(seat);
        End(run.Seats[seat], run.Id, reason);
    }

    private void End(Member member, int run, ERoomNews reason) => Deliver(member, Message.Write(EMessage.End, writer =>
    {
        writer.Write(run);
        writer.Write((byte)reason);
    }));

    // 줄이 끊겼다. 돌아올 자리가 있으면 명단에 남겨 두고 기다린다.
    private void Lose(Member member)
    {
        member.Peer!.Dispose();
        LeaveSeats(member);
        if (HasPlaceToReturn(member))
        {
            member.IsAway = true;
            return;
        }

        _members.Remove(member);
        if (member.Card != null)
        {
            SendRoster();
        }
    }

    private void LeaveSeats(Member member)
    {
        foreach (Run run in _runs)
        {
            int seat = Array.IndexOf(run.Seats, member);
            if (seat >= 0)
            {
                run.Relay.Drop(seat, canReturn: member.Key != Guid.Empty);
            }
        }
    }

    private bool HasPlaceToReturn(Member member) => _runs.Exists(run => FindAwaySeat(run, member) >= 0);

    private static int FindAwaySeat(Run run, Member member)
    {
        int seat = Array.IndexOf(run.Seats, member);
        return seat >= 0 && run.Relay.IsAway(seat) ? seat : -1;
    }

    private Member FindOwner(Peer peer) => _members.Find(member => member.Peer == peer)!;

    // 이미 끝났거나 빠진 판의 메시지는 뒤늦게 온 것이므로 버린다.
    private Run? FindRun(Member member, BinaryReader body, out int seat)
    {
        int id = body.ReadInt32();
        Run? run = _runs.Find(run => run.Id == id);
        seat = run == null ? -1 : Array.IndexOf(run.Seats, member);
        return seat >= 0 && run!.Relay.IsPresent(seat) ? run : null;
    }

    private static byte[] WriteTurn(int run, TurnItem[] items) => Message.Write(EMessage.Turn, writer =>
    {
        writer.Write(run);
        Message.WriteTurn(writer, items);
    });
}
