using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DeterministicLockstep;

/// <summary>
/// 방을 열거나 들어갈 때 게임이 정하는 것들이다.
/// </summary>
public sealed class RoomOptions
{
    public const int DEFAULT_CHECK_INTERVAL = 30;

    /// <summary>
    /// 규칙과 표가 같은지 견주는 값이다. 다르면 전투도 다르게 흘러가므로 같은 방에 들이지 않는다.
    /// </summary>
    public ulong Version { get; }

    /// <summary>
    /// 방장이 부른 판에 갈지 정한다. 방장이 넘긴 내용을 받아서, 가면 내 캐릭터 같은 것을 바이트로 돌려주고 못 가면 null을 돌려준다.
    /// </summary>
    public Func<byte[], byte[]?> Answer { get; }

    /// <summary>
    /// 정해진 계산을 해 본 결과다. 같은 버전인데 이 값이 다르면 그 기기는 계산이 다르게 나오는 것이라 들이지 않는다.
    /// </summary>
    public ulong Probe { get; init; }

    /// <summary>
    /// 1초에 돌리는 틱 수다.
    /// </summary>
    public int TickRate { get; init; } = 60;

    /// <summary>
    /// 몇 틱마다 서로의 상태를 견줄지다.
    /// </summary>
    public int CheckInterval { get; init; } = DEFAULT_CHECK_INTERVAL;

    /// <summary>
    /// 방장까지 합친 최대 인원이다.
    /// </summary>
    public int MaxMembers { get; init; } = 4;

    /// <summary>
    /// 불렀을 때 대답을 기다리는 시간(초)이다. 늦으면 두고 간다.
    /// </summary>
    public double AnswerSeconds { get; init; } = 3;

    /// <summary>
    /// 판을 불러올 때까지 기다리는 시간(초)이다. 늦으면 두고 시작한다.
    /// </summary>
    public double LoadingSeconds { get; init; } = 20;

    /// <summary>
    /// 이만큼(초) 밀린 사람은 그 판에서 뺀다. 기기가 느려서 못 따라오거나 틱을 돌리지 않는 사람이다. 방장이 정한 값을 쓴다.
    /// </summary>
    public double LagSeconds { get; init; } = 20;

    /// <summary>
    /// 이만큼(초) 아무 소식이 없으면 끊긴 것으로 본다.
    /// </summary>
    public double SilenceSeconds { get; init; } = 10;

    /// <summary>
    /// 판에 있던 사람이 모두 끊겼을 때, 돌아올 수 있게 그 판을 멈춘 채로 남겨 두는 시간(초)이다. 한 명이라도 남아 있으면 그 판이 끝날 때까지 돌아올 수 있다.
    /// </summary>
    public double RejoinSeconds { get; init; } = 60;

    /// <summary>
    /// 초로 재는 시계다. 게임을 멈춰도 흘러야 한다.
    /// </summary>
    public Func<double> Clock { get; init; } = static () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public RoomOptions(ulong version, Func<byte[], byte[]?> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        Version = version;
        Answer = answer;
    }
}

/// <summary>
/// 방에 있는 한 사람이다.
/// </summary>
/// <param name="Id">방에서 쓰는 번호. 방장은 0이고, 나갔다 들어오면 바뀐다</param>
/// <param name="Card">이름이나 직업처럼 방에서 보여 줄 것을 게임이 담은 바이트</param>
public readonly record struct RoomMember(int Id, byte[] Card);

/// <summary>
/// 다 같이 시작하는 판이다. 받은 내용으로 게임을 만들어 <see cref="Room.Attach"/>에 넘긴다.
/// </summary>
public sealed class RunStart
{
    internal int Id { get; }

    /// <summary>
    /// 내 자리다. 이것만 사람마다 다르다.
    /// </summary>
    public int Seat { get; }

    /// <summary>
    /// 자리마다 앉은 사람의 번호다.
    /// </summary>
    public IReadOnlyList<int> Members { get; }

    /// <summary>
    /// 방장이 보낸 시작 정보의 복사본이다. 자기 캐릭터도 여기서 꺼내 써야 모두가 같은 상태에서 시작한다.
    /// </summary>
    public byte[] Data => (byte[])_data.Clone();

    private readonly byte[] _data;

    /// <summary>
    /// 하던 판으로 돌아가는 것이다. 첫 틱부터 다시 돌려 따라잡으므로 새 판과 똑같이 준비하면 된다.
    /// </summary>
    public bool IsRejoin { get; internal set; }

    internal RunStart(int id, int seat, IReadOnlyList<int> members, byte[] data)
    {
        Id = id;
        Seat = seat;
        Members = members;
        _data = data;
    }
}

/// <summary>
/// 방에서 화면에 알려 줄 일이다.
/// </summary>
public enum ERoomNews
{
    /// <summary>
    /// 방에 들어왔다.
    /// </summary>
    Entered,

    /// <summary>
    /// 다른 사람이 들어왔다.
    /// </summary>
    Joined,

    /// <summary>
    /// 다른 사람이 나갔다.
    /// </summary>
    Left,

    /// <summary>
    /// 누군가의 카드가 바뀌었다.
    /// </summary>
    CardChanged,

    /// <summary>
    /// 방이 꽉 차서 못 들어갔다.
    /// </summary>
    Full,

    /// <summary>
    /// 게임의 버전이나 표가 달라서 못 들어갔다.
    /// </summary>
    VersionMismatch,

    /// <summary>
    /// 버전은 같은데 계산 결과가 달라서 못 들어갔다.
    /// </summary>
    DeviceMismatch,

    /// <summary>
    /// 방장과 끊겼고 더는 기다리지 않는다. 방이 끝나고, 하던 판은 혼자 이어 간다.
    /// </summary>
    Disconnected,

    /// <summary>
    /// 대답하거나 불러오는 것이 늦어서 두고 갔다.
    /// </summary>
    LeftBehind,

    /// <summary>
    /// 내 상태가 다른 사람들과 달라졌다. 하던 판은 혼자 이어 간다.
    /// </summary>
    Desynced,

    /// <summary>
    /// 내 게임이 틱을 따라가지 못해 너무 밀렸다. 하던 판은 혼자 이어 간다.
    /// </summary>
    FellBehind,

    /// <summary>
    /// 방장과 줄이 끊겼지만 하던 판을 멈춰 두고 기다린다. 새 줄을 이어 <see cref="GuestRoom.Reconnect"/>에 넘기면 돌아간다.
    /// </summary>
    Lost,

    /// <summary>
    /// 하던 판을 따라잡아서 다시 같이 한다.
    /// </summary>
    Rejoined,

    /// <summary>
    /// 돌아가려던 판이 이미 끝났다. 방에는 다시 들어왔고, 하던 판은 혼자 이어 간다.
    /// </summary>
    RunOver
}
