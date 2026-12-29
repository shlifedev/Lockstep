using System.Collections.Generic;

namespace DeterministicLockstep;

/// <summary>
/// 혼자 하는 판이다. 입력이 바로 다음 틱에 들어간다.
/// </summary>
public sealed class SoloSession<TInput> : LockstepSession<TInput>
{
    private readonly List<TurnItem> _items = new();

    /// <param name="version">게임 버전. 입력 기록에 적는다</param>
    /// <param name="start">이 판을 똑같이 다시 만들 수 있는 시작 정보. 입력 기록에 적는다</param>
    public SoloSession(ILockstepGame<TInput> game, IInputSerializer<TInput> serializer, ulong version, byte[] start, int seat = 0, int checkInterval = RoomOptions.DEFAULT_CHECK_INTERVAL)
        : base(game, serializer, new TurnLog(version, start, seat), checkInterval)
    {
    }

    public override void Send(in TInput input) => _items.Add(new TurnItem(Seat, Encode(input)));

    public override bool TryStep()
    {
        TurnItem[] items = _items.ToArray();
        _items.Clear();
        Step(items);
        return true;
    }
}
