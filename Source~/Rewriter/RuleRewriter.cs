using System;
using System.IO;
using System.Threading;
using DeterministicLockstep.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace DeterministicLockstep.Rewriter;

// 원본의 심볼을 확인한 뒤 안쪽 식부터 고친다. 주석과 비활성 #if 안의 텍스트는 방문하지 않는다.
internal sealed class RuleRewriter(SemanticModel model, string? traceFile, CancellationToken token) : CSharpSyntaxRewriter
{
    public int Calls { get; private set; }
    public int Arithmetic { get; private set; }

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        var visited = (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!;
        var replacement = MathCall.Replace(model, node, visited, token);
        if (replacement != null)
        {
            ++Calls;
            return traceFile != null ? Trace(node, replacement, node.Expression.GetLastToken().ValueText) : replacement;
        }

        // IDE에서 먼저 고친 함수도 같은 위치에서 추적한다.
        if (traceFile != null && (MathCall.IsCandidate(node.Expression) || node.Expression is MemberAccessExpressionSyntax
                { Name.Identifier.ValueText: var name } && name.StartsWith("DT", StringComparison.Ordinal)) &&
            model.GetOperation(node, token) is IInvocationOperation { TargetMethod: var method } &&
            method.ContainingAssembly.Name == "DeterministicLockstep.Determinism" &&
            method.ContainingType.Name is "StableMath" or "StableMathF" or "StableMathExtensions")
        {
            return Trace(node, visited, method.Name);
        }
        return visited;
    }

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node) =>
        MethodGroup(node, (ExpressionSyntax)base.VisitMemberAccessExpression(node)!);

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
        node.Parent is MemberAccessExpressionSyntax ? node : MethodGroup(node, node);

    private ExpressionSyntax MethodGroup(ExpressionSyntax node, ExpressionSyntax visited)
    {
        if (node.Parent is InvocationExpressionSyntax call && call.Expression == node)
        {
            return visited;
        }

        var replacement = MathCall.Replace(model, node, visited, token);
        if (replacement == null)
        {
            return visited;
        }
        ++Calls;
        return replacement;
    }

    public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node)
    {
        var visited = (BinaryExpressionSyntax)base.VisitBinaryExpression(node)!;
        if (node.Kind() is not (SyntaxKind.AddExpression or SyntaxKind.SubtractExpression or SyntaxKind.MultiplyExpression
                or SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression)
            || model.GetOperation(node, token) is not IBinaryOperation
            {
                OperatorMethod: null, IsLifted: false, ConstantValue.HasValue: false,
                Type.SpecialType: SpecialType.System_Single or SpecialType.System_Double
            } operation)
        {
            return visited;
        }

        // 복합 대입을 풀어서 좌변을 두 번 평가하지 않는다. 내장 이항식의 원래 정밀도만 명시한다.
        var kind = operation.Type!.SpecialType == SpecialType.System_Single ? SyntaxKind.FloatKeyword : SyntaxKind.DoubleKeyword;
        ExpressionSyntax value = visited;
        if (node.Parent is not ParenthesizedExpressionSyntax { Parent: CastExpressionSyntax cast } ||
            model.GetTypeInfo(cast.Type, token).Type?.SpecialType != operation.Type.SpecialType)
        {
            ++Arithmetic;
            value = CastExpression(PredefinedType(Token(kind)), ParenthesizedExpression(visited.WithoutTrivia())).WithTriviaFrom(visited);
        }
        return traceFile != null ? Trace(node, value, node.OperatorToken.Text) : value;
    }

    private ExpressionSyntax Trace(ExpressionSyntax original, ExpressionSyntax expression, string label)
    {
        var location = (original is BinaryExpressionSyntax binary
            ? binary.OperatorToken.GetLocation()
            : original.GetLocation()).GetMappedLineSpan();
        var pos = location.StartLinePosition;
        string? file = location.HasMappedPath ? Path.GetFileName(location.Path) : traceFile;
        string site = FormattableString.Invariant($"{file}:{pos.Line + 1}:{pos.Character + 1} {label}");
        var recorded = InvocationExpression(ParseExpression("global::DeterministicLockstep.Determinism.DeterminismTrace.Record"))
            .AddArgumentListArguments(Argument(expression.WithoutTrivia()), Argument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(site))))
            .WithTriviaFrom(expression);
        return MathCall.InContext(original, recorded);
    }
}
