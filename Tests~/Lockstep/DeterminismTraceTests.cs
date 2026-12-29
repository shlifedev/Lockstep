using System;
using System.IO;
using System.Threading;
using DeterministicLockstep.Determinism;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class DeterminismTraceTests
{
    [Test]
    public void OnlyTheCurrentScopeReceivesExactBits()
    {
        using var first = new StringWriter();
        using var second = new StringWriter();
        using (var scope = new DeterminismTrace(first))
        {
            var value = DeterminismTrace.Record(-0f, "start");
            Assert.That(BitConverter.SingleToInt32Bits(value), Is.EqualTo(int.MinValue));
            using (new DeterminismTrace(second))
            {
                Assert.Throws<InvalidOperationException>(() => scope.Dispose());
                var other = new Thread(() => DeterminismTrace.Record(7.0, "other"));
                other.Start();
                other.Join();
                var bits = 0x7ff8000000000042L;
                var recorded = DeterminismTrace.Record(BitConverter.Int64BitsToDouble(bits), "nan");
                Assert.That(BitConverter.DoubleToInt64Bits(recorded), Is.EqualTo(bits));
            }
            DeterminismTrace.Record(0d, "end");
        }
        DeterminismTrace.Record(42.0, "outside");
        Assert.That(first.ToString(), Is.EqualTo("start f32 80000000\nend f64 0000000000000000\n"));
        Assert.That(second.ToString(), Is.EqualTo("nan f64 7ff8000000000042\n"));
    }

    [Test]
    public void FloatResultsUseTheSameCalculationRoundedOnce()
    {
        foreach (float x in new[] { float.NegativeInfinity, -100.25f, -0f, 0f, float.Epsilon, 0.1f, 5.5f, float.PositiveInfinity, float.NaN })
        {
            Compare(StableMathF.Sin(x), StableMath.Sin(x));
            Compare(StableMathF.Cos(x), StableMath.Cos(x));
            Compare(StableMathF.Atan2(x, -1f), StableMath.Atan2(x, -1f));
            Compare(StableMathF.Exp(x), StableMath.Exp(x));
            Compare(StableMathF.Log(x), StableMath.Log(x));
            Compare(StableMathF.Pow(x, 1.5f), StableMath.Pow(x, 1.5f));
        }

        static void Compare(float value, double expected) =>
            Assert.That(BitConverter.SingleToInt32Bits(value), Is.EqualTo(BitConverter.SingleToInt32Bits((float)expected)));
    }
}
