using System;
using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 한 판을 한 틱씩 돌린다. 화면은 혼자인지 여럿인지 리플레이인지 모른 채 입력을 넘기고 틱을 청한다.
/// </summary>
public abstract class LockstepSession<TInput>
{
    private readonly IInputSerializer<TInput> _serializer;
    private readonly int _checkInterval;

    public ILockstepGame<TInput> Game { get; }

    /// <summary>
    /// 이 기기 앞에 앉은 사람의 자리다.
    /// </summary>
    public int Seat => Log.Seat;

    /// <summary>
    /// 지금까지의 입력 기록이다.
    /// </summary>
    public TurnLog Log { get; }

    /// <summary>
    /// 다른 사람과 같이 돌리는 중이다. 이때는 창을 열어도 게임을 멈추면 안 되고, 상태를 직접 고치는 치트도 쓰면 안 된다.
    /// </summary>
    public virtual bool IsShared => false;

    /// <summary>
    /// 시간을 얼마나 빨리 흘릴지다. 늦게 받은 틱이 쌓이면 조금 빨리 돌려서 따라잡는다.
    /// </summary>
    public virtual double Pace => 1;

    private protected LockstepSession(ILockstepGame<TInput> game, IInputSerializer<TInput> serializer, TurnLog log, int checkInterval)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(serializer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(checkInterval);

        if (game.Tick != 0)
        {
            throw new ArgumentException("새 판은 0틱에서 시작해야 합니다.", nameof(game));
        }

        Game = game;
        Log = log;
        _serializer = serializer;
        _checkInterval = checkInterval;
    }

    /// <summary>
    /// 내 입력을 넣는다. 혼자면 다음 틱에, 여럿이면 방장을 거쳐서 들어간다.
    /// </summary>
    public abstract void Send(in TInput input);

    /// <summary>
    /// 한 틱을 돌린다. 아직 돌릴 수 없으면 아무것도 하지 않고 거짓을 돌려준다.
    /// </summary>
    public abstract bool TryStep();

    /// <summary>
    /// 이 판에서 빠진다. 남은 사람들은 이 자리가 빈 채로 계속한다.
    /// </summary>
    public virtual void Leave()
    {
    }

    /// <summary>
    /// 마지막 틱까지 견줄 수 있는 리플레이를 저장한다. 정기 검사 사이에 끝난 판도 마지막 상태를 파일에만 덧붙인다.
    /// 다른 사람에게 보낼 체크섬과 진행 중인 <see cref="Log"/>의 검사 주기는 바꾸지 않는다.
    /// </summary>
    public void SaveReplay(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        int tick = Game.Tick;
        if (tick != Log.EndTick)
        {
            throw new InvalidOperationException("세션 밖에서 진행한 틱은 저장할 수 없습니다.");
        }

        bool needsEnd = tick != 0 && (Log.Checksums.Count == 0 || Log.Checksums[^1].Tick != tick);
        Log.Save(stream, needsEnd ? Game.GetChecksum() : null);
    }

    private protected byte[] Encode(in TInput input)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        _serializer.Write(writer, input);
        writer.Flush();
        return stream.Length <= Message.MAX_INPUT_BYTES ? stream.ToArray() : throw new InvalidOperationException($"입력 하나는 {Message.MAX_INPUT_BYTES}바이트를 넘을 수 없습니다.");
    }

    private protected void Step(TurnItem[] items, bool compareRecorded = false)
    {
        int tick = Game.Tick;
        if (tick != Log.EndTick || tick == int.MaxValue)
        {
            throw new InvalidOperationException("세션의 틱과 입력 기록이 이어지지 않습니다.");
        }

        if (items.Length > ushort.MaxValue)
        {
            throw new InvalidOperationException($"한 틱에 기록할 입력은 {ushort.MaxValue}개까지입니다.");
        }

        foreach (TurnItem item in items)
        {
            if (item.IsReturn)
            {
                Game.Return(item.Seat);
            }
            else if (item.Input == null)
            {
                Game.Leave(item.Seat);
            }
            else if (TryDecode(item.Input, out TInput input))
            {
                Game.Apply(item.Seat, input);
            }
        }

        Game.Step();
        if (Game.Tick != tick + 1)
        {
            throw new InvalidOperationException("Step을 부르면 Tick이 1 올라야 합니다.");
        }

        Log.Add(tick, items);
        if (compareRecorded || Game.Tick % _checkInterval == 0)
        {
            ulong checksum = Game.GetChecksum();
            Log.AddChecksum(Game.Tick, checksum);
            Check(Game.Tick, checksum);
        }
    }

    private protected virtual void Check(int tick, ulong checksum)
    {
    }

    // 모두가 같은 바이트를 받으므로, 못 읽는 입력은 모두에게서 똑같이 빠진다.
    private bool TryDecode(byte[] bytes, out TInput input)
    {
        try
        {
            input = _serializer.Read(new BinaryReader(new MemoryStream(bytes, writable: false)));
            return true;
        }
        catch (Exception exception) when (exception is BadMessageException or IOException)
        {
            input = default!;
            return false;
        }
    }
}
