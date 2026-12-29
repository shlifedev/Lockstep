using System;
using System.Collections.Generic;
using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 한 판의 입력 기록이다. 시작 정보와 함께 있으면 그 판을 처음부터 똑같이 다시 돌린다.
/// 세션이 늘 남기고 있으니 리플레이로 저장하거나, 버그를 다시 볼 때 쓴다.
/// </summary>
public sealed class TurnLog
{
    private const int MAGIC = 0x474F4C54; // TLOG
    private const byte FORMAT = 1;

    private readonly byte[] _start;
    private readonly List<(int Tick, TurnItem[] Items)> _turns = new();
    private readonly List<(int Tick, ulong Checksum)> _checksums = new();

    /// <summary>
    /// 이 판을 돌린 게임의 버전이다. 다르면 다시 돌려도 같은 판이 나오지 않는다.
    /// </summary>
    public ulong Version { get; }

    /// <summary>
    /// 게임이 만든 시작 정보의 복사본이다. 읽은 배열을 고쳐도 기록은 바뀌지 않는다.
    /// </summary>
    public byte[] Start => (byte[])_start.Clone();

    /// <summary>
    /// 기록한 사람이 앉아 있던 자리다.
    /// </summary>
    public int Seat { get; }

    /// <summary>
    /// 기록이 끝난 틱이다.
    /// </summary>
    public int EndTick { get; private set; }

    internal IReadOnlyList<(int Tick, TurnItem[] Items)> Turns => _turns;

    internal IReadOnlyList<(int Tick, ulong Checksum)> Checksums => _checksums;

    // 공개 API에서 빌려 온 배열은 복사한다. 직접 읽었거나 이미 복사한 배열만 그대로 보관한다.
    internal TurnLog(ulong version, byte[] start, int seat, bool ownsStart = false)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegative(seat);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seat, (int)byte.MaxValue);
        if (start.Length > Message.MAX_BYTES)
        {
            throw new ArgumentException($"시작 정보는 {Message.MAX_BYTES}바이트까지입니다.", nameof(start));
        }

        Version = version;
        _start = ownsStart ? start : (byte[])start.Clone();
        Seat = seat;
    }

    internal static TurnLog NewRecording(TurnLog source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new TurnLog(source.Version, source._start, source.Seat, ownsStart: true);
    }

    /// <summary>
    /// 기록한 입력과 체크섬만 저장한다. 마지막 정기 검사 이후의 상태까지 검증하려면 세션의 SaveReplay를 쓴다.
    /// </summary>
    public void Save(Stream stream) => Save(stream, null);

    internal void Save(Stream stream, ulong? finalChecksum)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(MAGIC);
        writer.Write(FORMAT);
        writer.Write(Version);
        writer.Write((byte)Seat);
        Message.WriteBytes(writer, _start);
        writer.Write(EndTick);
        writer.Write(_turns.Count);
        foreach ((int tick, TurnItem[] items) in _turns)
        {
            writer.Write(tick);
            Message.WriteTurn(writer, items);
        }

        writer.Write(_checksums.Count + (finalChecksum.HasValue ? 1 : 0));
        foreach ((int tick, ulong checksum) in _checksums)
        {
            writer.Write(tick);
            writer.Write(checksum);
        }

        if (finalChecksum is { } last)
        {
            writer.Write(EndTick);
            writer.Write(last);
        }
    }

    /// <summary>
    /// 기록이 아니거나 깨졌으면 <see cref="BadMessageException"/>을 던진다.
    /// </summary>
    public static TurnLog Load(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        try
        {
            if (reader.ReadInt32() != MAGIC || reader.ReadByte() != FORMAT)
            {
                throw new BadMessageException("입력 기록이 아닙니다.");
            }

            ulong version = reader.ReadUInt64();
            int seat = reader.ReadByte();
            var log = new TurnLog(version, Message.ReadBytes(reader), seat, ownsStart: true) { EndTick = ReadCount(reader) };
            int next = 0;
            for (int left = ReadCount(reader); left > 0; left--)
            {
                int tick = ReadTick(reader, next, log.EndTick - 1);
                log._turns.Add((tick, Message.ReadTurn(reader, byte.MaxValue + 1)));
                next = tick + 1;
            }

            int previous = 0; // 체크섬은 틱을 돌린 뒤에 구한다.
            for (int left = ReadCount(reader); left > 0; left--)
            {
                if (previous == log.EndTick)
                {
                    throw new BadMessageException("마지막 틱 뒤에 체크섬이 더 있습니다.");
                }

                int tick = ReadTick(reader, previous + 1, log.EndTick);
                log._checksums.Add((tick, reader.ReadUInt64()));
                previous = tick;
            }

            return log;
        }
        catch (EndOfStreamException)
        {
            throw new BadMessageException("입력 기록이 중간에 잘렸습니다.");
        }
    }

    // 아무 일도 없던 틱은 적지 않는다.
    internal void Add(int tick, TurnItem[] items)
    {
        EndTick = tick + 1;
        if (items.Length > 0)
        {
            _turns.Add((tick, items));
        }
    }

    internal void AddChecksum(int tick, ulong checksum) => _checksums.Add((tick, checksum));

    private static int ReadCount(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        return count >= 0 ? count : throw new BadMessageException("입력 기록이 깨졌습니다.");
    }

    // 틱이 순서대로 적혀 있지 않으면 다시 돌릴 때 입력이 조용히 빠진다.
    private static int ReadTick(BinaryReader reader, int first, int last)
    {
        int tick = reader.ReadInt32();
        return tick >= first && tick <= last ? tick : throw new BadMessageException("입력 기록의 순서가 맞지 않습니다.");
    }
}
