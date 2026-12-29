using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DeterministicLockstep.Analyzers;
using DeterministicLockstep.CodeFixes;
using DeterministicLockstep.Determinism;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NUnit.Framework;

namespace DeterministicLockstep.Analyzers.Tests;

public sealed class CodeFixTests
{
    private const string CORE = "global::DeterministicLockstep.Determinism.";
    private static readonly DeterminismCodeFixProvider Provider = new();

    private static Document Create(AdhocWorkspace workspace, string body)
    {
        var project = workspace.AddProject("Battle", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
            .AddMetadataReference(MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(DeterministicAttribute).Assembly.Location));
        var source = """
            using System;
            using M = System.Math;
            using static System.Math;
            [assembly: DeterministicLockstep.Determinism.Deterministic]
            class StableMath { }
            class Rules
            {
            """ + "\n" + body + "\n}";
        return project.AddDocument("Rules.cs", SourceText.From(source));
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(Document document)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        return await compilation.WithAnalyzers([new DeterminismAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }

    private static async Task<Document> Apply(Document document, CodeAction action)
    {
        var operations = await action.GetOperationsAsync(default);
        return operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
    }

    [TestCase("M.Sin(a: 1)", "StableMath.Sin(radians: 1)")]
    [TestCase("Cos(2)", "StableMath.Cos(2)")]
    [TestCase("Math.Atan2(x: 2, y: 1)", "StableMath.Atan2(x: 2, y: 1)")]
    [TestCase("System.Math.Pow(y: 3, x: 2)", "StableMath.Pow(exponent: 3, value: 2)")]
    [TestCase("double.Log(3)", "StableMath.Log(3)")]
    [TestCase("MathF.Exp(4f)", "StableMathF.Exp(4f)")]
    [TestCase("float.Sin(1f)", "StableMathF.Sin(1f)")]
    [TestCase("double.Lerp(1, 2, 0.3)", "StableMath.Lerp(1, 2, 0.3)")]
    [TestCase("float.Lerp(amount: 0.3f, value1: 1, value2: 2)", "StableMathF.Lerp(amount: 0.3f, start: 1, end: 2)")]
    public async Task PreservesTypeAndArgumentOrder(string call, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var returnType = expected.StartsWith("StableMathF", StringComparison.Ordinal) ? "float" : "double";
        var document = Create(workspace, $"{returnType} Step() => /*앞*/ {call} /*뒤*/;");
        var diagnostic = (await Analyze(document)).Single();
        var actions = new List<CodeAction>();
        await Provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), default));
        var changed = await Apply(document, actions.Single());
        Assert.That((await changed.GetTextAsync()).ToString(), Does.Contain($"/*앞*/ {CORE}{expected} /*뒤*/"));
        Assert.That(await Analyze(changed), Is.Empty);
    }

    [TestCase("Math.Tan(3)")]
    [TestCase("Math.Log(4, 2)")]
    [TestCase("double.ExpM1(0.7)")]
    public async Task NoFixWithoutAnExactReplacement(string call)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, $"double Step() => {call};");
        var diagnostic = (await Analyze(document)).Single();
        Assert.That(diagnostic.Id, Is.EqualTo("DLDET003"));
        await Provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic,
            (_, _) => Assert.Fail("대체 함수가 없는 호출은 그대로 두어야 합니다."), default));
    }

    [Test]
    public async Task FixAllHandlesNestedCallsAndMethodGroupsAndKeepsUnsupportedDiagnostics()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, """
            Func<float, float> run = MathF.Cos;
            string label = nameof(Math.Cos);
            double Step() => Math.Sin(Math.Pow(Cos(0), 2)) + Math.Log(8, 2);
            """);
        var diagnostics = await Analyze(document);
        Assert.That(diagnostics, Has.Length.EqualTo(5));
        var context = new FixAllContext(document, Provider, FixAllScope.Document, nameof(DeterminismCodeFixProvider),
            Provider.FixableDiagnosticIds, new FileDiagnostics(diagnostics), default);
        var changed = await Apply(document, (await Provider.GetFixAllProvider().GetFixAsync(context))!);
        var text = (await changed.GetTextAsync()).ToString();
        Assert.That(text, Does.Contain($"{CORE}StableMath.Sin({CORE}StableMath.Pow({CORE}StableMath.Cos(0), 2))"));
        Assert.That(text, Does.Contain($"run = {CORE}StableMathF.Cos;"));
        Assert.That(text, Does.Contain("nameof(Math.Cos)"));
        Assert.That((await Analyze(changed)).Single().Id, Is.EqualTo("DLDET003"));
    }

    private sealed class FileDiagnostics(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken token) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken token) =>
            Task.FromResult(Enumerable.Empty<Diagnostic>());

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken token) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);
    }
}
