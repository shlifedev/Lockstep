using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

/// <summary>
/// 줄이 끊긴 사람이 하던 판으로 돌아오는 것을 본다.
/// </summary>
public sealed class RejoinTests
{
    private static readonly LagProfile Good = new(0.02, 0.005);
    private static readonly LagProfile Shaky = new(0.06, 0.04, 0.02);

    private World _world = null!;

    [SetUp]
    public void SetUp() => _world = new World();

    [TearDown]
    public void TearDown() => _world.Dispose();

    [Test]
    public void CutGuestCatchesUpAndTakesControlBack()
    {
        Player host = _world.Host();
        Player other = _world.Join(Shaky);
        Player cut = _world.JoinToStay(Guid.NewGuid(), Good, relinks: false);
        Func<ILink> relink = () => _world.Connect(Good);
        Start(host);
        _world.Run(10);
        int id = cut.Room.MyId;
        VillageGame game = cut.Game!;

        _world.Cut(cut);
        _world.Run(8);
        Assert.That(((GuestRoom)cut.Room).IsLost && cut.Session!.IsAway && cut.Session.IsShared);
        Assert.That(cut.News, Does.Contain(ERoomNews.Lost).And.Not.Contain(ERoomNews.Disconnected));
        Assert.That(game.Tick, Is.LessThan(11 * World.TICK_RATE), "혼자 앞서가면 안 된다.");
        Assert.That(host.Room.Members, Has.Count.EqualTo(3), "돌아올 자리가 있으면 명단에 남는다.");
        Assert.That(host.Game!.Departures.Select(static item => item.Seat), Is.EqualTo(new[] { 2 }));

        cut.Relink = relink;
        _world.Run(5);
        Assert.That(cut.Game, Is.SameAs(game), "하던 판을 이어 가야 한다.");
        Assert.That(cut.Room.MyId, Is.EqualTo(id));
        Assert.That(cut.News, Does.Contain(ERoomNews.Rejoined));
        Assert.That(cut.Session!.IsAway, Is.False);
        Assert.That(host.Game.Returns.Select(static item => item.Seat), Is.EqualTo(new[] { 2 }));
        Assert.That(host.Game.Tick - game.Tick, Is.LessThan(World.TICK_RATE / 4));
        int applied = host.Game.Applied.Count(static item => item.Seat == 2);
        _world.Run(5);
        Assert.That(host.Game.Applied.Count(static item => item.Seat == 2), Is.GreaterThan(applied + 10), "돌아온 뒤에 누른 것이 들어가야 한다.");
        AssertSame(host, other, cut);
    }

    // 와이파이가 바뀌면 방장은 줄이 끊긴 것을 한참 뒤에 안다.
    [Test]
    public void ReturnsBeforeHostNoticesTheCut()
    {
        Player host = _world.Host();
        Guid key = Guid.NewGuid();
        Player guest = _world.JoinToStay(key, Good);
        Start(host);
        _world.Run(5);
        guest.IsFrozen = true;
        Player again = _world.JoinToStay(key, Good);
        _world.Run(5);

        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
        Assert.That(again.Room.MyId, Is.EqualTo(guest.Room.MyId));
        Assert.That(again.News, Does.Contain(ERoomNews.Rejoined));
        AssertSame(host, again);
    }

