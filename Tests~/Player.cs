using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace DeterministicLockstep.Tests;

/// <summary>
/// 게임 하나를 켠 사람이다. 실제 게임처럼 프레임마다 방을 처리하고 틱을 돌린다.
/// </summary>
public sealed class Player
{
    private readonly World _world;
    private readonly double _frameSeconds;
    private readonly Random _hands;
    private double _nextFrame;
    private double _elapsed;
    private double _loadedAt;
    private RunStart? _start;
    private double _nextLinkTime;

    public Room Room { get; }
    public RelaySession<PlaceInput>? Session { get; private set; }
    public VillageGame? Game => (VillageGame?)Session?.Game;
    public List<ERoomNews> News { get; } = new();
    public List<(int From, byte[] Note)> Notes { get; } = new();
    public List<int> DesyncTicks { get; } = new();
    public int StartCount { get; private set; }

    public bool CanGo { get; set; } = true;
    public double LoadingSeconds { get; set; } = 0.3;

    /// <summary>
    /// 1초에 누르는 횟수다.
    /// </summary>
    public double PressesPerSecond { get; set; } = 6;

    /// <summary>
    /// 창이 멈춘 것처럼 프레임을 돌리지 않는다.
    /// </summary>
    public bool IsFrozen { get; set; }

    /// <summary>
    /// 방은 처리하지만 틱은 돌리지 않는다.
    /// </summary>
    public bool SkipSteps { get; set; }

    /// <summary>
    /// 틱을 돌리기 직전에 부른다.
    /// </summary>
    public Action<VillageGame>? BeforeStep { get; set; }

    /// <summary>
    /// 끊긴 방에 다시 이을 줄을 만든다. 없으면 끊긴 채로 기다린다.
    /// </summary>
    public Func<ILink>? Relink { get; set; }

    public Player(World world, Func<RoomOptions, Room> open, double frameRate, int seed, ulong version, ulong probe)
    {
        _world = world;
        _frameSeconds = 1 / frameRate;
        _hands = new Random(seed);
        _nextFrame = world.Now + (_hands.NextDouble() * _frameSeconds);
        Room = open(new RoomOptions(version, _ => CanGo ? [(byte)seed] : null)
        {
            Clock = () => world.Now,
            Probe = probe,
            TickRate = World.TICK_RATE
        });
        Room.Heard += News.Add;
        Room.NoteReceived += (from, note) => Notes.Add((from, note));
        Room.DesyncFound += DesyncTicks.Add;
        Room.Started += start =>
        {
            _start = start;
            _loadedAt = world.Now + LoadingSeconds;
            Session = null;
            StartCount++;
        };
    }

    /// <summary>
    /// 방장이 새 판을 부른다.
    /// </summary>
    public void Call(int seed) => ((HostRoom)Room).Call([], characters => VillageGame.Start(seed, characters.Count));

    /// <summary>
    /// 마을로 돌아간다.
    /// </summary>
    public void GoToTown()
    {
        Session!.Leave();
        Session = null;
    }

    public void Update()
    {
        if (_world.Now < _nextFrame || IsFrozen)
        {
            return;
        }

        const double LONGEST_FRAME = 0.1;

        double delta = Math.Min(_world.Now - _nextFrame + _frameSeconds, LONGEST_FRAME);
        _nextFrame = _world.Now + _frameSeconds;
        if (Session != null && _hands.NextDouble() < PressesPerSecond * delta)
        {
            Session.Send(new PlaceInput((byte)_hands.Next(12), (byte)_hands.Next(12), (EBuilding)_hands.Next(3)));
        }

        Room.Poll();
        if (Room is GuestRoom { NeedsLink: true } lost && Relink != null && _world.Now >= _nextLinkTime)
        {
            const double RETRY_SECONDS = 1;

            _nextLinkTime = _world.Now + RETRY_SECONDS;
            lost.Reconnect(Relink());
        }

        if (_start != null && _world.Now >= _loadedAt)
        {
            Session = Room.Attach(_start, Create(_start.Data), new PlaceSerializer());
            _start = null;
            _elapsed = 0;
        }

        if (Session == null || SkipSteps)
        {
            return;
        }

        const double TICK_SECONDS = 1.0 / World.TICK_RATE;

        while (Session.IsCatchingUp && Session.TryStep())
        {
        }

        _elapsed += delta * Session.Pace;
        while (_elapsed >= TICK_SECONDS)
        {
            BeforeStep?.Invoke(Game!);
            if (!Session.TryStep())
            {
                _elapsed = TICK_SECONDS;
                break;
            }

            _elapsed -= TICK_SECONDS;
        }
    }

