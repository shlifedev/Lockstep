using System.Collections.Immutable;
using System.IO;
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

/// <summary>
/// 이름만 같은 가짜 엔진을 별도 DLL로 만들어 참조한다. 실제 엔진은 verify_unity.py에서 확인한다.
/// </summary>
public sealed class UnityRulesTests
{
    private const string ENGINE = """
        namespace UnityEngine
        {
            public class SerializeField : System.Attribute { public SerializeField() { } public int order { get; set; } }
            public enum KeyCode { Space }
            public delegate void Callback();
            public class Object { public string name => ""; public static T Instantiate<T>(T original) => original; }
            public class ScriptableObject : Object { }
            public class Component : Object { public Transform transform => null; }
            public class Transform : Component { public Vector3 position { get; set; } public static implicit operator bool(Transform t) => true; }
            public class MonoBehaviour : Component { public void StopAllCoroutines() { } }
            public class Camera : Component { public static Camera main => null; }
            public class WaitForSeconds { public WaitForSeconds(float seconds) { } }
            public class AnimationCurve { public float Evaluate(float time) => time; }
            public class Rigidbody : Component { }
            public static class Input { public static bool GetKey(KeyCode key) => false; }
            public static class Application { public static event Callback quitting; public static int targetFrameRate => 60; }
            public static class Debug { public static void Log(object message) { } public static bool isDebugBuild => true; }
            public static class Mathf
            {
                public const float PI = 3;
                public static readonly float Epsilon = 1;
                public static float Clamp(float value, float min, float max) => value;
                public static float Lerp(float a, float b, float t) => a;
                public static float Sin(float value) => value;
                public static float PerlinNoise(float x, float y) => x;
                public static float SmoothDamp(float from, float to, ref float speed, float time) => from;
                public static bool Approximately(float a, float b) => a == b;
            }
            public struct Vector3
            {
                public float x, y, z;
                public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
                public float this[int index] => x;
                public float magnitude => x;
                public static Vector3 zero => default;
                public static float Angle(Vector3 a, Vector3 b) => 0;
                public static float Distance(Vector3 a, Vector3 b) => 0;
                public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => a;
                public static Vector3 operator +(Vector3 a, Vector3 b) => a;
            }
            public struct Quaternion { public static Quaternion identity => default; public static Quaternion Euler(float x, float y, float z) => default; }
        }
        namespace UnityEngine.InputSystem { public class Keyboard { public static Keyboard current => null; } }
        namespace Unity.Mathematics
        {
            public struct float3 { public float x; public float3(float x) { this.x = x; } public float3 zyx => this; }
            public struct float3x3 { public static float3x3 RotateX(float angle) => default; }
            public static class math
            {
                public static float sin(float x) => x;
                public static float dot(float3 a, float3 b) => 0;
                public static float mad(float a, float b, float c) => a;
            }
        }
        namespace Unity.Collections { public static class Pool { public static int Rent() => 1; } }
        """;

