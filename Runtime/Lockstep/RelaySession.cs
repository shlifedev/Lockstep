using System;
using System.Collections.Generic;

namespace DeterministicLockstep;

/// <summary>
/// 방에서 본 세션이다. 방은 게임의 입력 형식을 모른다.
/// </summary>
internal interface IRelaySession
{
    void Flush();
    void Receive(TurnItem[] items);
    void GoAlone();

    /// <summary>
    /// 지금까지 받은 틱 수다. 돌아갈 때 여기부터 달라고 한다.
    /// </summary>
    int ReceivedTicks { get; }

    /// <summary>
    /// 줄이 끊겼다. 받아 둔 틱까지만 돌리고 기다린다.
    /// </summary>
    void Hold();

    /// <summary>
    /// 끊긴 사이의 틱을 받는다.
    /// </summary>
    /// <param name="to">이 틱 앞까지 들어 있다</param>
    /// <param name="end">따라잡을 틱. 더 남았으면 이어서 온다</param>
    /// <param name="turns">무슨 일이 있던 틱만 들어 있다</param>
    void ReceiveHistory(int to, int end, IReadOnlyList<(int Tick, TurnItem[] Items)> turns);
}

/// <summary>
/// 여럿이 하는 판이다. 중계기가 묶어 준 틱을 받은 만큼만 나아간다. <see cref="Room.Attach"/>로 만든다.
/// 묶음이 들쭉날쭉 도착해도 끊기지 않게 몇 틱을 쌓아 두고 돌리고, 얼마나 쌓을지는 인터넷 상태를 보고 스스로 맞춘다.
/// </summary>
public sealed class RelaySession<TInput> : LockstepSession<TInput>, IRelaySession
{
    private const double LONGEST_SPARE_SECONDS = 0.2;
    private const double FIRST_REVIEW_SECONDS = 5;
    private const double LONGEST_REVIEW_SECONDS = 60;

    private readonly Room _room;
    private readonly int _run;
    private readonly bool[] _hasLeft;
    private readonly int _tickRate;
    private readonly Func<double> _clock;
    private readonly bool _isHost;

    private readonly PendingTurns _turns = new();
    private readonly List<byte[]> _outgoing = new();   // 아직 안 보낸 내 입력
    private readonly Queue<byte[]> _inFlight = new();  // 보냈지만 돌아오지 않은 내 입력
    private readonly Queue<double> _sentTimes = new(); // 보냈지만 돌리지 않은 내 입력을 누른 시각
    private double? _stalledAt;
    private int? _lastStallTick;
    private int _lowest = int.MaxValue;
    private int _reviewTicks;
    private double _reviewSeconds = FIRST_REVIEW_SECONDS;
    private int _firstMissedTick;
    private int? _historyEnd; // 줄이 다시 이어져서 따라잡을 틱을 받았다
    private bool _isReadyToReturn; // 다 따라잡았다고 알렸다

    // 혼자 이어 가는 동안에는 수신 틱보다 게임이 앞선다.
    private int PendingTicks => Math.Max(0, _turns.EndTick - Log.EndTick);

    public override bool IsShared => !IsAlone;

    /// <summary>
    /// 방과 끊겨서 혼자 이어 가는 중이다.
    /// </summary>
    public bool IsAlone { get; private set; }

    /// <summary>
    /// 줄이 끊겨 기다리거나, 돌아와서 따라잡는 중이다. 이 사이에 넣은 입력은 버린다. 조작을 돌려받으면 거짓이 된다.
    /// </summary>
    public bool IsAway { get; private set; }

    /// <summary>
    /// 끊긴 사이의 틱을 돌리는 중이다. 참인 동안에는 화면을 그리지 말고 <see cref="TryStep"/>만 되도록 많이 부른다.
    /// </summary>
    public bool IsCatchingUp => IsAway && _historyEnd is { } end && (Game.Tick < end || PendingTicks > _tickRate / 2);

    /// <summary>
    /// 끊긴 사이의 틱을 얼마나 따라잡았는지다(0~1).
    /// </summary>
    public double CatchUpProgress => _historyEnd is { } end && end > _firstMissedTick ? Math.Clamp((Game.Tick - _firstMissedTick) / (double)(end - _firstMissedTick), 0, 1) : 0;

    /// <summary>
    /// 늦게 올 때를 대비해 남겨 두려는 틱 수다. 인터넷이 흔들릴수록 커지고 그만큼 조작이 늦다.
    /// </summary>
    public int Spare { get; private set; } = 1;

    /// <summary>
    /// 틱이 안 와서 눈에 띄게 멈춘 횟수다.
    /// </summary>
    public int StallCount { get; private set; }

    /// <summary>
    /// 누르고 나서 게임에 반영되기까지 걸린 시간(초)이다. 최근 값들을 섞은 평균이다.
    /// </summary>
    public double InputDelay { get; private set; }

