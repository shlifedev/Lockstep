using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeterministicLockstep.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DeterministicLockstep.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DeterminismCodeFixProvider)), Shared]
public sealed class DeterminismCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DeterminismRules.MathId, DeterminismRules.PreviewId);

    public override FixAllProvider GetFixAllProvider() =>
        FixAllProvider.Create(async (context, document, diagnostics) =>
            await FixAsync(document, diagnostics, context.CancellationToken).ConfigureAwait(false));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var token = context.CancellationToken;
        var root = await document.GetSyntaxRootAsync(token).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(token).ConfigureAwait(false);
        if (model == null || root?.FindNode(context.Span, getInnermostNodeForTie: true) is not ExpressionSyntax node ||
            MathCall.Replace(model, node, node, token) == null)
        {
            return;
        }

        context.RegisterCodeFix(CodeAction.Create("결정론 수학 함수로 교체",
            ct => FixAsync(document, context.Diagnostics, ct), nameof(DeterminismCodeFixProvider)), context.Diagnostics);
    }

    private static async Task<Document> FixAsync(Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken token)
    {
        var root = await document.GetSyntaxRootAsync(token).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(token).ConfigureAwait(false);
        if (root == null || model == null)
        {
            return document;
        }

        // 파일 전체 수정에서는 Math.Sin(Math.Cos(x))처럼 겹친 진단도 한 번에 처리한다.
        var nodes = diagnostics.Select(d => root.FindNode(d.Location.SourceSpan, getInnermostNodeForTie: true))
            .OfType<ExpressionSyntax>().Distinct();
        return document.WithSyntaxRoot(root.ReplaceNodes(nodes, (original, visited) =>
            MathCall.Replace(model, original, visited, token) ?? visited));
    }
}
