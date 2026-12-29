namespace DeterministicLockstep;

/// <summary>
/// 입력 기록을 다시 돌린다. 기록이 끝나면 <see cref="TryStep"/>이 거짓을 돌려준다. 새 입력은 무시한다.
/// </summary>
public sealed class ReplaySession<TInput> : LockstepSession<TInput>
{
    private readonly TurnLog _source;
    private int _nextTurn;
    private int _nextChecksum;

    /// <summary>
    /// 기록과 처음으로 달랐던 검사 틱이다. 검사를 한 적이 없어도 null이므로 <see cref="LastComparedTick"/>과 함께 본다.
    /// </summary>
    public int? DivergedTick { get; private set; }

    /// <summary>
    /// 원본 기록과 실제로 대조한 마지막 틱이다. 원본에 체크섬이 없거나 아직 첫 검사 전이면 null이다.
    /// </summary>
    public int? LastComparedTick { get; private set; }

    /// <param name="game"><see cref="TurnLog.Start"/>로 새로 만든 판</param>
    /// <param name="checkInterval">재생하면서 새로 남길 검사 간격. 원본에 적힌 틱은 이 값과 관계없이 전부 검사한다.</param>
    public ReplaySession(ILockstepGame<TInput> game, IInputSerializer<TInput> serializer, TurnLog source, int checkInterval = RoomOptions.DEFAULT_CHECK_INTERVAL)
        : base(game, serializer, TurnLog.NewRecording(source), checkInterval) => _source = source;

    public override void Send(in TInput input)
    {
    }

    public override bool TryStep()
    {
        if (Game.Tick >= _source.EndTick)
        {
            return false;
        }

        bool hasTurn = _nextTurn < _source.Turns.Count && _source.Turns[_nextTurn].Tick == Game.Tick;

        // 입력은 Step 전, 체크섬은 Step 후의 틱으로 적혀 있다. 두 주기가 어긋나도 원본의 검사를 건너뛰지 않는다.
        bool compare = _nextChecksum < _source.Checksums.Count && _source.Checksums[_nextChecksum].Tick == Game.Tick + 1;
        Step(hasTurn ? _source.Turns[_nextTurn++].Items : [], compare);
        return true;
    }

    private protected override void Check(int tick, ulong checksum)
    {
        if (_nextChecksum < _source.Checksums.Count && _source.Checksums[_nextChecksum].Tick == tick)
        {
            LastComparedTick = tick;
            if (_source.Checksums[_nextChecksum++].Checksum != checksum)
            {
                DivergedTick ??= tick;
            }
        }
    }
}
