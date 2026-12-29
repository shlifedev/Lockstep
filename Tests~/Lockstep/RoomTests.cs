using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class RoomTests
{
    private static readonly LagProfile Good = new(0.02, 0.005);
    private static readonly LagProfile Shaky = new(0.06, 0.04, 0.02);
    private static readonly LagProfile Bad = new(0.18, 0.12, 0.05);

    private World _world = null!;

    [SetUp]
    public void SetUp() => _world = new World();

    [TearDown]
    public void TearDown() => _world.Dispose();

    [Test]
    public void StaysSameOverBadLinksAndDifferentFrameRates()
    {
        Player host = _world.Host(frameRate: 144);
        Player[] players = [host, _world.Join(Good, 60), _world.Join(Shaky, 30), _world.Join(Bad, 90)];
        Start(host);
        _world.Run(120);

        AssertSame(players, atLeastTicks: 110 * World.TICK_RATE);
        Assert.That(players.SelectMany(static player => player.DesyncTicks), Is.Empty);
        Assert.That(players.All(static player => player.Game!.Applied.Select(static item => item.Seat).Distinct().Count() == 4), "네 사람의 입력이 모두 들어가야 한다.");
    }

    [Test]
    public void SlowLinkDelaysOnlyItsOwner()
    {
        Player host = _world.Host();
        Player near = _world.Join(Good);
        Player far = _world.Join(Bad);
        Start(host);
        _world.Run(60);

        TestContext.Out.WriteLine($"입력 지연: 방장 {host.Session!.InputDelay:F3}, 가까운 친구 {near.Session!.InputDelay:F3}, 먼 친구 {far.Session!.InputDelay:F3}");
        Assert.That(host.Session!.InputDelay, Is.LessThan(0.02));
        Assert.That(near.Session!.InputDelay, Is.LessThan(0.13));
        Assert.That(far.Session!.InputDelay, Is.GreaterThan(0.3));
        Assert.That(host.Game!.Tick, Is.GreaterThan(58 * World.TICK_RATE), "먼 친구 때문에 멈추면 안 된다.");
    }

    [Test]
    public void OthersContinueWhenGuestQuits()
    {
        Player host = _world.Host();
        Player stays = _world.Join(Shaky);
        Player quits = _world.Join(Good);
        Start(host);
        _world.Run(10);
        _world.Quit(quits);
        _world.Run(20);

        AssertSame([host, stays], atLeastTicks: 28 * World.TICK_RATE);
        Assert.That(host.Game!.Departures, Has.Count.EqualTo(1));
        Assert.That(stays.Game!.Departures, Is.EqualTo(host.Game.Departures));
        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
        Assert.That(stays.News, Does.Contain(ERoomNews.Left));
    }

    [Test]
    public void OthersContinueWhenHostGoesBackToTown()
    {
        Player host = _world.Host();
        Player[] guests = [_world.Join(Good), _world.Join(Shaky)];
        Start(host);
        _world.Run(10);
        host.GoToTown();
        _world.Run(20);

        AssertSame(guests, atLeastTicks: 28 * World.TICK_RATE);
        Assert.That(guests.All(static guest => guest.Session!.IsShared), "둘이 계속 같이 하고 있어야 한다.");
        Assert.That(guests[0].Game!.Departures.Select(static item => item.Seat), Is.EqualTo(new[] { 0 }));
        Assert.That(guests[0].Game!.Applied.Count(static item => item.Seat == 2), Is.GreaterThan(100), "서로의 입력이 계속 오가야 한다.");
        Assert.That(guests.SelectMany(static guest => guest.News), Does.Not.Contain(ERoomNews.Disconnected));
    }

    [Test]
    public void HostCanStartAnotherRunWhileOthersFinishTheFirst()
    {
        Player host = _world.Host();
        Player[] first = [_world.Join(Good), _world.Join(Shaky)];
        Start(host);
        _world.Run(5);
        host.GoToTown();
        Array.ForEach(first, static guest => guest.CanGo = false);
        Player late = _world.Join(Good);
        _world.Run(1);
        Start(host, seed: 99);
        _world.Run(20);

        AssertSame(first, atLeastTicks: 25 * World.TICK_RATE);
        AssertSame([host, late], atLeastTicks: 18 * World.TICK_RATE);
        Assert.That(first.All(static guest => guest.StartCount == 1 && guest.Session!.IsShared));
        Assert.That(late.Session!.IsShared);
    }

    [Test]
    public void EveryoneContinuesAloneWhenHostQuits()
    {
        Player host = _world.Host();
        Player[] guests = [_world.Join(Good), _world.Join(Bad)];
        Start(host);
        _world.Run(10);
        foreach (Player guest in guests)
        {
            guest.PressesPerSecond = 0;
        }

        _world.Run(2);
        int[] applied = Array.ConvertAll(guests, CountMine);
        var last = new PlaceInput(3, 4, EBuilding.Tower);
        Array.ForEach(guests, guest => guest.Session!.Send(last));
        _world.Run(0.05); // 보내기는 했지만 돌아오기 전이다.
        _world.Quit(host);
        _world.Run(10);

        for (int index = 0; index < guests.Length; index++)
        {
            Player guest = guests[index];
            Assert.That(guest.Session!.IsAlone);
            Assert.That(guest.Game!.Tick, Is.GreaterThan(20 * World.TICK_RATE));
            Assert.That(guest.Game.Departures.Select(static item => item.Seat).Order(), Is.EqualTo(new[] { 0, 1, 2 }.Except([guest.Session.Seat])));
            Assert.That(CountMine(guest), Is.EqualTo(applied[index] + 1), "가던 입력이 사라지거나 두 번 들어가면 안 된다.");
            Assert.That(guest.News, Does.Contain(ERoomNews.Disconnected));
        }

        static int CountMine(Player player) => player.Game!.Applied.Count(item => item.Seat == player.Session!.Seat);
    }

    [Test]
    public void GuestsKeepGoingWhileHostWindowIsStuck()
    {
        Player host = _world.Host();
        Player guest = _world.Join(Good);
        Start(host);
        _world.Run(5);

        // 방장이 틱은 안 돌리고 방만 처리한다. 결과 화면을 보고 있는 것과 같다.
        RelaySession<PlaceInput> session = host.Session!;
        int before = session.Game.Tick;
        host.SkipSteps = true;
        _world.Run(5);
        Assert.That(session.Game.Tick, Is.EqualTo(before));
        Assert.That(guest.Game!.Tick, Is.GreaterThan(9 * World.TICK_RATE));

        host.SkipSteps = false;
        _world.Run(10);
        AssertSame([host, guest], atLeastTicks: 18 * World.TICK_RATE);
        Assert.That(guest.Game.Tick - session.Game.Tick, Is.LessThan(5), "따라잡아야 한다.");
        Assert.That(session.InputDelay, Is.LessThan(0.03), "따라잡은 뒤에는 다시 바로 반영되어야 한다.");
    }

    [Test]
    public void OddOneOutIsDroppedAndDumpNamesTheValue()
    {
        Player host = _world.Host();
        Player fine = _world.Join(Good);
        Player broken = _world.Join(Good);
        Start(host);
        _world.Run(5);
        BreakOnce(broken);
        _world.Run(5);

        Assert.That(broken.Session!.IsAlone);
        Assert.That(broken.News, Does.Contain(ERoomNews.Desynced));
        Assert.That(host.Session!.IsShared && fine.Session!.IsShared);
        AssertSame([host, fine], atLeastTicks: 9 * World.TICK_RATE);

        int tick = host.DesyncTicks.Single();
        Assert.That(new[] { fine, broken }.SelectMany(static player => player.DesyncTicks), Is.EqualTo(new[] { tick, tick }));
        string[] right = Dump(host, tick);
        string[] wrong = Dump(broken, tick);
        string different = right.Zip(wrong).Skip(1).First(static pair => pair.First != pair.Second).First;
        Assert.That(different, Does.StartWith("player[0].gold"));
    }

    [Test]
    public void HostIsDroppedWhenMostDisagreeWithIt()
    {
        Player host = _world.Host();
        Player[] guests = [_world.Join(Good), _world.Join(Shaky)];
        Start(host);
        _world.Run(5);
        BreakOnce(host);
        _world.Run(10);

        Assert.That(host.Session!.IsAlone);
        Assert.That(guests.All(static guest => guest.Session!.IsShared));
        AssertSame(guests, atLeastTicks: 13 * World.TICK_RATE);
    }

    // 마우스를 따라가는 입력은 화면이 잠깐만 멈춰도 한 프레임에 수백 개가 쌓인다.
    [Test]
    public void BurstOfInputsReachesEveryoneInOrder([Values] bool isHostSending, [Values(257, 5_000, 70_000)] int count)
    {
        Player host = _world.Host();
        Player[] players = [host, _world.Join(Good), _world.Join(Shaky)];
        Start(host);
        Array.ForEach(players, static player => player.PressesPerSecond = 0);
        _world.Run(3);
        int sender = isHostSending ? 0 : 1;
        PlaceInput[] sent = Enumerable.Range(0, count).Select(static index => new PlaceInput((byte)(index % 251), (byte)(index % 13), EBuilding.Farm)).ToArray();
        Array.ForEach(sent, input => players[sender].Session!.Send(input));
        _world.Run(5);

        Assert.That(host.Room.Members, Has.Count.EqualTo(3), "아무도 끊기면 안 된다.");
        AssertSame(players, atLeastTicks: 7 * World.TICK_RATE);
        foreach (Player player in players)
        {
            Assert.That(player.Game!.Applied.Where(item => item.Seat == sender).Select(static item => item.Input).SequenceEqual(sent), "하나도 빠지지 않고 누른 순서대로 들어가야 한다.");
        }
    }

    [Test]
    public void PlayerWhoCannotKeepUpIsDropped()
    {
        Player host = _world.Host();
        Player fine = _world.Join(Good);
        Player slow = _world.Join(Good);
        Start(host);
        _world.Run(5);

        // 잠깐 밀린 것은 따라잡으면 된다.
        slow.SkipSteps = true;
        _world.Run(15);
        slow.SkipSteps = false;
        _world.Run(15);
        AssertSame([host, fine, slow], atLeastTicks: 33 * World.TICK_RATE);
        Assert.That(slow.Session!.IsShared);

        slow.SkipSteps = true;
        _world.Run(25);
        Assert.That(slow.Session!.IsAlone);
        Assert.That(slow.News, Does.Contain(ERoomNews.FellBehind));
        Assert.That(host.Session!.IsShared && fine.Session!.IsShared);
        Assert.That(host.Game!.Departures.Select(static item => item.Seat), Is.EqualTo(new[] { 2 }));
        AssertSame([host, fine], atLeastTicks: 57 * World.TICK_RATE);

        // 방에는 남아 있어서 다음 판에 같이 간다.
        slow.SkipSteps = false;
        Start(host, seed: 5);
        _world.Run(5);
        AssertSame([host, fine, slow], atLeastTicks: 3 * World.TICK_RATE);
        Assert.That(slow.Session!.IsShared);
    }

    [Test]
    public void HostWhoCannotKeepUpIsDroppedAndGuestsContinue()
    {
        Player host = _world.Host();
        Player[] guests = [_world.Join(Good), _world.Join(Shaky)];
        Start(host);
        _world.Run(5);
        host.SkipSteps = true;
        _world.Run(30);

        Assert.That(host.News, Does.Contain(ERoomNews.FellBehind));
        Assert.That(guests.All(static guest => guest.Session!.IsShared));
        AssertSame(guests, atLeastTicks: 33 * World.TICK_RATE);
    }

    [Test]
    public void LateChecksumIsStillJudged()
    {
        const int INTERVAL = 10;
        const int CHECKS = 200;

        var relay = new TurnRelay(2, INTERVAL);
        for (int tick = 0; tick < INTERVAL * CHECKS; tick++)
        {
            relay.Take();
        }

        for (int check = 1; check <= CHECKS; check++)
        {
            relay.Report(0, check * INTERVAL, 1);
            Assert.That(relay.TryFindDesync(out _, out _), Is.False, "늦은 사람을 빼고 판정하면 안 된다.");
        }

        Assert.That(relay.GetLag(0), Is.Zero);
        Assert.That(relay.GetLag(1), Is.EqualTo(INTERVAL * (CHECKS - 1)));
        relay.Report(1, INTERVAL, 1);
        relay.Report(1, INTERVAL * 2, 9);
        Assert.That(relay.TryFindDesync(out int found, out int[] odd));
        Assert.That(found, Is.EqualTo(INTERVAL * 2));
        Assert.That(odd, Is.EqualTo(new[] { 1 }));

        // 차례를 건너뛰어 판정을 피할 수 없다. 받지 않으므로 밀린 채로 남는다.
        int lag = relay.GetLag(1);
        relay.Report(1, INTERVAL * 4, 1);
        Assert.That(relay.GetLag(1), Is.EqualTo(lag));
    }

    [Test]
    public void StartsWithoutPlayerWhoLoadsTooLong()
    {
        Player host = _world.Host();
        Player guest = _world.Join(Good);
        Player slow = _world.Join(Good);
        slow.LoadingSeconds = 30;
        Start(host);
        _world.Run(35);

        AssertSame([host, guest], atLeastTicks: 14 * World.TICK_RATE);
        Assert.That(host.Game!.Departures, Is.EqualTo(new[] { (2, 0) }));
        Assert.That(slow.News, Does.Contain(ERoomNews.LeftBehind));
        Assert.That(slow.Session!.IsAlone);
        Assert.That(slow.Game!.Tick, Is.GreaterThan(3 * World.TICK_RATE), "늦은 사람은 혼자 한다.");
    }

    [Test]
    public void GoesWithoutPlayerWhoDeclines()
    {
        Player host = _world.Host();
        Player busy = _world.Join(Good);
        busy.CanGo = false;
        Player guest = _world.Join(Good);
        Start(host);
        _world.Run(5);

        AssertSame([host, guest], atLeastTicks: 3 * World.TICK_RATE);
        Assert.That(busy.StartCount, Is.Zero);
        Assert.That(busy.Room.IsDeparting, Is.False);

        // 다음 판에는 같이 간다.
        busy.CanGo = true;
        Start(host, seed: 5);
        _world.Run(5);
        AssertSame([host, busy, guest], atLeastTicks: 3 * World.TICK_RATE);
    }

    [Test]
    public void RefusesDifferentVersionDeviceAndFullRoom()
    {
        Player host = _world.Host();
        Player oldVersion = _world.Join(Good, version: 6);
        Player oddDevice = _world.Join(Good, probe: 2);
        _world.Run(1);
        Assert.That(oldVersion.News, Is.EqualTo(new[] { ERoomNews.VersionMismatch }));
        Assert.That(oddDevice.News, Is.EqualTo(new[] { ERoomNews.DeviceMismatch }));
        Assert.That(oldVersion.Room.IsOpen, Is.False);

        for (int index = 0; index < 3; index++)
        {
            _world.Join(Good);
        }

        _world.Run(1);
        Player fifth = _world.Join(Good);
        _world.Run(1);
        Assert.That(fifth.News, Is.EqualTo(new[] { ERoomNews.Full }));
        Assert.That(host.Room.Members, Has.Count.EqualTo(4));
    }

    [Test]
    public void NotesAndCardsReachEveryoneElse()
    {
        Player host = _world.Host();
        Player first = _world.Join(Good);
        Player second = _world.Join(Shaky);
        _world.Run(1);
        host.Room.SendNote([1]);
        first.Room.SendNote([2, 2]);
        second.Room.SetCard([77]);
        _world.Run(1);

        Assert.That(host.Notes.Select(static note => note.From), Is.EqualTo(new[] { first.Room.MyId }));
        Assert.That(first.Notes.Select(static note => note.From), Is.EqualTo(new[] { 0 }));
        Assert.That(second.Notes.Select(static note => note.Note.Length).Order(), Is.EqualTo(new[] { 1, 2 }));
        foreach (Player player in new[] { host, first, second })
        {
            Assert.That(player.Room.Members.Single(member => member.Id == second.Room.MyId).Card, Is.EqualTo(new byte[] { 77 }));
            Assert.That(player.News[^1], Is.EqualTo(ERoomNews.CardChanged));
        }
    }

    [Test]
    public void GarbageOnlyCutsWhoSentIt()
    {
        Player host = _world.Host();
        Player guest = _world.Join(Good);
        Start(host);
        ILink[] strangers = [_world.Connect(), _world.Connect(), _world.Connect(), _world.Connect()];
        strangers[0].Send([200, 1, 2]);
        strangers[1].Send([]);
        strangers[2].Send([(byte)EMessage.Hello, 1]);
        _world.Run(6); // 마지막 사람은 인사를 안 하고 버틴다.

        Assert.That(strangers.All(static link => !link.IsOpen));
        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
        AssertSame([host, guest], atLeastTicks: 4 * World.TICK_RATE);
    }

    [Test]
    public void SilentFriendIsCut()
    {
        Player host = _world.Host();
        Player guest = _world.Join(Good);
        Player quiet = _world.Join(Good);
        _world.Run(30);
        Assert.That(host.Room.Members, Has.Count.EqualTo(3), "가만히 있어도 끊기면 안 된다.");

        quiet.IsFrozen = true;
        _world.Run(12);
        Assert.That(host.Room.Members, Has.Count.EqualTo(2));
        Assert.That(guest.News, Does.Contain(ERoomNews.Left));
    }

    [Test]
    public void ReplaysTheSharedRunFromFile()
    {
        Player host = _world.Host();
        Player guest = _world.Join(Shaky);
        Player quits = _world.Join(Good);
        Start(host);
        _world.Run(10);
        _world.Quit(quits);
        _world.Run(10);

        using var file = new MemoryStream();
        guest.Session!.Log.Save(file);
        TestContext.Out.WriteLine($"{guest.Session.Log.EndTick}틱 기록 {file.Length}바이트");
        file.Position = 0;
        TurnLog log = TurnLog.Load(file);
        VillageGame game = Player.Create(log.Start);
        var replay = new ReplaySession<PlaceInput>(game, new PlaceSerializer(), log);
        while (replay.TryStep())
        {
        }

        Assert.That(game.Tick, Is.EqualTo(guest.Game!.Tick));
        Assert.That(game.GetChecksum(), Is.EqualTo(guest.Game.GetChecksum()));
        Assert.That(replay.DivergedTick, Is.Null);
        Assert.That(log.Version, Is.EqualTo(World.VERSION));

        // 규칙이 조금이라도 바뀌면 알아챈다.
        VillageGame changed = Player.Create(log.Start);
        var broken = new ReplaySession<PlaceInput>(changed, new PlaceSerializer(), log);
        for (int tick = 0; broken.TryStep(); tick++)
        {
            if (tick == 100)
            {
                changed.Corrupt(1);
            }
        }

        Assert.That(broken.DivergedTick, Is.EqualTo(120));
    }

    // 들어오고, 나가고, 마을로 가고, 창이 멈추고, 새 판을 부르는 일을 마구 섞는다.
    [Test]
    public void StaysSameThroughRandomEvents([Range(1, 60)] int seed)
    {
        LagProfile[] lags = [default, Good, Shaky, Bad];
        double[] frameRates = [30, 60, 144];
        var random = new Random(seed);
        Player host = _world.Host(frameRates[random.Next(3)]);
        var guests = new List<Player>();
        var runs = new Dictionary<int, List<RelaySession<PlaceInput>>>();
        int run = 0;
        for (int round = 0; round < 40; round++)
        {
            switch (random.Next(8))
            {
                case 0 or 1 when guests.Count < 3:
                    guests.Add(_world.Join(lags[random.Next(4)], frameRates[random.Next(3)]));
                    break;
                case 2 when guests.Count > 0:
                    Player leaver = guests[random.Next(guests.Count)];
                    guests.Remove(leaver);
                    _world.Quit(leaver);
                    break;
                case 3 when guests.Find(static guest => guest.Session != null) is { } tired:
                    tired.GoToTown();
                    break;
                case 4 when host.Session != null:
                    host.GoToTown();
                    break;
                case 5:
                    Player stuck = random.Next(2) == 0 || guests.Count == 0 ? host : guests[random.Next(guests.Count)];
                    stuck.IsFrozen = true;
                    _world.Run(random.NextDouble() * 3);
                    stuck.IsFrozen = false;
                    break;
                case 6 or 7:
                    guests.ForEach(guest => guest.CanGo = guest.Session == null || random.Next(2) == 0);
                    host.Call(++run);
                    break;
            }

            _world.Run(random.NextDouble() * 3);
            foreach (Player player in guests.Append(host))
            {
                if (player.Session is { } session)
                {
                    int id = BitConverter.ToInt32(session.Log.Start, 0);
                    if (!runs.TryGetValue(id, out List<RelaySession<PlaceInput>>? sessions))
                    {
                        runs.Add(id, sessions = new List<RelaySession<PlaceInput>>());
                    }

                    if (!sessions.Contains(session))
                    {
                        sessions.Add(session);
                    }
                }
            }
        }

        _world.Run(5);
        Assert.That(guests.Append(host).SelectMany(static player => player.DesyncTicks), Is.Empty);
        foreach (List<RelaySession<PlaceInput>> sessions in runs.Values)
        {
            RelaySession<PlaceInput>[] shared = sessions.FindAll(static session => session.IsShared).ToArray();
            int count = shared.Length == 0 ? 0 : shared.Min(static session => session.Log.Checksums.Count);
            Assert.That(shared.All(session => session.Log.Checksums.Take(count).SequenceEqual(shared[0].Log.Checksums.Take(count))));
            Assert.That(shared.Length == 0 || shared.Max(static session => session.Game.Tick) - shared.Min(static session => session.Game.Tick) < 2 * World.TICK_RATE, "한 사람만 멈춰 있으면 안 된다.");

            // 기록만으로 똑같은 판이 나온다. 혼자 이어 간 판도 마찬가지다.
            foreach (RelaySession<PlaceInput> session in sessions)
            {
                var replay = new ReplaySession<PlaceInput>(Player.Create(session.Log.Start), new PlaceSerializer(), session.Log);
                while (replay.TryStep())
                {
                }

                Assert.That(replay.Game.GetChecksum(), Is.EqualTo(session.Game.GetChecksum()));
            }
        }
    }

    [Test]
    public void SoloRunIsRecordedToo()
    {
        byte[] start = [1, 0, 0, 0, 1];
        var solo = new SoloSession<PlaceInput>(Player.Create(start), new PlaceSerializer(), World.VERSION, start);
        for (int tick = 0; tick < 300; tick++)
        {
            if (tick % 40 == 0)
            {
                solo.Send(new PlaceInput((byte)(tick / 40), 1, EBuilding.Farm));
            }

            Assert.That(solo.TryStep());
        }

        var replay = new ReplaySession<PlaceInput>(Player.Create(start), new PlaceSerializer(), solo.Log);
        while (replay.TryStep())
        {
        }

        Assert.That(((VillageGame)solo.Game).Built[0], Is.GreaterThan(3));
        Assert.That(replay.Game.GetChecksum(), Is.EqualTo(solo.Game.GetChecksum()));
    }

    [Test]
    public void BrokenLogIsRejected()
    {
        var solo = new SoloSession<PlaceInput>(new VillageGame(1, 1), new PlaceSerializer(), 1, [1, 2, 3]);
        solo.Send(new PlaceInput(1, 1, EBuilding.Farm));
        solo.TryStep();
        using var file = new MemoryStream();
        solo.Log.Save(file);
        byte[] bytes = file.ToArray();

        for (int length = 0; length < bytes.Length; length++)
        {
            Assert.Throws<BadMessageException>(() => TurnLog.Load(new MemoryStream(bytes, 0, length)));
        }
    }

    [Test]
    public void LogWithWrongTicksIsRejected()
    {
        byte[] start = [1, 0, 0, 0, 1];
        var solo = new SoloSession<PlaceInput>(Player.Create(start), new PlaceSerializer(), 1, start);
        for (int tick = 0; tick < 90; tick++)
        {
            if (tick is 10 or 20)
            {
                solo.Send(new PlaceInput(1, 1, EBuilding.Farm));
            }

            solo.TryStep();
        }

        using var file = new MemoryStream();
        solo.Log.Save(file);
        byte[] bytes = file.ToArray();

        // 앞에서부터 표식 4, 형식 1, 버전 8, 자리 1, 시작 정보 4+5, 끝 틱 4, 묶음 수 4다. 묶음 하나는 틱 4, 개수 2, 자리 1, 길이 2, 입력 3이다.
        const int END = 23;
        const int TURN_COUNT = END + 4;
        const int FIRST_TURN = TURN_COUNT + 4;
        const int CHECK_COUNT = FIRST_TURN + (12 * 2);
        const int FIRST_CHECK = CHECK_COUNT + 4;
        Assert.That(TurnLog.Load(new MemoryStream(bytes)).EndTick, Is.EqualTo(90));
        Assert.That(new[] { END, TURN_COUNT, FIRST_TURN, CHECK_COUNT, FIRST_CHECK }.Select(at => BitConverter.ToInt32(bytes, at)), Is.EqualTo(new[] { 90, 2, 10, 3, 30 }));

        (int At, int Value)[] wrongs = [(END, -5), (END, 15), (TURN_COUNT, -1), (FIRST_TURN, -1), (FIRST_TURN, 20), (FIRST_TURN, 90), (CHECK_COUNT, -1), (FIRST_CHECK, 0), (FIRST_CHECK, 60), (FIRST_CHECK, 91)];
        foreach ((int at, int value) in wrongs)
        {
            byte[] broken = (byte[])bytes.Clone();
            BitConverter.GetBytes(value).CopyTo(broken, at);
            Assert.Throws<BadMessageException>(() => TurnLog.Load(new MemoryStream(broken)), $"{at}번째 바이트를 {value}로 바꿨다.");
        }
    }

    [Test, CancelAfter(20_000)]
    public void WorksOverRealSockets(CancellationToken cancellation)
    {
        var listener = new TcpLinkListener(IPAddress.Loopback, 0);
        using var host = new HostRoom(new RoomOptions(1, static _ => []), listener, []);
        using var guest = new GuestRoom(new RoomOptions(1, static _ => []), TcpLink.ConnectAsync(IPAddress.Loopback, listener.Port).GetAwaiter().GetResult(), []);
        var sessions = new Dictionary<Room, RelaySession<PlaceInput>>();
        byte[] seed = [3, 0, 0, 0, 2, .. new byte[200_000]]; // 한 번에 안 들어가는 크기도 와야 한다.
        foreach (Room room in new Room[] { host, guest })
        {
            room.Started += start => sessions[room] = room.Attach(start, Player.Create(start.Data), new PlaceSerializer());
        }

        Until(() => guest.Members.Count == 2);
        host.Call([], _ => seed);
        Until(() => sessions.Count == 2);
        for (int index = 0; index < 5; index++)
        {
            sessions[guest].Send(new PlaceInput((byte)index, 2, EBuilding.Farm));
        }

        Until(() => sessions[guest].Game.Tick >= 120);
        Until(() => sessions[host].Log.Checksums.Count >= 4 && sessions[guest].Log.Checksums.Count >= 4);
        Assert.That(sessions[guest].Log.Checksums.Take(4), Is.EqualTo(sessions[host].Log.Checksums.Take(4)));
        Assert.That(((VillageGame)sessions[host].Game).Applied, Has.Count.EqualTo(5));

        void Until(Func<bool> isDone)
        {
            while (!isDone())
            {
                cancellation.ThrowIfCancellationRequested();
                host.Poll();
                guest.Poll();
                foreach (RelaySession<PlaceInput> session in sessions.Values)
                {
                    session.TryStep();
                }

                Thread.Sleep(1);
            }
        }
    }

    private void Start(Player host, int seed = 42)
    {
        _world.Run(1);
        host.Call(seed);
    }

    private static void BreakOnce(Player player)
    {
        bool isBroken = false;
        player.BeforeStep = game =>
        {
            if (!isBroken)
            {
                isBroken = true;
                game.Corrupt(0);
            }
        };
    }

    private static string[] Dump(Player player, int tick)
    {
        using var writer = new StringWriter();
        Assert.That(player.Game!.Log.TryWrite(tick, writer), "그 틱의 값이 남아 있어야 한다.");
        return writer.ToString().Split('\n');
    }

    // 같은 틱의 체크섬이 모두 같은지 본다. 서로 도착한 틱은 몇 틱씩 다르다.
    private static void AssertSame(IReadOnlyList<Player> players, int atLeastTicks)
    {
        foreach (Player player in players)
        {
            Assert.That(player.Game!.Tick, Is.GreaterThanOrEqualTo(atLeastTicks));
        }

        int count = players.Min(static player => player.Session!.Log.Checksums.Count);
        Assert.That(count, Is.GreaterThanOrEqualTo(atLeastTicks / RoomOptions.DEFAULT_CHECK_INTERVAL));
        foreach (Player player in players.Skip(1))
        {
            Assert.That(player.Session!.Log.Checksums.Take(count), Is.EqualTo(players[0].Session!.Log.Checksums.Take(count)));
        }
    }
}