    private static readonly MetadataReference[] BASE = new[]
    {
        typeof(object).Assembly, Assembly.Load("System.Runtime"), typeof(DeterministicAttribute).Assembly
    }.Select(static assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location)).ToArray();

    private static readonly MetadataReference UNITY = Emit();

    private static MetadataReference Emit()
    {
        using var stream = new MemoryStream();
        var result = CSharpCompilation.Create("UnityEngine.CoreModule", [CSharpSyntaxTree.ParseText(ENGINE)], BASE,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(stream);
        Assert.That(result.Success, Is.True, string.Join("\n", result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    private static async Task<string[]> Inspect(string members, string marker = "[assembly: DeterministicLockstep.Determinism.Deterministic]")
    {
        var tree = CSharpSyntaxTree.ParseText("using UnityEngine; using Unity.Mathematics;\n" + marker + "\n" + members);
        var compilation = CSharpCompilation.Create("Rules", [tree], [.. BASE, UNITY], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.That(compilation.GetDiagnostics().Where(static item => item.Severity == DiagnosticSeverity.Error), Is.Empty);
        ImmutableArray<Diagnostic> found = await compilation.WithAnalyzers([new DeterminismAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return found.OrderBy(static item => item.Location.SourceSpan.Start)
            .Select(static item => item.Id + " " + item.Location.SourceTree!.GetText().ToString(item.Location.SourceSpan)).ToArray();
    }

    [TestCase("Input.GetKey(KeyCode.Space)")]
    [TestCase("Application.targetFrameRate")]
    [TestCase("Debug.isDebugBuild")]
    [TestCase("Mathf.PerlinNoise(1, 2)")]
    [TestCase("Mathf.SmoothDamp(0, 1, ref speed, 1)")]
    [TestCase("Mathf.Approximately(1, 2)")]
    [TestCase("Mathf.Epsilon")]
    [TestCase("Vector3.Angle(at, at)")]
    [TestCase("Vector3.Slerp(at, at, 0.5f)")]
    [TestCase("Quaternion.Euler(0, 90, 0)")]
    [TestCase("new WaitForSeconds(1)")]
    [TestCase("curve.Evaluate(1)")]
    [TestCase("UnityEngine.InputSystem.Keyboard.current")]
    [TestCase("math.sin(1)")]
    [TestCase("math.mad(1, 2, 3)")]
    [TestCase("float3x3.RotateX(1)")]
    public async Task 확인하지_않은_API는_막는다(string expression)
    {
        string[] found = await Inspect($"class Rules {{ float speed; Vector3 at; AnimationCurve curve; object Step() => {expression}; }}");
        Assert.That(found, Is.EqualTo(new[] { "DLDET009 " + expression }));
    }

    [TestCase("Mathf.Clamp(1, 0, 2) + Mathf.Lerp(0, 1, 0.5f) * Mathf.PI")]
    [TestCase("Vector3.Distance(at + new Vector3(1, 2, 3), Vector3.zero) + at.magnitude + at.x + at[1]")]
    [TestCase("Quaternion.identity")]
    [TestCase("KeyCode.Space")]
    [TestCase("math.dot(new float3(1).zyx, default) + new float3(2).x")]
    [TestCase("nameof(Input.GetKey)")]
    [TestCase("Unity.Collections.Pool.Rent()")]
    public async Task 사칙연산만_하는_API와_값은_허용한다(string expression) =>
        Assert.That(await Inspect($"class Rules {{ Vector3 at; object Step() => {expression}; }}"), Is.Empty);

    [Test]
    public async Task 이어_쓴_식은_처음_Unity에_들어간_곳만_표시한다() =>
        Assert.That(await Inspect("class Rules { float Step() => Camera.main.transform.position.x; }"), Is.EqualTo(new[] { "DLDET009 Camera.main" }));

    [Test]
    public async Task 데이터_에셋과_표시와_로그는_허용하고_엔진_상태만_막는다() =>
        Assert.That(await Inspect("""
            class Table : ScriptableObject
            {
                [SerializeField(order = 1)] int damage;
                public Table() : base() { Debug.Log("load"); }
                public int Damage => damage;
            }
            class Rules : MonoBehaviour
            {
                Callback done;
                int Step(Table table) { done(); return table.Damage; }
                string Label(Table table) => table.name;
                void Stop() => StopAllCoroutines();
                void Watch() => Application.quitting += done;
            }
            """), Is.EqualTo(new[] { "DLDET009 table.name", "DLDET009 StopAllCoroutines()", "DLDET009 Application.quitting" }));

    [Test]
    public async Task 더_구체적인_규칙이_있으면_그쪽으로_알린다() =>
        Assert.That(await Inspect("class Rules { float Step() => Mathf.Sin(1); }"), Is.EqualTo(new[] { "DLDET003 Mathf.Sin(1)" }));

    [Test]
    public async Task 화면_어셈블리와_확인하고_끈_줄은_검사하지_않는다()
    {
        const string source = "class View { bool Step() => Input.GetKey(KeyCode.Space); }";
        Assert.That(await Inspect(source, marker: ""), Is.Empty);
        Assert.That(await Inspect("#pragma warning disable DLDET009\n" + source), Is.Empty);
    }
}