    [Test]
    public void FrozenGuestReturns([Values(12, 60, 600)] int seconds)
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), Good);
        Start(host);
        _world.Run(5);
        guest.IsFrozen = true;
        _world.Run(seconds);
        guest.IsFrozen = false;
        _world.Run(5);

        Assert.That(guest.News, Does.Contain(ERoomNews.Rejoined));
        AssertSame(host, guest);
        Assert.That(host.Game!.Tick, Is.GreaterThan((seconds + 9) * World.TICK_RATE));
    }

    [Test]
    public void EveryoneReturnsWhenFrozenHostWakesUp()
    {
        Player host = _world.Host();
        Player[] guests = [_world.JoinToStay(Guid.NewGuid(), Good), _world.JoinToStay(Guid.NewGuid(), Shaky)];
        Start(host);
        _world.Run(5);
        host.IsFrozen = true;
        _world.Run(45);
        Assert.That(guests.All(static guest => guest.Session!.IsAway), "방장을 기다려야 한다.");
        host.IsFrozen = false;
        _world.Run(5);

        Assert.That(guests.All(static guest => guest.News.Contains(ERoomNews.Rejoined)));
        AssertSame(host, guests[0], guests[1]);
        Assert.That(host.Game!.Tick, Is.LessThan(12 * World.TICK_RATE), "멈춘 동안의 틱을 만들면 안 된다.");
    }

    [Test]
    public void RestartedGameReturnsFromTheStart()
    {
        Player host = _world.Host();
        Player other = _world.Join(Good);
        Guid key = Guid.NewGuid();
        Player crashed = _world.JoinToStay(key, Good);
        Start(host);
        _world.Run(120);
        _world.Crash(crashed);
        _world.Run(20);
        Player again = _world.JoinToStay(key, Good);
        _world.Run(5);

        Assert.That(again.Room.MyId, Is.EqualTo(crashed.Room.MyId));
        Assert.That(again.StartCount, Is.EqualTo(1));
        Assert.That(again.News, Does.Contain(ERoomNews.Rejoined));
        AssertSame(host, other, again);
        Assert.That(again.Game!.Applied, Is.EqualTo(host.Game!.Applied.Take(again.Game.Applied.Count)));
    }

    // 불러오는 사이에 끊겨도 된다. 다시 이어졌을 때 아직 불러오는 중일 수도 있다.
    [Test]
    public void CutWhileLoadingStillReturns([Values(0.1, 3)] double loadingSeconds)
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), Good);
        guest.LoadingSeconds = loadingSeconds;
        Start(host);
        for (int step = 0; step < 200 && guest.StartCount == 0; step++)
        {
            _world.Run(0.01);
        }

        _world.Cut(guest);
        _world.Run(10);
        Assert.That(guest.News, Does.Contain(ERoomNews.Rejoined));
        AssertSame(host, guest);
    }

    [Test]
    public void RunWaitsWhenEveryoneIsCut()
    {
        Player host = _world.Host();
        Player[] guests = [_world.JoinToStay(Guid.NewGuid(), Good), _world.JoinToStay(Guid.NewGuid(), Good)];
        Start(host);
        _world.Run(5);
        host.GoToTown();
        _world.Run(5);
        Func<ILink> relink = guests[0].Relink!;
        Array.ForEach(guests, guest =>
        {
            guest.Relink = null;
            _world.Cut(guest);
        });
        _world.Run(20);
        Array.ForEach(guests, guest => guest.Relink = () => _world.Connect(Good));
        _world.Run(5);

        Assert.That(guests.All(static guest => guest.News.Contains(ERoomNews.Rejoined)));
        AssertSame(guests);
        Assert.That(guests[0].Game!.Tick, Is.LessThan(17 * World.TICK_RATE), "아무도 없는 동안에는 멈춰 있어야 한다.");
    }

    [Test]
    public void DesertedRunIsForgottenAfterAWhile()
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), Good, relinks: false);
        Start(host);
        _world.Run(5);
        _world.Cut(guest);
        host.GoToTown();
        _world.Run(50);
        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
        _world.Run(15);
        Assert.That(host.Room.Members, Has.Count.EqualTo(1));

        // 뒤늦게 이어도 방에는 들어간다. 하던 판은 혼자 이어 간다.
        int tick = guest.Game!.Tick;
        guest.Relink = () => _world.Connect(Good);
        _world.Run(5);
        Assert.That(guest.News, Does.Contain(ERoomNews.RunOver).And.Not.Contain(ERoomNews.Disconnected));
        Assert.That(guest.Session!.IsAlone);
        Assert.That(guest.Game.Tick, Is.GreaterThan(tick + World.TICK_RATE));
        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
    }

    [Test]
    public void ClosedRoomEndsAtOnce()
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), Good);
        Start(host);
        _world.Run(5);
        _world.Quit(host);
        _world.Run(1);

        Assert.That(guest.News, Does.Contain(ERoomNews.Disconnected).And.Not.Contain(ERoomNews.Lost));
        Assert.That(guest.Session!.IsAlone);
    }

    // 기다리다 포기한 판도 기록만으로 똑같이 다시 나온다.
    [Test]
    public void GivingUpContinuesAlone([Values] bool isHalfway)
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), new LagProfile(0.3), relinks: false);
        Start(host);
        _world.Run(5);
        _world.Cut(guest);
        _world.Run(5);
        if (isHalfway)
        {
            // 끊긴 사이의 틱은 받았지만 조작을 돌려받기 전에 또 끊긴다.
            ILink? link = null;
            guest.Relink = () => link = _world.Connect(new LagProfile(0.3));
            for (int step = 0; step < 300 && !guest.Game!.Departures.Any(item => item.Seat == guest.Session!.Seat); step++)
            {
                _world.Run(0.01);
            }

            guest.Relink = null;
            link!.Dispose();
            _world.Run(1);
        }

        Assert.That(guest.Session!.IsAway);
        ((GuestRoom)guest.Room).GiveUp();
        _world.Run(5);

        Assert.That(guest.Session.IsAlone && !guest.Session.IsAway);
        Assert.That(guest.News, Does.Contain(ERoomNews.Disconnected));
        Assert.That(guest.Game!.Returns, Has.Count.EqualTo(1), "내 캐릭터는 다시 내가 조작한다.");
        Assert.That(guest.Game.Departures.Select(static item => item.Seat).Order(), Is.EqualTo(new[] { 0, 1 }));
        AssertReplays(guest.Session);
    }

    [Test]
    public void LeavingTheRunWhileLostEndsTheRoom()
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), Good, relinks: false);
        Start(host);
        _world.Run(5);
        _world.Cut(guest);
        _world.Run(2);
        guest.GoToTown();
        _world.Run(1);

        Assert.That(guest.Room.IsOpen, Is.False);
        Assert.That(guest.News, Does.Contain(ERoomNews.Disconnected));
        Assert.That(host.Session!.IsShared);
    }

    // 스스로 나간 사람은 돌아오지 않는다.
    [Test]
    public void QuitterIsNotCalledBack()
    {
        Player host = _world.Host();
        Guid key = Guid.NewGuid();
        Player guest = _world.JoinToStay(key, Good);
        Start(host);
        _world.Run(5);
        guest.GoToTown();
        _world.Run(1);
        _world.Crash(guest);
        _world.Run(1);
        Player again = _world.JoinToStay(key, Good);
        _world.Run(2);
        Assert.That(again.StartCount, Is.Zero);
        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
    }

    // 한 메시지에 다 안 들어가는 기록도 나눠서 온다. 같은 자리로 여러 번 돌아온다.
    [Test]
    public void LongHistoryArrivesInPieces()
    {
        Player host = _world.Host();
        Guid key = Guid.NewGuid();
        Player guest = _world.JoinToStay(key, Good);
        Start(host);
        host.PressesPerSecond = 0;
        _world.Run(2);
        for (int index = 0; index < 60_000; index++)
        {
            host.Session!.Send(new PlaceInput((byte)(index % 251), 1, EBuilding.Farm));
        }

        _world.Run(5);
        for (int round = 0; round < 3; round++)
        {
            _world.Crash(guest);
            _world.Run(1);
            guest = _world.JoinToStay(key, Good);
            _world.Run(4);
            Assert.That(guest.News, Does.Contain(ERoomNews.Rejoined));
        }

        AssertSame(host, guest);
        Assert.That(host.Game!.Returns, Has.Count.EqualTo(3));
        Assert.That(guest.Game!.Applied.Count(static item => item.Seat == 0), Is.EqualTo(60_000));
    }

    // 돌아온 사람의 계산이 틀리면 여전히 잡아낸다.
    [Test]
    public void ReturnedPlayerIsStillChecked()
    {
        Player host = _world.Host();
        Player guest = _world.JoinToStay(Guid.NewGuid(), Good);
        Start(host);
        _world.Run(5);
        _world.Cut(guest);
        _world.Run(5);
        Assert.That(guest.Session!.IsShared && !guest.Session.IsAway);
        guest.Game!.Corrupt(0);
        _world.Run(3);

        Assert.That(guest.News, Does.Contain(ERoomNews.Desynced));
        Assert.That(host.Session!.IsShared);
    }

    // 끊기고, 튕기고, 멈추고, 나가는 일을 마구 섞는다.
    [Test]
    public void StaysSameThroughRandomCuts([Range(1, 60)] int seed)
    {
        LagProfile[] lags = [default, Good, Shaky];
        var random = new Random(seed);
        Player host = _world.Host();
        var keys = Enumerable.Range(0, 3).Select(static _ => Guid.NewGuid()).ToArray();
        var guests = keys.Select(key => _world.JoinToStay(key, lags[random.Next(3)])).ToList();
        Start(host, seed);
        _world.Run(3);
        for (int round = 0; round < 25; round++)
        {
            int index = random.Next(3);
            switch (random.Next(6))
            {
                case 0 or 1:
                    _world.Cut(guests[index]);
                    break;
                case 2:
                    _world.Crash(guests[index]);
                    _world.Run(random.NextDouble() * 4);
                    guests[index] = _world.JoinToStay(keys[index], lags[random.Next(3)]);
                    break;
                case 3 or 4:
                    Player stuck = random.Next(3) == 0 ? host : guests[index];
                    stuck.IsFrozen = true;
                    _world.Run(random.NextDouble() * 20);
                    stuck.IsFrozen = false;
                    break;
                case 5 when host.Session != null && random.Next(4) == 0:
                    host.GoToTown();
                    break;
            }

            _world.Run(random.NextDouble() * 4);

            // 다시 켠 게임이 시작을 받기도 전에 또 끊겼다. 돌아갈 판을 아직 모르므로 처음부터 다시 들어간다.
            for (int guest = 0; guest < guests.Count; guest++)
            {
                if (!guests[guest].Room.IsOpen && guests[guest].StartCount == 0)
                {
                    guests[guest] = _world.JoinToStay(keys[guest], Good);
                }
            }
        }

        _world.Run(15);
        Assert.That(guests.Append(host).SelectMany(static player => player.DesyncTicks), Is.Empty);
        Assert.That(guests.All(static guest => guest.Session is { IsShared: true, IsAway: false }), "모두 돌아와 있어야 한다.");
        AssertSame(host.Session == null ? guests.ToArray() : guests.Append(host).ToArray());
        guests.ForEach(static guest => AssertReplays(guest.Session!));
    }

    private void Start(Player host, int seed = 42)
    {
        _world.Run(1);
        host.Call(seed);
    }

    private static void AssertReplays(RelaySession<PlaceInput> session)
    {
        var replay = new ReplaySession<PlaceInput>(Player.Create(session.Log.Start), new PlaceSerializer(), session.Log);
        while (replay.TryStep())
        {
        }

        Assert.That(replay.DivergedTick, Is.Null);
        Assert.That(replay.Game.GetChecksum(), Is.EqualTo(session.Game.GetChecksum()));
    }

    // 끝까지 같은 판이었고, 지금도 같은 곳을 돌고 있다.
    private static void AssertSame(params Player[] players)
    {
        int count = players.Min(static player => player.Session!.Log.Checksums.Count);
        Assert.That(count, Is.GreaterThan(5));
        foreach (Player player in players)
        {
            Assert.That(player.Session!.IsShared && !player.Session.IsAway);
            Assert.That(player.Session.Log.Checksums.Take(count), Is.EqualTo(players[0].Session!.Log.Checksums.Take(count)));
        }

        Assert.That(players.Max(static player => player.Game!.Tick) - players.Min(static player => player.Game!.Tick), Is.LessThan(World.TICK_RATE));
    }
}