    public override double Pace
    {
        get
        {
            const double PER_SECOND = 1.8;
            const double SMALL_EXCESS_SECONDS = 0.13;
            const double PER_LARGE_SECOND = 6;
            const double SLOWEST = 0.95;
            const double FASTEST = 6;

            if (IsAlone)
            {
                return 1;
            }

            // 조금 밀린 것은 티 안 나게 줄이고, 많이 밀렸으면 확 따라잡는다. 방장은 틱을 스스로 만들므로 남겨 둘 것이 없다.
            double excess = (_isHost ? PendingTicks : PendingTicks - 1 - Spare) / (double)_tickRate;
            double pace = 1 + (excess * PER_SECOND);
            return Math.Clamp(excess > SMALL_EXCESS_SECONDS ? pace + ((excess - SMALL_EXCESS_SECONDS) * PER_LARGE_SECOND) : pace, SLOWEST, FASTEST);
        }
    }

    internal RelaySession(Room room, RunStart start, RoomOptions options, ILockstepGame<TInput> game, IInputSerializer<TInput> serializer)
        : base(game, serializer, new TurnLog(options.Version, start.Data, start.Seat, ownsStart: true), options.CheckInterval)
    {
        _room = room;
        _run = start.Id;
        _hasLeft = new bool[start.Members.Count];
        _tickRate = options.TickRate;
        _clock = options.Clock;
        _isHost = room.IsHost;
        IsAway = start.IsRejoin;
    }

    public override void Send(in TInput input)
    {
        if (IsAway)
        {
            return;
        }

        _outgoing.Add(Encode(input));
        if (!IsAlone)
        {
            _sentTimes.Enqueue(_clock());
        }
    }

    public override bool TryStep()
    {
        if (PendingTicks == 0)
        {
            if (IsAlone)
            {
                Step(TakeOutgoing());
                return true;
            }

            Flush();
            _room.Pull(_run);
            if (PendingTicks == 0)
            {
                _stalledAt ??= _clock();
                return false;
            }
        }

        if (!_isHost && !IsAway)
        {
            WatchDelay();
        }

        TurnItem[] items = _turns.Take(Log.EndTick);
        if (_sentTimes.Count > 0)
        {
            foreach (TurnItem item in items)
            {
                // 이탈과 복귀는 보낸 입력에 대한 응답이 아니다.
                if (item.Input != null && item.Seat == Seat)
                {
                    MeasureDelay();
                    if (_sentTimes.Count == 0)
                    {
                        break;
                    }
                }
            }
        }

        Step(items);
        AskToReturn();
        return true;
    }

    /// <summary>
    /// 이 판에서 빠진다. 방에는 남는다. 이 뒤에도 틱을 돌리면 혼자 이어 간다.
    /// </summary>
    public override void Leave()
    {
        if (!IsAlone)
        {
            _room.LeaveRun();
        }
    }

    /// <summary>
    /// 이번 프레임에 모인 입력을 한 번에 보낸다.
    /// </summary>
    void IRelaySession.Flush() => Flush();

    int IRelaySession.ReceivedTicks => _turns.EndTick;

    void IRelaySession.Hold()
    {
        IsAway = true;
        _historyEnd = null;
        _isReadyToReturn = false;
        _outgoing.Clear();
        _inFlight.Clear();
        _sentTimes.Clear();
    }

    void IRelaySession.ReceiveHistory(int to, int end, IReadOnlyList<(int Tick, TurnItem[] Items)> turns)
    {
        if (_historyEnd == null)
        {
            _firstMissedTick = Game.Tick;
            _stalledAt = null; // 끊겨서 멈춘 것은 인터넷이 흔들린 것과 다르다.
        }

        for (int index = 0; index < turns.Count; index++)
        {
            Track(turns[index].Items);
        }

        _turns.AppendHistory(to, turns);
        _historyEnd = end;
        AskToReturn();
    }

    void IRelaySession.Receive(TurnItem[] items)
    {
        if (items.Length > 0)
        {
            Track(items);
        }

        _turns.Append(items);
    }

    // 혼자 이어 가게 되면 마지막으로 받은 틱의 자리 상태가 필요하다.
    private void Track(TurnItem[] items)
    {
        foreach (TurnItem item in items)
        {
            if (item.IsReturn)
            {
                _hasLeft[item.Seat] = false;
                if (item.Seat == Seat && _isReadyToReturn) // 처음부터 다시 돌릴 때는 예전에 돌아온 기록도 지나간다.
                {
                    IsAway = false;
                    _stalledAt = null;
                    RestartReview();
                    _room.TellRejoined();
                }
            }
            else if (item.Input == null)
            {
                _hasLeft[item.Seat] = true;
            }
            else if (item.Seat == Seat)
            {
                _inFlight.TryDequeue(out _);
            }
        }
    }

