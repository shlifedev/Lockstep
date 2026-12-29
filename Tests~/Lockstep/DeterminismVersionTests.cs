using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DeterministicLockstep.Determinism;
using NUnit.Framework;

namespace DeterministicLockstep.Tests;

public sealed class DeterminismVersionTests
{
    private static Assembly Rules(int? rewrite, bool isMarked = true)
    {
        CustomAttributeBuilder Mark(Type type, params object[] args) =>
            new(type.GetConstructor(args.Select(static arg => arg.GetType()).ToArray())!, args);
        var marks = new[]
        {
            isMarked ? Mark(typeof(DeterministicAttribute)) : null,
            rewrite is { } version ? Mark(typeof(MathRewriteAttribute), version) : null
        };
        return AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Rules"), AssemblyBuilderAccess.Run, marks.OfType<CustomAttributeBuilder>());
    }

    [Test]
    public void 게임_버전과_치환_설정이_모두_같아야_같은_값이_나온다()
    {
        ulong plain = DeterminismVersion.Combine(14, Rules(null));
        ulong rewritten = DeterminismVersion.Combine(14, Rules(1));

        Assert.That(DeterminismVersion.Combine(14, Rules(null)), Is.EqualTo(plain));
        Assert.That(DeterminismVersion.Combine(14, Rules(1)), Is.EqualTo(rewritten));
        Assert.That(new[]
        {
            plain, rewritten,
            DeterminismVersion.Combine(15, Rules(null)),
            DeterminismVersion.Combine(14, Rules(2)),
            DeterminismVersion.Combine(14, Rules(1), Rules(null)),
            DeterminismVersion.Combine(14, Rules(null), Rules(1))
        }, Is.Unique);
    }

    [Test]
    public void 규칙이_아닌_어셈블리는_받지_않는다()
    {
        Assert.That(() => DeterminismVersion.Combine(14), Throws.ArgumentException);
        Assert.That(() => DeterminismVersion.Combine(14, Rules(1, isMarked: false)),
            Throws.ArgumentException.With.Message.Contains("Rules에 [assembly: Deterministic]이 없습니다."));
    }
}
