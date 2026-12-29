using System;
using DeterministicLockstep.Determinism;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class StableMathTests
{
    private static readonly double[] EDGES =
    [
        0, -0.0, 0.5, -0.5, 1, -1, 2, -2, 3, -3, 65, -65, 66, 1.5, -1.5, 1e-310, -1e-310, 1e300, -1e300,
        double.Epsilon, double.MaxValue, double.MinValue, double.PositiveInfinity, double.NegativeInfinity, double.NaN
    ];

    [TestCase("Sin", 17050947113730256735UL)]
    [TestCase("Cos", 564563534332966239UL)]
    [TestCase("Atan2", 13222761057202792623UL)]
    [TestCase("Exp", 13148574740080318625UL)]
    [TestCase("Log", 2689387956898238683UL)]
    [TestCase("Pow", 8940822941838612563UL)]
    [TestCase("Lerp", 7471302274369128638UL)]
    public void 어느_기기에서나_비트까지_같다(string function, ulong expected)
    {
        Assert.That(StableMathSamples.GetDigest(function), Is.EqualTo(expected), "결과가 바뀌면 버전이 다른 게임끼리 어긋난다. 일부러 바꿨으면 StableMath.VERSION을 올리고 이 값을 고친다.");
    }

    [Test]
    public void Lerp는_끝점이_정확하고_넘어간_값을_자르지_않는다()
    {
        Assert.That(StableMath.Lerp(0.1, 0.7, 0), Is.EqualTo(0.1));
        Assert.That(StableMath.Lerp(0.1, 0.7, 1), Is.EqualTo(0.7));
        Assert.That(StableMath.Lerp(10, 20, 1.5), Is.EqualTo(25));
        Assert.That(StableMathF.Lerp(10, 20, -0.5f), Is.EqualTo(5f));
    }

    [Test]
    public void 확장_메서드는_같은_함수를_부른다()
    {
        const double A = 0.7;
        const float B = 0.7f;
        Assert.That(new[] { A.DTSin(), A.DTCos(), A.DTExp(), A.DTLog(), A.DTPow(1.3), A.DTLerp(2, 0.3) }, Is.EqualTo(new[]
        {
            StableMath.Sin(A), StableMath.Cos(A), StableMath.Exp(A), StableMath.Log(A), StableMath.Pow(A, 1.3), StableMath.Lerp(A, 2, 0.3)
        }));
        Assert.That(new[] { B.DTSin(), B.DTCos(), B.DTExp(), B.DTLog(), B.DTPow(1.3f), B.DTLerp(2, 0.3f) }, Is.EqualTo(new[]
        {
            StableMathF.Sin(B), StableMathF.Cos(B), StableMathF.Exp(B), StableMathF.Log(B), StableMathF.Pow(B, 1.3f), StableMathF.Lerp(B, 2, 0.3f)
        }));
    }

    [Test]
    public void Math와_거의_같은_값을_낸다()
    {
        var random = new Random(7);
        for (int i = 0; i < 200_000; i++)
        {
            double angle = (random.NextDouble() - 0.5) * 2000;
            AssertClose(StableMath.Sin(angle), Math.Sin(angle), ulps: 3, "Sin", angle);
            AssertClose(StableMath.Cos(angle), Math.Cos(angle), ulps: 3, "Cos", angle);

            double x = (random.NextDouble() - 0.5) * 100;
            double y = (random.NextDouble() - 0.5) * 100;
            AssertClose(StableMath.Atan2(y, x), Math.Atan2(y, x), ulps: 3, "Atan2", y, x);

            double power = (random.NextDouble() - 0.5) * 1400;
            AssertClose(StableMath.Exp(power), Math.Exp(power), ulps: 3, "Exp", power);

            double positive = Math.Exp((random.NextDouble() - 0.5) * 100);
            double nearOne = 0.5 + random.NextDouble();
            AssertClose(StableMath.Log(positive), Math.Log(positive), ulps: 3, "Log", positive);
            AssertClose(StableMath.Log(nearOne), Math.Log(nearOne), ulps: 3, "Log", nearOne);

            double value = random.NextDouble() * 10;
            double exponent = (random.NextDouble() - 0.5) * 20;
            AssertClose(StableMath.Pow(value, exponent), Math.Pow(value, exponent), ulps: 200, "Pow", value, exponent);
        }
    }

    [Test]
    public void π의_배수_근처에서도_정확하다()
    {
        for (int i = -2000; i <= 2000; i++)
        {
            double angle = i * Math.PI / 2;
            AssertClose(StableMath.Sin(angle), Math.Sin(angle), ulps: 3, "Sin", angle);
            AssertClose(StableMath.Cos(angle), Math.Cos(angle), ulps: 3, "Cos", angle);
        }
    }

    [Test]
    public void 무한대와_0과_NaN은_Math와_똑같이_다룬다()
    {
        foreach (double a in EDGES)
        {
            AssertClose(StableMath.Exp(a), Math.Exp(a), ulps: 3, "Exp", a);
            AssertClose(StableMath.Log(a), Math.Log(a), ulps: 3, "Log", a);
            foreach (double b in EDGES)
            {
                AssertClose(StableMath.Atan2(a, b), Math.Atan2(a, b), ulps: 3, "Atan2", a, b);
                AssertClose(StableMath.Pow(a, b), Math.Pow(a, b), ulps: 1e5, "Pow", a, b);
            }
        }

        foreach (double angle in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.That(StableMath.Sin(angle), Is.NaN);
            Assert.That(StableMath.Cos(angle), Is.NaN);
        }
    }

    [Test]
    public void 아주_큰_각도도_1을_넘지_않는다()
    {
        foreach (double angle in new[] { 1e6, 1e9, 1e16, 1e300, double.MaxValue })
        {
            Assert.That(Math.Abs(StableMath.Sin(angle)), Is.LessThanOrEqualTo(1));
            Assert.That(Math.Abs(StableMath.Cos(angle)), Is.LessThanOrEqualTo(1));
        }
    }

    [Test]
    public void 정수_지수는_오차_없이_곱한다()
    {
        Assert.That(StableMath.Pow(10, 3), Is.EqualTo(1000));
        Assert.That(StableMath.Pow(2, -3), Is.EqualTo(0.125));
        Assert.That(StableMath.Pow(-3, 3), Is.EqualTo(-27));
        Assert.That(StableMath.Pow(9, 0.5), Is.EqualTo(3));
    }

    // 결과가 double의 끝자리로 몇 칸 떨어져 있는지로 견준다.
    private static void AssertClose(double actual, double expected, double ulps, string function, params double[] arguments)
    {
        bool isClose = expected.Equals(actual) && double.IsNegative(expected) == double.IsNegative(actual) || double.IsNaN(expected) && double.IsNaN(actual);
        if (!isClose && double.IsFinite(expected) && double.IsFinite(actual) && expected != 0)
        {
            isClose = Math.Abs(actual - expected) / (Math.Abs(expected) - Math.BitDecrement(Math.Abs(expected))) <= ulps;
        }

        if (!isClose)
        {
            Assert.Fail($"{function}({string.Join(", ", arguments)}): {actual:R}, Math는 {expected:R}");
        }
    }
}
