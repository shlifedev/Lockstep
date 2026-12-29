using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using DeterministicLockstep.Determinism;
using DeterministicLockstep.Randomness;

#if TEST_MATH_REWRITE
// 같은 입력 기록을 플랫폼 함수로 작성한 소스에도 대조한다. 빌드 과정에서 두 호출 모두 바뀌어야 한다.
using MovementMath = System.Math;
#else
using MovementMath = DeterministicLockstep.Determinism.StableMath;
#endif

[assembly: Deterministic]

namespace DeterministicLockstep.Tests;

public enum EBuilding : byte
{
    Farm,
    House,
    Tower
}

/// <summary>
/// 칸을 골라 건물을 놓는다.
/// </summary>
public readonly record struct PlaceInput(byte X, byte Y, EBuilding Building);

/// <summary>
/// 여럿이 마을 하나를 같이 짓는 시험용 게임이다. 액션 게임과 입력 방식이 달라서, 모듈이 한 게임의 사정에 맞춰지지 않았는지 본다.
/// </summary>
public sealed class VillageGame : ILockstepGame<PlaceInput>
{
    private const int SIZE = 12;
    private const int BUILD_COST = 30;

    private readonly int?[] _cells = new int?[SIZE * SIZE];
    private readonly int[] _gold;
    private readonly bool[] _isAway;
    private readonly List<(double X, double Y, double Angle)> _villagers = new();
    private readonly StateLog _log = new(20);
    private readonly Pcg32 _dice;

    public int Tick { get; private set; }

    /// <summary>
    /// 자리마다 놓은 건물 수다.
    /// </summary>
    public int[] Built { get; }

    /// <summary>
    /// 사람이 나간 자리와 그 틱이다.
    /// </summary>
    public List<(int Seat, int Tick)> Departures { get; } = new();

    /// <summary>
    /// 사람이 돌아온 자리와 그 틱이다.
    /// </summary>
    public List<(int Seat, int Tick)> Returns { get; } = new();

    public List<(int Seat, PlaceInput Input)> Applied { get; } = new();

    public StateLog Log => _log;

    public static byte[] Start(int seed, int players)
    {
        var start = new byte[5];
        BinaryPrimitives.WriteInt32LittleEndian(start, seed);
        start[4] = checked((byte)players);
        return start;
    }

    public static VillageGame Create(byte[] start) => new(BinaryPrimitives.ReadInt32LittleEndian(start), start[4]);

    public VillageGame(int seed, int players)
    {
        _dice = new Pcg32(seed);
        _gold = new int[players];
        _isAway = new bool[players];
        Built = new int[players];
        for (int index = 0; index < 20; index++)
        {
            _villagers.Add((Roll() * SIZE, Roll() * SIZE, Roll() * Math.PI * 2));
        }
    }

    public void Apply(int seat, in PlaceInput input)
    {
        Applied.Add((seat, input));
        int cell = (input.Y * SIZE) + input.X;
        if (input.X >= SIZE || input.Y >= SIZE || _cells[cell] != null || _gold[seat] < BUILD_COST)
        {
            return;
        }

        _gold[seat] -= BUILD_COST;
        _cells[cell] = (seat * 10) + (int)input.Building;
        Built[seat]++;
    }

    public void Leave(int seat)
    {
        _isAway[seat] = true;
        Departures.Add((seat, Tick));
    }

    public void Return(int seat)
    {
        _isAway[seat] = false;
        Returns.Add((seat, Tick));
    }

    public void Step()
    {
        Tick++;
        for (int seat = 0; seat < _gold.Length; seat++)
        {
            _gold[seat] += _isAway[seat] ? 0 : 1;
        }

        for (int index = 0; index < _villagers.Count; index++)
        {
            (double x, double y, double angle) = _villagers[index];
            angle += (Roll() - 0.5) * 0.3;
            x = Math.Clamp(x + (MovementMath.Cos(angle) * 0.05), 0, SIZE);
            y = Math.Clamp(y + (MovementMath.Sin(angle) * 0.05), 0, SIZE);
            _villagers[index] = (x, y, angle);
        }
    }

    public ulong GetChecksum()
    {
        _log.Begin(Tick);
        _log.Add("dice", _dice.State);
        _log.Add("tick", Tick);
        for (int seat = 0; seat < _gold.Length; seat++)
        {
            _log.Enter("player", seat);
            _log.Add("gold", _gold[seat]);
            _log.Add("built", Built[seat]);
            _log.Add("away", _isAway[seat]);
        }

        for (int index = 0; index < _villagers.Count; index++)
        {
            _log.Enter("villager", index);
            _log.Add("x", _villagers[index].X);
            _log.Add("y", _villagers[index].Y);
            _log.Add("angle", _villagers[index].Angle);
        }

        for (int index = 0; index < _cells.Length; index++)
        {
            _log.Enter("cell", index);
            _log.Add("building", _cells[index] ?? -1);
        }

        return _log.End();
    }

    /// <summary>
    /// 이 기기에서만 계산이 틀린 것처럼 만든다.
    /// </summary>
    public void Corrupt(int seat) => _gold[seat]++;

    // 0 이상 1 미만이다.
    private double Roll() => _dice.NextInt(1 << 20) / (double)(1 << 20);
}

public sealed class PlaceSerializer : IInputSerializer<PlaceInput>
{
    public void Write(BinaryWriter writer, in PlaceInput input)
    {
        writer.Write(input.X);
        writer.Write(input.Y);
        writer.Write((byte)input.Building);
    }

    public PlaceInput Read(BinaryReader reader)
    {
        var input = new PlaceInput(reader.ReadByte(), reader.ReadByte(), (EBuilding)reader.ReadByte());
        return Enum.IsDefined(typeof(EBuilding), input.Building) ? input : throw new BadMessageException("없는 건물이다.");
    }
}
