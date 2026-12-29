using System;
using System.Collections.Generic;
using System.Linq;

namespace DeterministicLockstep;

/// <summary>
/// 받은 입력을 어느 틱에 넣을지 정한다. 게임을 계산하지 않으므로, 방장이 그 판에서 나가도 계속 돈다.
/// 늦게 온 입력은 다음 틱에 들어간다. 그래서 한 명의 인터넷이 느려도 그 사람만 늦고 나머지는 멈추지 않는다.
/// </summary>
internal sealed class TurnRelay
{
    private enum ESeat
    {
        Loading,
        Playing,

        // 줄이 끊겼다. 돌아올 수 있다.
        Away,

        // 돌아와서 따라잡는 중이다. 틱은 받지만 아직 조작하지 않는다.
        Returning,
        Left
    }

    // 한 틱의 묶음이 메시지 하나에 들어가게 한다. 넘친 입력은 다음 틱으로 간다.
    private const int MAX_TURN_ITEMS = 1024;

    private readonly ESeat[] _seats;
    private readonly int[] _reportedTicks; // 자리마다 마지막으로 체크섬을 보낸 틱
    private readonly int[] _joinedTicks; // 자리마다 이 틱이 지난 뒤부터 체크섬을 견준다
    private readonly int _checkInterval;
    private readonly Queue<TurnItem> _items = new();
    private readonly List<(int Tick, TurnItem[] Items)> _history = new(); // 아무 일도 없던 틱은 적지 않는다
    private readonly SortedDictionary<int, Dictionary<int, ulong>> _checks = new();

    /// <summary>
    /// 지금까지 묶은 틱 수다.
    /// </summary>
    public int Tick { get; private set; }

    /// <summary>
    /// 아직 불러오는 사람이 있다. 다 같이 시작하려고 기다린다.
    /// </summary>
    public bool IsLoading => Array.IndexOf(_seats, ESeat.Loading) >= 0;

    /// <summary>
    /// 모두 스스로 나갔다. 돌아올 사람도 없다.
    /// </summary>
    public bool IsEmpty => Array.TrueForAll(_seats, static seat => seat == ESeat.Left);

    /// <summary>
    /// 지금 이 판에 있는 사람이 없다. 끊긴 사람만 남아 있을 수 있다.
    /// </summary>
    public bool IsDeserted => Array.TrueForAll(_seats, static seat => seat is ESeat.Left or ESeat.Away);

    public TurnRelay(int seatCount, int checkInterval)
    {
        _seats = new ESeat[seatCount];
        _reportedTicks = new int[seatCount];
        _joinedTicks = new int[seatCount];
        _checkInterval = checkInterval;
    }

    public bool IsLoadingAt(int seat) => _seats[seat] == ESeat.Loading;

    /// <summary>
    /// 이 자리로 틱을 보내야 하는지다.
    /// </summary>
    public bool IsPresent(int seat) => _seats[seat] is not (ESeat.Left or ESeat.Away);

    public bool IsAway(int seat) => _seats[seat] == ESeat.Away;

    /// <summary>
    /// 이 자리가 몇 틱이나 밀렸는지다. 다음 체크섬을 보냈어야 할 틱부터 센다. 돌아와서 따라잡는 중이면 세지 않는다.
    /// </summary>
    public int GetLag(int seat) => _seats[seat] == ESeat.Returning ? 0 : Math.Max(Tick - _reportedTicks[seat] - _checkInterval, 0);

    /// <summary>
    /// 불러오기를 마쳤거나, 끊긴 사이의 틱을 다 따라잡았다.
    /// </summary>
    public void SetReady(int seat)
    {
        if (_seats[seat] == ESeat.Returning)
        {
            _items.Enqueue(new TurnItem(seat, null, IsReturn: true));
            _joinedTicks[seat] = Tick;
            _reportedTicks[seat] = Tick / _checkInterval * _checkInterval;
            _seats[seat] = ESeat.Playing;
        }
        else if (_seats[seat] == ESeat.Loading)
        {
            _seats[seat] = ESeat.Playing;
        }
    }

    public void Receive(int seat, byte[] input)
    {
        if (_seats[seat] == ESeat.Playing)
        {
            _items.Enqueue(new TurnItem(seat, input));
        }
    }