    /// <summary>
    /// 방과 끊겼다. 받아 둔 틱까지 돌린 뒤 여기서부터는 혼자 이어 간다.
    /// </summary>
    void IRelaySession.GoAlone()
    {
        if (IsAlone)
        {
            return;
        }

        IsAlone = true;
        var takeover = new List<TurnItem>();
        foreach (byte[] input in _inFlight)
        {
            takeover.Add(new TurnItem(Seat, input)); // 가다가 사라진 떼기 입력 때문에 버튼이 눌린 채로 남지 않게 한다.
        }

        for (int seat = 0; seat < _hasLeft.Length; seat++)
        {
            if (!_hasLeft[seat] && (seat != Seat || IsAway))
            {
                takeover.Add(new TurnItem(seat, null));
            }
        }

        if (IsAway)
        {
            takeover.Add(new TurnItem(Seat, null, IsReturn: true)); // 기다리는 동안 뗀 버튼을 모른다. 나갔다 돌아온 것으로 쳐서 비운다.
            IsAway = false;
        }

        // 혼자서 이어 가는 첫 틱도 대기 중인 빈 틱보다 앞설 수 없다.
        _turns.Append(takeover.ToArray());
        _inFlight.Clear();
        _sentTimes.Clear();
    }

    private protected override void Check(int tick, ulong checksum)
    {
        if (!IsAlone && !IsAway)
        {
            _room.SendChecksum(_run, tick, checksum);
        }
    }

    // 다 따라잡았으면 조작을 돌려 달라고 한다. 그동안 새로 온 틱은 평소처럼 따라잡는다.
    private void AskToReturn()
    {
        if (IsAway && _historyEnd != null && !_isReadyToReturn && !IsCatchingUp)
        {
            _isReadyToReturn = true;
            _room.SendReady(_run);
        }
    }

    private void Flush()
    {
        if (_outgoing.Count == 0 || IsAlone)
        {
            return;
        }

        foreach (byte[] input in _outgoing)
        {
            _inFlight.Enqueue(input);
        }

        _room.SendInputs(_run, _outgoing);
        _outgoing.Clear();
    }

    private TurnItem[] TakeOutgoing()
    {
        TurnItem[] items = _outgoing.ConvertAll(input => new TurnItem(Seat, input)).ToArray();
        _outgoing.Clear();
        return items;
    }

    // 늦은 틱은 대개 한꺼번에 몰려온다. 그래서 다시 찰 때까지 기다리지 않아도 멈춘 만큼 저절로 쌓인다.
    private void WatchDelay()
    {
        if (_stalledAt is { } stalledAt && Game.Tick > 0)
        {
            Resume(_clock() - stalledAt);
        }

        _stalledAt = null;
        Review();
    }

    // 한두 틱 늦은 것은 눈에 안 띄므로 그냥 넘긴다. 어쩌다 한 번 튄 것 때문에 계속 늦게 조작하는 것보다 그때만 멈칫하는 편이 낫다.
    // 그래서 짧은 사이에 거듭 멈출 때만 더 남긴다.
    private void Resume(double stalledSeconds)
    {
        const double NOTICEABLE_SECONDS = 0.035;
        const double REPEAT_SECONDS = 5;

        if (stalledSeconds < Math.Max(NOTICEABLE_SECONDS, 1.0 / _tickRate))
        {
            return;
        }

        StallCount++;
        bool isRepeated = Game.Tick - _lastStallTick < REPEAT_SECONDS * _tickRate;
        _lastStallTick = Game.Tick;
        if (isRepeated)
        {
            Spare = Math.Min(Spare + 1, Math.Max(1, (int)(LONGEST_SPARE_SECONDS * _tickRate)));
            _reviewSeconds = Math.Min(_reviewSeconds * 2, LONGEST_REVIEW_SECONDS); // 줄였다가 다시 멈추기를 되풀이하지 않게 더 오래 지켜본다.
            RestartReview();
        }
    }

    // 한동안 바닥난 적 없이 늘 남아돌았으면 덜 남긴다. 그만큼 조작이 빨라진다.
    private void Review()
    {
        _lowest = Math.Min(_lowest, PendingTicks);
        if (++_reviewTicks < _reviewSeconds * _tickRate)
        {
            return;
        }

        if (_lowest > 1)
        {
            Spare = Math.Max(Spare - 1, 0);
        }

        RestartReview();
    }

    private void RestartReview()
    {
        _reviewTicks = 0;
        _lowest = int.MaxValue;
    }

    private void MeasureDelay()
    {
        const double BLEND = 0.1;

        double delay = _clock() - _sentTimes.Dequeue();
        InputDelay = InputDelay == 0 ? delay : InputDelay + ((delay - InputDelay) * BLEND);
    }
}
