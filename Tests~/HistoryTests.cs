using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class HistoryTests
{
    private sealed class Counter : ILockstepGame<byte>
    {
        public int Tick { get; private set; }
        public int Applied { get; private set; }
        public int Left { get; private set; } = -1;
        public int Returned { get; private set; } = -1;
        public void Apply(int seat, in byte input) => Applied += input;
        public void Leave(int seat) => Left = Tick;
        public void Return(int seat) => Returned = Tick;
        public void Step() => Tick++;
        public ulong GetChecksum() => (ulong)Applied;
    }

    private sealed class Serializer : IInputSerializer<byte>
    {
        public void Write(BinaryWriter writer, in byte input) => writer.Write(input);
        public byte Read(BinaryReader reader) => reader.ReadByte();
    }

    private static RelaySession<byte> Join(Room room, RoomOptions options, Counter game) =>
        new(room, new RunStart(1, 0, [1, 2], []) { IsRejoin = true }, options, game, new Serializer());

    [Test]
    public void OneHourOfMissingTicksStaysSparseAndStepsEveryTick()
    {
        const int END = 3600 * 60;
        var options = new RoomOptions(1, _ => []) { Clock = () => 0 };
        using var listener = new MemoryListener();
        using var room = new GuestRoom(options, listener.Connect(), []);
        var game = new Counter();
        var session = Join(room, options, game);
        IRelaySession incoming = session;
        (int Tick, TurnItem[] Items)[] changes =
        [
            (10, [new TurnItem(1, [3])]),
            (70_000, [new TurnItem(0, null)]),
            (150_001, [new TurnItem(1, [1])]),
            (END - 1, [new TurnItem(1, [8])])
        ];

        long start = GC.GetAllocatedBytesForCurrentThread();
        incoming.ReceiveHistory(END, END, changes);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        TestContext.Out.WriteLine($"기록을 큐에 넣을 때 {bytes:N0} B");
        Assert.That(bytes, Is.LessThan(64 * 1024), "빈 틱마다 큐를 늘리지 않는다.");
        Assert.That(incoming.ReceivedTicks, Is.EqualTo(END));
        Assert.That(game.Tick, Is.Zero);
        Assert.That(session.IsCatchingUp);

        while (session.TryStep())
        {
        }

        Assert.That(session.CatchUpProgress, Is.EqualTo(1));
        Assert.That(session.IsCatchingUp, Is.False);
        Assert.That(game.Tick, Is.EqualTo(END));
        Assert.That(game.Applied, Is.EqualTo(12));
        Assert.That(game.Left, Is.EqualTo(70_000));
        Assert.That(session.Log.Turns.Select(turn => turn.Tick), Is.EqualTo(changes.Select(change => change.Tick)));
        Assert.That(session.Log.Checksums, Has.Count.EqualTo(END / options.CheckInterval));
    }

    [Test]
    public void EmptyChunksAndLiveTurnsKeepTheirTicksThroughAnotherCut()
    {
        var options = new RoomOptions(1, _ => []) { Clock = () => 0 };
        using var listener = new MemoryListener();
        using var room = new GuestRoom(options, listener.Connect(), []);
        var game = new Counter();
        var session = Join(room, options, game);
        IRelaySession incoming = session;
        incoming.ReceiveHistory(40, 100, []);
        while (session.TryStep()) { }
        Assert.That(game.Tick, Is.EqualTo(40));
        Assert.That(session.IsCatchingUp);
        Assert.That(session.CatchUpProgress, Is.EqualTo(0.4).Within(1e-10));

        incoming.ReceiveHistory(100, 100, [(40, [new TurnItem(1, [1])]), (99, [new TurnItem(1, [2])])]);
        incoming.Receive([]);
        incoming.Receive([new TurnItem(1, [4])]);
        incoming.Hold();
        incoming.ReceiveHistory(150, 150, [(102, [new TurnItem(0, null)])]);
        while (session.TryStep()) { }
        Assert.That(session.IsAway);
        Assert.That(game.Left, Is.EqualTo(102));
        incoming.Receive([new TurnItem(0, null, IsReturn: true)]);
        incoming.Receive([]);
        while (session.TryStep()) { }
        Assert.That(game.Returned, Is.EqualTo(150));
        Assert.That(session.IsAway, Is.False);
        Assert.That(game.Tick, Is.EqualTo(152));
        Assert.That(game.Applied, Is.EqualTo(7));
        Assert.That(session.Log.Turns.Select(turn => turn.Tick), Is.EqualTo(new[] { 40, 99, 101, 102, 150 }));
    }

    [Test]
    public void SoloTakeoverFollowsTheEmptyTail()
    {
        var options = new RoomOptions(1, _ => []) { Clock = () => 0 };
        using var listener = new MemoryListener();
        using var room = new GuestRoom(options, listener.Connect(), []);
        var game = new Counter();
        var session = Join(room, options, game);
        IRelaySession incoming = session;
        incoming.ReceiveHistory(150, 150, [(11, [new TurnItem(0, null)])]);
        incoming.GoAlone();
        session.Send(9);
        for (int i = 0; i < 151; i++)
        {
            Assert.That(session.TryStep());
        }

        Assert.That(game.Returned, Is.EqualTo(150));
        Assert.That(game.Applied, Is.Zero);
        Assert.That(session.TryStep());
        Assert.That(game.Applied, Is.EqualTo(9));
        Assert.That(session.TryStep());
        Assert.That(game.Tick, Is.EqualTo(153));
    }

    [Test]
    public void HistoryStartsAtTheFirstRecordedTurnOnOrAfterTheRequest()
    {
        var relay = new TurnRelay(1, 30);
        Assert.That(relay.FirstHistoryIndex(0), Is.Zero);
        relay.SetReady(0);
        for (int tick = 0; tick < 1000; tick++)
        {
            if (tick % 7 == 3)
            {
                relay.Receive(0, [1]);
            }

            relay.Take();
        }

        for (int tick = 0; tick <= relay.Tick; tick++)
        {
            int expected = relay.History.Count(turn => turn.Tick < tick);
            Assert.That(relay.FirstHistoryIndex(tick), Is.EqualTo(expected));
        }
    }

    [Test]
    public void ReadyNotificationCannotConsumeTheTimeOfTheNextInput()
    {
        double now = 0;
        var options = new RoomOptions(1, _ => []) { Clock = () => now };
        using var listener = new MemoryListener();
        using var room = new GuestRoom(options, listener.Connect(), []);
        var session = Join(room, options, new Counter());
        IRelaySession incoming = session;
        incoming.ReceiveHistory(0, 0, []);
        incoming.Receive([new TurnItem(0, null, IsReturn: true)]);
        session.Send(9);
        incoming.Flush();
        now = 0.01;
        Assert.That(session.TryStep());
        Assert.That(session.InputDelay, Is.Zero);

        incoming.Receive([new TurnItem(0, [9])]);
        now = 0.10;
        Assert.That(session.TryStep());
        Assert.That(session.InputDelay, Is.EqualTo(0.10).Within(1e-9));
    }

    [Test]
    public void DenseHistoryDoesNotCopyTheDecodedTurns()
    {
        var options = new RoomOptions(1, _ => []) { Clock = () => 0 };
        using var listener = new MemoryListener();
        using var room = new GuestRoom(options, listener.Connect(), []);
        var game = new Counter();
        var session = Join(room, options, game);
        IRelaySession incoming = session;
        var changes = new (int Tick, TurnItem[] Items)[4096];
        for (int tick = 0; tick < changes.Length; tick++)
        {
            changes[tick] = (tick, [new TurnItem(1, [1])]);
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        incoming.ReceiveHistory(changes.Length, changes.Length, changes);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(bytes, Is.LessThan(16 * 1024));
        while (session.TryStep()) { }

        Assert.That(game.Applied, Is.EqualTo(changes.Length));
        Assert.That(session.Log.Turns, Has.Count.EqualTo(changes.Length));
    }

    // 빈 틱도 모두 쌓는 단순한 대조군과 비교한다. 앞선 구간을 덜 돌린 동안 다시 끊기고 돌아오는 경우도 섞는다.
    [TestCase(7)]
    [TestCase(42)]
    [TestCase(1125)]
    public void ReceivedOrderMatchesAnExpandedQueue(int seed)
    {
        var random = new Random(seed);
        var expected = new Queue<TurnItem[]>();
        var turns = new PendingTurns();
        int next = 0;

        void Verify(int count)
        {
            for (int index = 0; index < count; index++)
            {
                TurnItem[] original = expected.Dequeue();
                TurnItem[] actual = turns.Take(next++);
                if (original.Length == 0)
                {
                    Assert.That(actual, Is.Empty);
                }
                else
                {
                    Assert.That(actual, Is.SameAs(original));
                }
            }
        }

        for (int block = 0; block < 100; block++)
        {
            int total = random.Next(1, 100);
            bool history = random.Next(2) == 0;
            var changes = new List<(int Tick, TurnItem[] Items)>();
            for (int index = 0; index < total; index++)
            {
                TurnItem[] items = random.Next(4) == 0 ? [new TurnItem(0, [(byte)index])] : [];
                expected.Enqueue(items);
                if (!history)
                {
                    turns.Append(items);
                }
                else if (items.Length != 0)
                {
                    changes.Add((turns.EndTick + index, items));
                }
            }

            if (history)
            {
                turns.AppendHistory(turns.EndTick + total, changes);
            }

            Verify(random.Next(expected.Count + 1));
            Assert.That(turns.EndTick, Is.EqualTo(next + expected.Count));
        }

        Verify(expected.Count);
        Assert.That(next, Is.EqualTo(turns.EndTick));
    }
}
