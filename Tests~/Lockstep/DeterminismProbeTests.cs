using DeterministicLockstep.Determinism;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class DeterminismProbeTests
{
    [Test]
    public void DeviceCalculationMatchesTheReference()
    {
        ulong measured = DeterminismProbe.Measure();
        Assert.That(measured, Is.EqualTo(0xA3C196549768964BUL));
        Assert.That(DeterminismProbe.Measure(), Is.EqualTo(measured));
    }
}
