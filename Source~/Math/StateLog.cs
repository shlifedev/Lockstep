using System;
using System.Globalization;
using System.IO;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 게임 상태를 체크섬 하나로 줄이면서, 넣은 값을 이름과 함께 최근 몇 번만큼 들고 있는다.
/// 여러 기기의 체크섬을 견주다가 다르면 그 틱의 값을 글로 적어, 어느 값부터 달랐는지 찾는다.
/// </summary>
public sealed class StateLog
{
    private const ulong OFFSET = 14695981039346656037;
    private const ulong PRIME = 1099511628211;

    // NaN은 기기마다 비트가 달라서 하나로 맞춘다.
    private const long NAN_BITS = 0x7FF8_0000_0000_0000;

    private readonly Record[] _records;
    private int _next;
    private Record? _current;
    private string? _group;
    private int _groupIndex;

    /// <param name="capacity">들고 있을 횟수. 상대의 체크섬이 늦게 와도 그 틱의 값이 남아 있을 만큼이면 된다.</param>
    public StateLog(int capacity = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        _records = new Record[capacity];
        for (int index = 0; index < capacity; index++)
        {
            _records[index] = new Record();
        }
    }

    /// <summary>
    /// 한 틱의 상태를 넣기 시작한다. 가장 오래된 기록을 덮어쓴다.
    /// </summary>
    public void Begin(int tick)
    {
        _current = _records[_next];
        _current.Tick = tick;
        _current.Count = 0;
        _current.Checksum = OFFSET;
        _next = (_next + 1) % _records.Length;
        _group = null;
        _groupIndex = 0;
    }

    /// <summary>
    /// 뒤에 넣는 값이 무엇의 것인지 정한다. 적을 때 <c>enemy[2].x</c>처럼 이름 앞에 붙는다.
    /// </summary>
    public void Enter(string group, int index)
    {
        _group = group;
        _groupIndex = index;
        Mix((ulong)index);
    }

    public void Add(string name, long value) => Add(name, value, EKind.Integer);

    public void Add(string name, ulong value) => Add(name, (long)value, EKind.Unsigned);

    public void Add(string name, bool value) => Add(name, value ? 1 : 0, EKind.Integer);

    public void Add(string name, double value) =>
        Add(name, double.IsNaN(value) ? NAN_BITS : BitConverter.DoubleToInt64Bits(value), EKind.Real);

    /// <summary>
    /// 다 넣고 체크섬을 받는다.
    /// </summary>
    public ulong End()
    {
        ulong checksum = GetCurrent().Checksum;
        _current = null;
        return checksum;
    }

    /// <summary>
    /// 그 틱에 넣은 값을 한 줄에 하나씩 적는다. 소수는 끝자리까지 견줄 수 있게 비트도 적는다. 이미 지워진 틱이면 아무것도 적지 않고 거짓을 돌려준다.
    /// </summary>
    public bool TryWrite(int tick, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        foreach (Record record in _records)
        {
            if (record.Tick == tick && record != _current)
            {
                record.Write(writer);
                return true;
            }
        }

        return false;
    }

    private void Add(string name, long bits, EKind kind)
    {
        GetCurrent().Add(new Entry(name, _group, _groupIndex, bits, kind));
        Mix((ulong)bits);
    }

    // 곱셈은 위쪽 비트로만 번진다. 소수는 위쪽 비트만 다를 때가 많아서, 두 값의 부호가 함께 뒤집히면 차이가 서로 지워진다. 그래서 위쪽을 아래로 내려 섞는다.
    private void Mix(ulong value)
    {
        Record record = GetCurrent();
        ulong mixed = unchecked((record.Checksum ^ value) * PRIME);
        record.Checksum = mixed ^ (mixed >> 32);
    }

    private Record GetCurrent() => _current ?? throw new InvalidOperationException("Begin을 먼저 불러야 합니다.");

    private enum EKind : byte
    {
        Integer,
        Unsigned,
        Real
    }

    private readonly record struct Entry(string Name, string? Group, int GroupIndex, long Bits, EKind Kind);

    private sealed class Record
    {
        private Entry[] _entries = new Entry[64];

        // 아직 쓰지 않은 기록은 어느 틱과도 맞지 않아야 한다.
        public int? Tick;
        public int Count;
        public ulong Checksum;

        public void Add(in Entry entry)
        {
            if (Count == _entries.Length)
            {
                Array.Resize(ref _entries, Count * 2);
            }

            _entries[Count++] = entry;
        }

        public void Write(TextWriter writer)
        {
            CultureInfo culture = CultureInfo.InvariantCulture;
            writer.WriteLine(string.Format(culture, "tick {0} checksum {1:x16}", Tick, Checksum));
            foreach (Entry entry in _entries.AsSpan(0, Count))
            {
                string name = entry.Group == null ? entry.Name : string.Format(culture, "{0}[{1}].{2}", entry.Group, entry.GroupIndex, entry.Name);
                string value = entry.Kind switch
                {
                    EKind.Real => string.Format(culture, "{0:R} ({1:x16})", BitConverter.Int64BitsToDouble(entry.Bits), entry.Bits),
                    EKind.Unsigned => ((ulong)entry.Bits).ToString(culture),
                    _ => entry.Bits.ToString(culture)
                };
                writer.WriteLine($"{name} = {value}");
            }
        }
    }
}
