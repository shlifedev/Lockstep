using System;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DeterministicLockstep.Analyzers;
using DeterministicLockstep.Determinism;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;

namespace DeterministicLockstep.Analyzers.Tests;

public sealed class DeterminismTests
{
    private const string MARKER = "[assembly: DeterministicLockstep.Determinism.Deterministic]";
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location),
        MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(System.Collections.Generic.SortedDictionary<,>).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(DeterministicAttribute).Assembly.Location)
    ];

    private static async Task<ImmutableArray<Diagnostic>> Inspect(string source, string path = "Simulation.cs", bool preview = false)
    {
        var options = new CSharpParseOptions(preprocessorSymbols: preview ? ["DETERMINISTIC_REWRITE_PREVIEW"] : []);
        var tree = CSharpSyntaxTree.ParseText(source, options, path);
        var compilation = CSharpCompilation.Create("Simulation", [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.That(compilation.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error), Is.Empty);
        return await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new DeterminismAnalyzer())).GetAnalyzerDiagnosticsAsync();
    }

    [Test]
    public async Task DesignTimeShowsOnlyRewritableCallsAsInformation()
    {
        const string source = MARKER + " class Rules { double Fire() => System.Math.Sin(1) + System.Math.Log(5, 2) + System.DateTime.Now.Day; }";
        var preview = await Inspect(source, preview: true);
        Assert.That(preview.Select(d => (d.Id, d.Severity)), Is.EquivalentTo(new[]
        {
            ("DLDET006", DiagnosticSeverity.Info),
            ("DLDET003", DiagnosticSeverity.Error),
            ("DLDET001", DiagnosticSeverity.Error)
        }));
        Assert.That((await Inspect(source)).Select(d => d.Id),
            Is.EquivalentTo(new[] { "DLDET003", "DLDET003", "DLDET001" }));
    }

    [TestCase("DateTime.Now", "DLDET001")]
    [TestCase("DateTime.UtcNow", "DLDET001")]
    [TestCase("DateTimeOffset.UtcNow", "DLDET001")]
    [TestCase("Environment.TickCount64", "DLDET001")]
    [TestCase("System.Diagnostics.Stopwatch.GetTimestamp()", "DLDET001")]
    [TestCase("System.Diagnostics.Stopwatch.Frequency", "DLDET001")]
    [TestCase("TimeProvider.System", "DLDET001")]
    [TestCase("new Random()", "DLDET002")]
    [TestCase("new Random(42)", "DLDET002")]
    [TestCase("Random.Shared", "DLDET002")]
    [TestCase("rng.Next(7)", "DLDET002")]
    [TestCase("Guid.NewGuid()", "DLDET002")]
    [TestCase("MathF.Sin(1)", "DLDET003")]
    [TestCase("Math.Atan2(1, 2)", "DLDET003")]
    [TestCase("M.Pow(2, 3)", "DLDET003")]
    [TestCase("Cos(2)", "DLDET003")]
    [TestCase("double.Log(2)", "DLDET003")]
    [TestCase("double.ExpM1(0.7)", "DLDET003")]
    [TestCase("float.SinPi(1)", "DLDET003")]
    [TestCase("Math.Cbrt(1)", "DLDET003")]
    [TestCase("Math.Log(2, 10)", "DLDET003")]
    [TestCase("double.Lerp(1, 2, 0.3)", "DLDET003")]
    [TestCase("float.Lerp(1, 2, 0.3f)", "DLDET003")]
    [TestCase("double.MultiplyAddEstimate(1, 2, 3)", "DLDET003")]
    [TestCase("Math.ReciprocalEstimate(3)", "DLDET003")]
    [TestCase("MathF.ReciprocalSqrtEstimate(3)", "DLDET003")]
    [TestCase("HashCode.Combine(1, 2)", "DLDET004")]
    [TestCase("\"hero\".GetHashCode()", "DLDET004")]
    [TestCase("(1, 2).GetHashCode()", "DLDET004")]
    [TestCase("(x: 1, y: 2).GetHashCode()", "DLDET004")]
    [TestCase("ValueTuple.Create(1, 2, 3).GetHashCode()", "DLDET004")]
    [TestCase("(1, 2, 3, 4, 5, 6, 7, 8, 9).GetHashCode()", "DLDET004")]
    [TestCase("((object)(1, 2)).GetHashCode()", "DLDET004")]
    [TestCase("((ValueTuple<int, int>?)(1, 2)).GetHashCode()", "DLDET004")]
    [TestCase("StringComparer.Ordinal.GetHashCode(\"unit\")", "DLDET004")]
    [TestCase("new { Name = \"unit\" }.GetHashCode()", "DLDET004")]
    [TestCase("new Tuple<int, string>(1, \"unit\").GetHashCode()", "DLDET004")]
    [TestCase("System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(rng)", "DLDET004")]
    [TestCase("System.Collections.Generic.EqualityComparer<(int, int)>.Default.GetHashCode((1, 2))", "DLDET004")]
    public async Task ReportsTheExactOperation(string expression, string expected)
    {
        string source = $$"""
            using System;
            using static System.Math;
            using M = System.Math;
            {{MARKER}}
            class Rules { public object Step(Random rng) => {{expression}}; }
            """;
        var diagnostics = await Inspect(source);
        Assert.That(diagnostics, Has.Length.EqualTo(1));
        var error = diagnostics[0];
        Assert.That(error.Id, Is.EqualTo(expected));
        Assert.That(error.Severity, Is.EqualTo(DiagnosticSeverity.Error));
        Assert.That(error.Location.SourceTree!.GetText().ToString(error.Location.SourceSpan), Is.EqualTo(expression));
    }

    [Test]
    public async Task DynamicArgumentCannotBypassKnownRule()
    {
        var diagnostics = await Inspect(MARKER + """
            class Rules
            {
                double Fire(dynamic value) => System.Math.Sin(value);
            }
            """, preview: true);
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET003" }));
    }

    [Test]
    public async Task AlsoCatchesMethodGroupsAndTargetTypedNew()
    {
        var diagnostics = await Inspect($$"""
            using System;
            {{MARKER}}
            class Rules
            {
                Func<double, double> sine = Math.Sin;
                Random dice = new(1);
                Func<Guid> id = Guid.NewGuid;
            }
            """);
        Assert.That(diagnostics.Select(d => d.Id), Is.EquivalentTo(new[] { "DLDET003", "DLDET002", "DLDET002" }));
    }

    [Test]
    public async Task AllowsStableMathExplicitTicksAndUnrelatedTypes()
    {
        var diagnostics = await Inspect($$"""
            using System;
            using DeterministicLockstep.Determinism;
            using DeterministicLockstep.Randomness;
            {{MARKER}}
            class Time { public static int deltaTime => 1; }
            class Dice { public double Next() => 1; }
            class Rules
            {
                const string name = nameof(DateTime.Now);
                public double Step(int tick)
                {
                    var rng = new Pcg32(tick);
                    int amount = Math.Max(rng.NextInt(4), 1);
                    return StableMath.Sin(amount) + Math.Sqrt(tick) + Time.deltaTime
                        + new Dice().Next() + new DateTime(0).Ticks + tick.GetHashCode();
                }
            }
            """);
        Assert.That(diagnostics, Is.Empty);
    }

    [Test]
    public async Task OnlyTheMarkedAssemblyIsChecked()
    {
        const string time = "class View { public System.DateTime Draw() => System.DateTime.Now; }";
        Assert.That(await Inspect(time), Is.Empty);
        Assert.That(await Inspect("[assembly: Deterministic] class DeterministicAttribute : System.Attribute {} " + time), Is.Empty);
        Assert.That(await Inspect(MARKER + time, "View.g.cs"), Is.Empty);
        Assert.That(await Inspect(MARKER + time), Has.Length.EqualTo(1));
        Assert.That(await Inspect(time), Is.Empty);
    }

    [TestCase("new System.Random().Next()")]
    [TestCase("System.Random.Shared.NextDouble()")]
    public async Task RandomDrawFromInlineSourceIsReportedOnce(string call)
    {
        var diagnostics = await Inspect(MARKER + "class Rules { public double Roll() => " + call + "; }");
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET002" }));
    }

    [TestCase("map", true)]
    [TestCase("map.Keys", true)]
    [TestCase("map.Values", true)]
    [TestCase("set", true)]
    [TestCase("new List<int>()", false)]
    [TestCase("new int[2]", false)]
    [TestCase("new SortedDictionary<int, int>()", false)]
    public async Task WarnsOnlyForDirectIterationOfAnUnorderedCollection(string collection, bool warning)
    {
        var diagnostics = await Inspect($$"""
            using System.Collections.Generic;
            {{MARKER}}
            class Rules
            {
                void Step(Dictionary<int, int> map, HashSet<int> set)
                {
                    foreach (var item in {{collection}}) { }
                }
            }
            """);
        Assert.That(diagnostics, Has.Length.EqualTo(warning ? 1 : 0));
        if (warning)
        {
            Assert.That(diagnostics[0].Id, Is.EqualTo("DLDET005"));
            Assert.That(diagnostics[0].Severity, Is.EqualTo(DiagnosticSeverity.Warning));
        }
    }

    [Test]
    public async Task SynthesizedHashIsNotAnIdButAnUnrelatedOverloadIsAllowed()
    {
        var diagnostics = await Inspect($$"""
            {{MARKER}}
            readonly record struct Key(int Id, string Kind);
            class Rules
            {
                int GetHashCode(int value) => value;
                int Pick(Key key) => key.GetHashCode() + GetHashCode(5) + key.Id.GetHashCode();
            }
            """);
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET004" }));
    }

    // 딕셔너리 키를 만드는 표준 코드다. 여기서 나온 해시를 밖에서 꺼내 쓰는 호출만 막는다.
    [TestCase("(X, Name).GetHashCode()")]
    [TestCase("System.HashCode.Combine(X, Name)")]
    [TestCase("Name.GetHashCode()")]
    [TestCase("1.5f.GetHashCode() ^ System.DayOfWeek.Monday.GetHashCode()")]
    public async Task KeyTypesMayBuildTheirOwnHashButRulesMayNotReadIt(string hash)
    {
        var diagnostics = await Inspect($$"""
            using System.Collections.Generic;
            {{MARKER}}
            struct Cell
            {
                public int X;
                public string Name;
                public override int GetHashCode() => {{hash}};
            }
            class ByCell : IEqualityComparer<Cell>
            {
                public bool Equals(Cell a, Cell b) => a.X == b.X;
                public int GetHashCode(Cell cell) => cell.GetHashCode();
            }
            class ByName : IEqualityComparer<Cell>
            {
                bool IEqualityComparer<Cell>.Equals(Cell a, Cell b) => a.Name == b.Name;
                int IEqualityComparer<Cell>.GetHashCode(Cell cell) => cell.Name.GetHashCode();
            }
            class Rules
            {
                readonly Dictionary<Cell, int> cells = new(new ByCell());
                int Pick(Cell cell) => cells[cell] + cell.GetHashCode() + new ByCell().GetHashCode(cell);
            }
            """);
        Assert.That(diagnostics.OrderBy(d => d.Location.SourceSpan.Start)
                .Select(d => (d.Id, d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan))),
            Is.EqualTo(new[] { ("DLDET004", "cell.GetHashCode()"), ("DLDET004", "new ByCell().GetHashCode(cell)") }));
    }

    // Mathf.Lerp는 곱셈과 덧셈만 쓴다. FMA를 쓰는 double.Lerp와 이름만 같다.
    [Test]
    public async Task UnityLerpIsPlainArithmetic()
    {
        var diagnostics = await Inspect(MARKER + """
            namespace UnityEngine { public static class Mathf { public static float Lerp(float a, float b, float t) => a + (b - a) * t; } }
            class Rules { float Move() => UnityEngine.Mathf.Lerp(1, 2, 0.5f); }
            """);
        Assert.That(diagnostics, Is.Empty);
    }

    [Test]
    public async Task TupleHashMethodGroupIsRejectedButTupleKeysAndNameofAreAllowed()
    {
        var diagnostics = await Inspect($$"""
            using System;
            using System.Collections.Generic;
            {{MARKER}}
            class Rules
            {
                const string Label = nameof(ValueTuple<int, int>.GetHashCode);
                readonly Dictionary<(int x, int y), int> cells = new();
                Func<int> Clock((int x, int y) cell) => cell.GetHashCode;
                int Lookup(int x, int y) => cells[(x, y)];
            }
            """);
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET004" }));
    }

    [TestCase("map.OrderBy(e => e.Value).First()", true)]
    [TestCase("map.Values.OrderByDescending(x => x).FirstOrDefault()", true)]
    [TestCase("map.Where(e => e.Key > 0).Select(e => e.Value).First()", true)]
    [TestCase("Enumerable.First(Enumerable.OrderBy(map, e => e.Value))", true)]
    [TestCase("map.MinBy(e => e.Value)", true)]
    [TestCase("map.MaxBy(e => e.Value)", true)]
    [TestCase("map.Values.Sum(value => (float)value)", true)]
    [TestCase("map.Values.Sum(value => (double?)value)", true)]
    [TestCase("(from e in map orderby e.Value select e).First()", true)]
    [TestCase("(from e in map orderby e.Value, e.Key select e).First()", false)]
    [TestCase("map.Keys.Last()", true)]
    [TestCase("set.ToArray()", true)]
    [TestCase("map.OrderBy(e => e.Value).ThenBy(e => e.Key).First()", false)]
    [TestCase("map.OrderByDescending(e => e.Value).ThenByDescending(e => e.Key).FirstOrDefault()", false)]
    [TestCase("new List<int>().OrderBy(x => x).First()", false)]
    [TestCase("map.Values.Where(x => x > 0).Count()", false)]
    [TestCase("map.Values.Sum()", false)]
    [TestCase("set.Contains(1)", false)]
    public async Task ChecksOrderSensitiveLinqOnUnorderedCollections(string expression, bool warn)
    {
        var diagnostics = await Inspect($$"""
            using System.Collections.Generic;
            using System.Linq;
            {{MARKER}}
            class Rules
            {
                object Pick(Dictionary<int, int> map, HashSet<int> set) => {{expression}};
            }
            """);
        Assert.That(diagnostics, Has.Length.EqualTo(warn ? 1 : 0));
        if (warn)
        {
            Assert.That(diagnostics[0].Id, Is.EqualTo("DLDET005"));
            Assert.That(diagnostics[0].Severity, Is.EqualTo(DiagnosticSeverity.Warning));
        }
    }

    [Test]
    public async Task ChecksTheSourceOfALocalQueryWithoutFlaggingTheTieBreaker()
    {
        var diagnostics = await Inspect($$"""
            using System.Collections.Generic;
            using System.Linq;
            {{MARKER}}
            class Rules
            {
                int Pick(Dictionary<int, int> map)
                {
                    var ordered = map.OrderBy(e => e.Value);
                    int unstable = ordered.First().Key;
                    int stable = ordered.ThenBy(e => e.Key).First().Key;
                    return unstable + stable;
                }
            }
            """);
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET005" }));
    }

    [TestCase("UnityEngine.Physics.Raycast(1)")]
    [TestCase("UnityEngine.Physics2D.gravity")]
    [TestCase("rigidbody.position")]
    public async Task RejectsPhysicsStateButNotConstantMasksOrSimilarNames(string expression)
    {
        var diagnostics = await Inspect($$"""
            {{MARKER}}
            namespace UnityEngine
            {
                public static class Physics { public const int Mask = 1; public static bool Raycast(int layer) => true; }
                public static class Physics2D { public static float gravity => 1; }
                public class Rigidbody { public int position => 1; }
            }
            class Physics { public static bool Raycast(int value) => true; }
            class Rules
            {
                bool Valid() => Physics.Raycast(UnityEngine.Physics.Mask);
                string Display => nameof(UnityEngine.Physics2D.gravity);
                object Hit(UnityEngine.Rigidbody rigidbody) => {{expression}};
            }
            """);
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET007" }));
        Assert.That(diagnostics[0].Severity, Is.EqualTo(DiagnosticSeverity.Error));
    }

    [TestCase("Task.Run(() => 1)")]
    [TestCase("Task.Delay(12)")]
    [TestCase("await Task.Delay(12)")]
    [TestCase("await Task.WhenAny(a, b)")]
    [TestCase("await a")]
    [TestCase("Task.Factory.StartNew(() => 1)")]
    public async Task FlagsSchedulingOnce(string expression)
    {
        var diagnostics = await Inspect($$"""
            using System.Threading.Tasks;
            {{MARKER}}
            class Rules
            {
                public async Task Step(Task a, Task b) { {{expression}}; }
            }
            """);
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET008" }));
        Assert.That(diagnostics[0].Severity, Is.EqualTo(DiagnosticSeverity.Warning));
    }

    [Test]
    public async Task ThirdPartyPropertyCalledSharedDoesNotHideRandomDraw()
    {
        var diagnostics = await Inspect(MARKER + "class Rules { System.Random Shared { get; } public int Roll() => Shared.Next(7); }");
        Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(new[] { "DLDET002" }));
    }
}
