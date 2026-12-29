using System.Collections.Generic;
using DeterministicLockstep.Determinism;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class ProbeTests
{
    [Test]
    public void APeerWithDifferentArithmeticCannotEnterTheSameVersion()
    {
        static RoomOptions Options(ulong probe) => new(701, _ => []) { Probe = probe, Clock = static () => 0 };
        using var listener = new MemoryListener();
        using var host = new HostRoom(Options(DeterminismProbe.Measure()), listener, []);
        using var same = new GuestRoom(Options(DeterminismProbe.Measure()), listener.Connect(), []);
        using var different = new GuestRoom(Options(DeterminismProbe.Measure() ^ 1UL), listener.Connect(), []);
        var news = new List<ERoomNews>();
        different.Heard += news.Add;

        host.Poll();
        same.Poll();
        different.Poll();

        Assert.That(same.IsOpen, Is.True);
        Assert.That(same.Members, Has.Count.EqualTo(2));
        Assert.That(host.Members, Has.Count.EqualTo(2));
        Assert.That(news, Is.EqualTo(new[] { ERoomNews.DeviceMismatch }));
        Assert.That(different.IsOpen, Is.False);
    }
}
