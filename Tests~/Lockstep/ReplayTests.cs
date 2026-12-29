using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class ReplayTests
{
    private static SoloSession<PlaceInput> Record(int interval, int ticks)
    {
        var solo = new SoloSession<PlaceInput>(new VillageGame(1, 1), new PlaceSerializer(), 7, [1, 0, 0, 0, 1], checkInterval: interval);
        for (int index = 0; index < ticks; index++)
        {
            solo.TryStep();
        }

        return solo;
    }

    private static TurnLog ReadBack(TurnLog log)
    {
        using var file = new MemoryStream();
        log.Save(file);
        file.Position = 0;
        return TurnLog.Load(file);
    }

    [TestCase(7, 30)]
    [TestCase(10, 30)]
    [TestCase(30, 7)]
    [TestCase(30, 30)]
    public void ReplaysEveryRecordedCheckEvenWithADifferentInterval(int recorded, int local)
    {
        TurnLog log = ReadBack(Record(recorded, 210).Log);
        VillageGame game = Player.Create(log.Start);
        var replay = new ReplaySession<PlaceInput>(game, new PlaceSerializer(), log, local);
        while (replay.TryStep())
        {
            if (game.Tick == recorded)
            {
                game.Corrupt(0);
            }
        }

        Assert.That(replay.DivergedTick, Is.EqualTo(2 * recorded));
        Assert.That(replay.LastComparedTick, Is.EqualTo(210), "첫 차이를 기록한 뒤에도 끝까지 검사한다.");
        Assert.That(replay.Log.Checksums.Select(check => check.Tick),
            Is.EqualTo(Enumerable.Range(1, 210).Where(tick => tick % local == 0 || tick % recorded == 0)));
    }

    [Test]
    public void StartIsASnapshotEvenWhenTheGameReusesBuffers()
    {
        byte[] start = [1, 0, 0, 0, 1];
        var solo = new SoloSession<PlaceInput>(Player.Create(start), new PlaceSerializer(), 7, start);
        start[0] = 9;
        Assert.That(solo.Log.Start[0], Is.EqualTo(1));
        solo.Log.Start[0] = 8;
        TurnLog copy = ReadBack(solo.Log);
        var replay = new ReplaySession<PlaceInput>(Player.Create(copy.Start), new PlaceSerializer(), copy);
        copy.Start[0] = 7;
        Assert.That(copy.Start[0], Is.EqualTo(1));
        Assert.That(replay.Log.Start[0], Is.EqualTo(1));
    }

    [Test]
    public void CannotStartReplayWithAnAlreadyAdvancedGame()
    {
        var solo = Record(3, 7);
        Assert.Throws<ArgumentException>(() => new ReplaySession<PlaceInput>(solo.Game, new PlaceSerializer(), solo.Log));
    }

    [TestCase(1)]
    [TestCase(7)]
    [TestCase(30)]
    [TestCase(31)]
    [TestCase(91)]
    public void SaveReplayAddsTheLastCheckOnlyToTheFile(int ticks)
    {
        var solo = Record(30, ticks);
        using var file = new MemoryStream();
        solo.SaveReplay(file);
        file.Position = 0;
        TurnLog saved = TurnLog.Load(file);
        Assert.That(saved.EndTick, Is.EqualTo(ticks));
        Assert.That(saved.Checksums, Has.Count.EqualTo((ticks + 29) / 30));
        Assert.That(saved.Checksums[^1].Tick, Is.EqualTo(ticks));
        Assert.That(solo.Log.Checksums, Has.Count.EqualTo(ticks / 30));
        using var another = new MemoryStream();
        solo.SaveReplay(another);
        Assert.That(another.ToArray(), Is.EqualTo(file.ToArray()));

        foreach (bool corrupt in new[] { false, true })
        {
            VillageGame game = Player.Create(saved.Start);
            var replay = new ReplaySession<PlaceInput>(game, new PlaceSerializer(), saved);
            while (game.Tick < ticks)
            {
                if (corrupt && game.Tick == ticks - 1)
                {
                    game.Corrupt(0);
                }

                Assert.That(replay.TryStep());
            }

            Assert.That(replay.TryStep(), Is.False);
            Assert.That(replay.LastComparedTick, Is.EqualTo(ticks));
            Assert.That(replay.DivergedTick, Is.EqualTo(corrupt ? (int?)ticks : null));
        }

        solo.TryStep();
        Assert.That(solo.Log.EndTick, Is.EqualTo(ticks + 1));
        Assert.That(saved.EndTick, Is.EqualTo(ticks));
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(29)]
    public void NoChecksInOldFileDoesNotImplyVerification(int ticks)
    {
        TurnLog old = ReadBack(Record(30, ticks).Log);
        var replay = new ReplaySession<PlaceInput>(Player.Create(old.Start), new PlaceSerializer(), old, checkInterval: 1);
        while (replay.TryStep())
        {
        }

        Assert.That(replay.Log.Checksums, Has.Count.EqualTo(ticks));
        Assert.That(replay.LastComparedTick, Is.Null);
        Assert.That(replay.DivergedTick, Is.Null);
    }

    [Test]
    public void SavingBeforeTheFirstTickDoesNotInventAnInvalidTickZeroCheck()
    {
        var solo = Record(30, 0);
        using var file = new MemoryStream();
        solo.SaveReplay(file);
        file.Position = 0;
        Assert.That(TurnLog.Load(file).Checksums, Is.Empty);
    }

    [Test]
    public void RejectsInvalidRecordingBoundaries()
    {
        foreach (int seat in new[] { -1, 256 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SoloSession<PlaceInput>(new VillageGame(1, 1), new PlaceSerializer(), 1, [], seat));
        }

        Assert.Throws<ArgumentException>(() => new SoloSession<PlaceInput>(new VillageGame(1, 1), new PlaceSerializer(), 1, new byte[Message.MAX_BYTES + 1]));
        var solo = Record(1, 2);
        solo.Game.Step();
        Assert.Throws<InvalidOperationException>(() => solo.SaveReplay(Stream.Null));
        Assert.Throws<InvalidOperationException>(() => solo.TryStep());
        Assert.That(solo.Log.EndTick, Is.EqualTo(2));
    }

    [Test]
    public void ARejoiningGuestGetsTheOriginalStartEvenIfTheHostReusedItsBuffer()
    {
        using var world = new World();
        Player host = world.Host();
        Guid key = Guid.NewGuid();
        Player guest = world.JoinToStay(key);
        world.Run(1);
        byte[] start = [42, 0, 0, 0, 2];
        ((HostRoom)host.Room).Call([], _ => start);
        world.Run(2);
        world.Crash(guest);
        start[0] = 88;
        world.Run(1);
        Player back = world.JoinToStay(key);
        world.Run(3);

        Assert.That(back.Session!.Log.Start, Is.EqualTo(host.Session!.Log.Start));
        Assert.That(back.News, Does.Contain(ERoomNews.Rejoined));
        Assert.That(back.DesyncTicks, Is.Empty);
    }

    [Test]
    public void RunStartKeepsItsBytesUntilAttach()
    {
        var start = new RunStart(1, 0, [0], [1, 0, 0, 0, 1]);
        start.Data[0] = 2;
        Assert.That(start.Data[0], Is.EqualTo(1));
    }

    [Test]
    public void TooManyLocalInputsCannotWrapTheCountInTheFile()
    {
        var solo = Record(30, 1);
        for (int i = 0; i <= ushort.MaxValue; i++)
        {
            solo.Send(default);
        }

        Assert.Throws<InvalidOperationException>(() => solo.TryStep());
        Assert.That(solo.Log.EndTick, Is.EqualTo(1));
        Assert.That(((VillageGame)solo.Game).Applied, Is.Empty);
    }

    [Test]
    public void LastPossibleTickCannotWrapAroundToAnEarlierCheck()
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write(0x474F4C54); // TLOG
        writer.Write((byte)1);
        writer.Write(7UL);
        writer.Write((byte)0);
        writer.Write(0);
        writer.Write(int.MaxValue);
        writer.Write(0);
        writer.Write(2);
        writer.Write(int.MaxValue);
        writer.Write(1UL);
        writer.Write(1);
        writer.Write(2UL);
        file.Position = 0;
        Assert.Throws<BadMessageException>(() => TurnLog.Load(file));
    }
}
