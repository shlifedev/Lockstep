using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class VillageReplayTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Replay");

    [Test]
    public void EveryTickMatchesTheRecordedRun()
    {
        using var file = File.OpenRead(Path.Combine(Folder, "village.tlog"));
        TurnLog log = TurnLog.Load(file);
        Assert.That(log.Checksums.Select(pair => pair.Tick), Is.EqualTo(Enumerable.Range(1, VillageReplay.TICKS)));
        file.Position = 0;
        Assert.That(VillageReplay.Verify(file), Is.EqualTo(File.ReadAllText(Path.Combine(Folder, "expected.txt")).Trim()));
    }

    [TestCase(1)]
    [TestCase(124)]
    [TestCase(221)]
    [TestCase(VillageReplay.TICKS)]
    public void FindsTheFirstChangedTick(int tick)
    {
        using var file = File.OpenRead(Path.Combine(Folder, "village.tlog"));
        TurnLog log = TurnLog.Load(file);
        var game = VillageGame.Create(log.Start);
        var replay = new ReplaySession<PlaceInput>(game, new PlaceSerializer(), log, checkInterval: 1);
        while (game.Tick < tick - 1)
        {
            Assert.That(replay.TryStep());
        }

        Assert.That(replay.DivergedTick, Is.Null);
        game.Corrupt(0);
        Assert.That(replay.TryStep());
        Assert.That(replay.DivergedTick, Is.EqualTo(tick));
    }

    [Test]
    public void AReplayWithoutReferenceChecksCannotPass()
    {
        using var file = File.OpenRead(Path.Combine(Folder, "village.tlog"));
        TurnLog log = TurnLog.Load(file);
        var empty = new TurnLog(log.Version, log.Start, log.Seat);
        foreach (var turn in log.Turns)
        {
            empty.Add(turn.Tick, turn.Items);
        }

        empty.Add(log.EndTick - 1, []);
        using var uncheckedLog = new MemoryStream();
        empty.Save(uncheckedLog);
        uncheckedLog.Position = 0;
        Assert.Throws<InvalidDataException>(() => VillageReplay.Verify(uncheckedLog));
    }

    [Test]
    public void HiddenStateAndCellCoordinatesAreTraceable()
    {
        var game = new VillageGame(701, 3);
        ulong before = game.GetChecksum();
        game.Leave(1);
        Assert.That(game.GetChecksum(), Is.Not.EqualTo(before));
        game.Step();
        game.GetChecksum();
        using var state = new StringWriter();
        Assert.That(game.Log.TryWrite(1, state));
        Assert.That(state.ToString(), Does.Contain("player[1].away = 1").And.Contain("villager[0].angle = ").And.Contain("cell[143].building = -1"));
    }
}
