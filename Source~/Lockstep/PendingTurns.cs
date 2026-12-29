using System.Collections.Generic;

namespace DeterministicLockstep;

/// <summary>
/// 실시간 입력과 재접속 기록을 받은 순서대로 꺼낸다. 두 경로의 틱 범위는 겹치지 않는다.
/// 빈 구간은 끝 틱으로만 기억하고, 게임을 돌릴 때 빈 입력으로 한 틱씩 돌려준다.
/// </summary>
internal sealed class PendingTurns
{
    // 다음 실시간 입력은 바로 꺼낼 수 있게 두고 그 뒤에 밀린 것만 큐에 쌓는다.
    private (int Tick, TurnItem[] Items) _next = (int.MaxValue, []);
    private readonly Queue<(int Tick, TurnItem[] Items)> _live = new();

    // Room이 이미 확인한 기록을 복사하지 않는다. 앞 구간을 돌리기 전에 또 끊길 수 있다.
    private readonly Queue<IReadOnlyList<(int Tick, TurnItem[] Items)>> _history = new();
    private int _index;
    private int _nextHistoryTick = int.MaxValue;

    /// <summary>
    /// 이 틱 직전까지 받았다. 입력이 있는 틱만 센 값과 다르다.
    /// </summary>
    public int EndTick { get; private set; }

    public void Append(TurnItem[] items)
    {
        int tick = EndTick++;
        if (items.Length == 0)
        {
            return;
        }

        if (_next.Tick == int.MaxValue)
        {
            _next = (tick, items);
        }
        else
        {
            _live.Enqueue((tick, items));
        }
    }

    public void AppendHistory(int to, IReadOnlyList<(int Tick, TurnItem[] Items)> turns)
    {
        EndTick = to;
        if (turns.Count == 0)
        {
            return;
        }

        if (_history.Count == 0)
        {
            _nextHistoryTick = turns[0].Tick;
        }

        _history.Enqueue(turns);
    }

    public TurnItem[] Take(int tick)
    {
        if (tick == _next.Tick)
        {
            TurnItem[] items = _next.Items;
            _next = _live.Count == 0 ? (int.MaxValue, []) : _live.Dequeue();
            return items;
        }

        return tick == _nextHistoryTick ? TakeHistory() : [];
    }

    private TurnItem[] TakeHistory()
    {
        var turns = _history.Peek();
        TurnItem[] items = turns[_index++].Items;
        if (_index == turns.Count)
        {
            _history.Dequeue();
            _index = 0;
        }

        _nextHistoryTick = _history.Count == 0 ? int.MaxValue : _history.Peek()[_index].Tick;
        return items;
    }
}