    public static VillageGame Create(byte[] start) => VillageGame.Create(start);
}

/// <summary>
/// 시계와 인터넷을 흉내 내서 여러 사람의 게임을 한 번에 돌린다. 실제 시간을 기다리지 않아서 빠르고, 돌릴 때마다 결과가 같다.
/// </summary>
public sealed class World : IDisposable
{
    public const int TICK_RATE = 60;
    public const ulong VERSION = 7;

    private readonly MemoryListener _listener = new();
    private readonly Queue<LagProfile> _lags = new();
    private readonly Dictionary<Player, ILink> _links = new();
    private readonly List<Player> _players = new();
    private int _seed;

    public double Now { get; private set; }

    /// <summary>
    /// 방을 열고 게임을 켠다.
    /// </summary>
    public Player Host(double frameRate = 60)
    {
        int seed = ++_seed;
        return Add(new Player(this, options => new HostRoom(options, new LaggyListener(this), [(byte)seed]), frameRate, seed, VERSION, probe: 1));
    }

    public Player Join(LagProfile lag = default, double frameRate = 60, ulong version = VERSION, ulong probe = 1)
    {
        int seed = ++_seed;
        return Add(new Player(this, options => new GuestRoom(options, Connect(lag, seed), [(byte)seed]), frameRate, seed, version, probe));
    }

    /// <summary>
    /// 끊겨도 하던 판으로 돌아오는 사람이다. 같은 key로 또 부르면 게임을 껐다 켠 것이 된다.
    /// </summary>
    /// <param name="relinks">끊기면 스스로 다시 잇는다</param>
    public Player JoinToStay(Guid key, LagProfile lag = default, double frameRate = 60, bool relinks = true)
    {
        int seed = ++_seed;
        ILink link = Connect(lag, seed);
        Player player = Add(new Player(this, options => new GuestRoom(options, link, [(byte)seed], key), frameRate, seed, VERSION, probe: 1));
        _links[player] = link;
        player.Relink = !relinks ? null : () => _links[player] = Connect(lag, ++_seed);
        return player;
    }

    /// <summary>
    /// 인사 없이 줄만 끊는다. 게임은 켜져 있다.
    /// </summary>
    public void Cut(Player player) => _links[player].Dispose();

    /// <summary>
    /// 게임이 튕겼다. 방장은 줄이 끊긴 것만 안다.
    /// </summary>
    public void Crash(Player player)
    {
        Cut(player);
        _players.Remove(player);
    }

    /// <summary>
    /// 방에 그냥 줄만 잇는다. 이상한 것을 보내 볼 때 쓴다.
    /// </summary>
    public ILink Connect(LagProfile lag = default, int seed = 0)
    {
        _lags.Enqueue(lag);
        return new LagLink(_listener.Connect(), lag, () => Now, seed);
    }

    public void Run(double seconds)
    {
        const double STEP = 0.001;

        for (double end = Now + seconds; Now < end; Now += STEP)
        {
            foreach (Player player in _players.ToArray())
            {
                player.Update();
            }
        }
    }

    /// <summary>
    /// 게임을 꺼 버린다. 인사 없이 줄만 끊긴다.
    /// </summary>
    public void Quit(Player player)
    {
        _players.Remove(player);
        player.Room.Dispose();
    }

    public void Dispose()
    {
        foreach (Player player in _players.ToArray())
        {
            Quit(player);
        }
    }

    private Player Add(Player player)
    {
        _players.Add(player);
        return player;
    }

    // 방장 쪽에서 받는 것도 똑같이 늦게 한다.
    private sealed class LaggyListener(World world) : ILinkListener
    {
        public bool TryAccept([NotNullWhen(true)] out ILink? link)
        {
            link = world._listener.TryAccept(out ILink? inner) ? new LagLink(inner, world._lags.Dequeue(), () => world.Now, ++world._seed) : null;
            return link != null;
        }

        public void Dispose() => world._listener.Dispose();
    }
}
