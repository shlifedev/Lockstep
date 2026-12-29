using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace DeterministicLockstep.Analyzers;

/// <summary>
/// IDE와 빌드에서 같은 호출을 같은 구문으로 고친다. 이름만 같은 게임 함수와 다른 오버로드는 그대로 둔다.
/// </summary>
internal static class MathCall
{
    internal static bool IsCandidate(ExpressionSyntax expression) =>
        expression is SimpleNameSyntax name && DeterminismRules.ParameterCount(name.Identifier.ValueText) != 0 ||
        expression is MemberAccessExpressionSyntax access && DeterminismRules.ParameterCount(access.Name.Identifier.ValueText) != 0;

    // original은 심볼을 찾을 때 쓰고, visited에서 이미 고친 안쪽 호출과 인수의 평가 순서를 유지한다.
    internal static ExpressionSyntax? Replace(SemanticModel model, ExpressionSyntax original, ExpressionSyntax visited,
        CancellationToken cancellationToken)
    {
        var expression = original is InvocationExpressionSyntax call ? call.Expression : original;
        if (!IsCandidate(expression) || (expression.ContainsDirectives &&
            expression.DescendantTrivia().Any(t => t.IsDirective && expression.Span.Contains(t.Span))))
        {
            return null;
        }

        var operation = model.GetOperation(original, cancellationToken);
        IMethodSymbol? method = operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMethodReferenceOperation reference => reference.Method,
            _ => null
        };
        if (method == null || !method.IsStatic || method.IsGenericMethod ||
            SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, model.Compilation.Assembly) ||
            method.Parameters.Length != DeterminismRules.ParameterCount(method.Name) ||
            !DeterminismRules.IsPlatformMath(method.ContainingType, method.Name) ||
            !DeterminismRules.MathTypes.Any(t =>
                SymbolEqualityComparer.Default.Equals(model.Compilation.GetTypeByMetadataName(t), method.ContainingType)))
        {
            return null;
        }

        // nameof는 호출하지 않는다. 예를 들어 필드에 넣는 함수 이름은 바꾸지 않는다.
        for (var parent = operation!.Parent; parent != null; parent = parent.Parent)
        {
            if (parent is INameOfOperation)
            {
                return null;
            }
        }

        SpecialType number = method.ReturnType.SpecialType;
        if (number is not (SpecialType.System_Single or SpecialType.System_Double) ||
            method.Parameters.Any(p => p.RefKind != RefKind.None || p.Type.SpecialType != number))
        {
            return null;
        }

        string typeName = DeterminismRules.Namespace + (number == SpecialType.System_Single ? ".StableMathF" : ".StableMath");
        var type = model.Compilation.GetTypeByMetadataName(typeName);
        if (type?.ContainingAssembly.Name != "DeterministicLockstep.Determinism")
        {
            return null;
        }

        var target = type.GetMembers(method.Name).OfType<IMethodSymbol>().FirstOrDefault(m =>
            m.IsStatic && m.ReturnType.SpecialType == number && m.Parameters.Length == method.Parameters.Length &&
            m.Parameters.All(p => p.Type.SpecialType == number));
        if (target == null)
        {
            return null;
        }

        // global::은 게임 코드에 같은 이름의 클래스나 별칭이 있을 때도 안전하다.
        var replacement = ParseExpression("global::" + typeName + "." + target.Name).WithTriviaFrom(expression);
        var innerTrivia = expression.DescendantTrivia().Where(t => expression.Span.Contains(t.Span));
        if (innerTrivia.Any())
        {
            replacement = replacement.WithLeadingTrivia(expression.GetLeadingTrivia().AddRange(innerTrivia));
        }
        if (visited is not InvocationExpressionSyntax rewritten)
        {
            return InContext(original, replacement);
        }

        // Math.Pow(x: ..., y: ...)와 StableMath.Pow(value: ..., exponent: ...)는 인수 이름이 다르다.
        var args = rewritten.ArgumentList.Arguments;
        for (int i = 0; i < args.Count; ++i)
        {
            if (args[i].NameColon is not { } named)
            {
                continue;
            }
            var source = method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.ValueText);
            if (source == null)
            {
                return null;
            }
            var name = IdentifierName(target.Parameters[source.Ordinal].Name).WithTriviaFrom(named.Name);
            args = args.Replace(args[i], args[i].WithNameColon(named.WithName(name)));
        }
        return InContext(original, rewritten.WithExpression(replacement).WithArgumentList(rewritten.ArgumentList.WithArguments(args)));
    }

    // 보간식 안에서 global::의 첫 콜론을 서식 지정자로 읽지 않도록 괄호를 넣는다.
    internal static ExpressionSyntax InContext(ExpressionSyntax original, ExpressionSyntax updated) =>
        original.FirstAncestorOrSelf<InterpolationSyntax>() == null
            ? updated
            : ParenthesizedExpression(updated.WithoutTrivia()).WithTriviaFrom(updated);
}