    /// <param name="canReturn">줄이 끊긴 것이라 돌아올 수 있다</param>
    public void Drop(int seat, bool canReturn = false)
    {
        if (_seats[seat] == ESeat.Left)
        {
            return;
        }

        if (_seats[seat] is ESeat.Loading or ESeat.Playing)
        {
            _items.Enqueue(new TurnItem(seat, null));
        }

        _seats[seat] = canReturn ? ESeat.Away : ESeat.Left;
    }

    /// <summary>
    /// 끊겼던 사람이 다시 이어졌다. 여기까지의 틱은 <see cref="History"/>로 보내고, 이 뒤로는 남들과 똑같이 보낸다.
    /// </summary>
    public void Resume(int seat) => _seats[seat] = ESeat.Returning;

    /// <summary>
    /// 무슨 일이 있었던 틱만 순서대로 쌓아 둔다. 한 번 보낼 때마다 기록을 복사하지 않는다.
    /// </summary>
    public IReadOnlyList<(int Tick, TurnItem[] Items)> History => _history;

    /// <summary>
    /// 요청한 틱부터 보낼 첫 기록의 위치다. 보낼 것이 없으면 끝을 돌려준다.
    /// </summary>
    public int FirstHistoryIndex(int from)
    {
        int first = 0;
        int end = _history.Count;
        while (first < end)
        {
            int mid = first + (end - first) / 2;
            if (_history[mid].Tick < from)
            {
                first = mid + 1;
            }
            else
            {
                end = mid;
            }
        }

        return first;
    }

    /// <summary>
    /// 모인 입력을 한 틱으로 묶는다.
    /// </summary>
    public TurnItem[] Take()
    {
        int tick = Tick++;
        if (_items.Count == 0)
        {
            return [];
        }

        var items = new TurnItem[Math.Min(_items.Count, MAX_TURN_ITEMS)];
        for (int index = 0; index < items.Length; index++)
        {
            items[index] = _items.Dequeue();
        }

        _history.Add((tick, items));
        return items;
    }

    /// <summary>
    /// 체크섬을 받는다. 차례를 건너뛴 것은 버린다. 계속 그러면 밀린 사람으로 친다.
    /// </summary>
    public void Report(int seat, int tick, ulong checksum)
    {
        if (_seats[seat] is not (ESeat.Loading or ESeat.Playing) || tick != _reportedTicks[seat] + _checkInterval || tick > Tick)
        {
            return;
        }

        _reportedTicks[seat] = tick;
        if (!_checks.TryGetValue(tick, out Dictionary<int, ulong>? check))
        {
            _checks.Add(tick, check = new Dictionary<int, ulong>());
        }

        check[seat] = checksum;
    }

    /// <summary>
    /// 남아 있는 사람 모두가 보낸 틱을 하나 골라 견준다. 더 많은 쪽이 맞다고 보고, 수가 같으면 앞자리가 있는 쪽을 따른다.
    /// </summary>
    /// <param name="odd">다수와 다른 자리들</param>
    public bool TryFindDesync(out int tick, out int[] odd)
    {
        while (_checks.Count > 0)
        {
            (int oldest, Dictionary<int, ulong> check) = _checks.First();
            if (Enumerable.Range(0, _seats.Length).Any(seat => IsJudged(seat, oldest) && !check.ContainsKey(seat)))
            {
                break;
            }

            _checks.Remove(oldest);
            KeyValuePair<int, ulong>[] present = check.Where(pair => IsJudged(pair.Key, oldest)).OrderBy(static pair => pair.Key).ToArray();
            if (present.Length == 0)
            {
                continue;
            }

            ulong right = present.GroupBy(static pair => pair.Value).OrderByDescending(static group => group.Count()).First().Key;
            odd = present.Where(pair => pair.Value != right).Select(static pair => pair.Key).ToArray();
            if (odd.Length > 0)
            {
                tick = oldest;
                return true;
            }
        }

        tick = 0;
        odd = [];
        return false;
    }

    // 돌아온 사람은 돌아온 뒤의 틱만 견준다. 따라잡는 동안의 체크섬은 보내지 않는다.
    private bool IsJudged(int seat, int tick) => _seats[seat] is ESeat.Loading or ESeat.Playing && tick > _joinedTicks[seat];
}
