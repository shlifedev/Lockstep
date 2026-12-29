using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DeterministicLockstep.Analyzers;

/// <summary>
/// 규칙 어셈블리에서 실행하는 호출만 본다. 어셈블리를 참조하는 화면과 도구에는 적용하지 않는다.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeterminismAnalyzer : DiagnosticAnalyzer
{
    private const string CATEGORY = "DeterministicLockstep.Determinism";

    private static readonly DiagnosticDescriptor CLOCK = new DiagnosticDescriptor(
        "DLDET001", "게임 밖의 시간을 읽는다", "'{0}' 대신 시뮬레이션 틱이나 기록한 입력으로 시간을 정하세요",
        CATEGORY, DiagnosticSeverity.Error, isEnabledByDefault: true);
    private static readonly DiagnosticDescriptor RANDOM = new DiagnosticDescriptor(
        "DLDET002", "같은 난수열을 재현하기 어렵다", "'{0}' 대신 판마다 시드를 정한 Pcg32나 기록한 값을 쓰세요",
        CATEGORY, DiagnosticSeverity.Error, isEnabledByDefault: true);
    private static readonly DiagnosticDescriptor MATH = new DiagnosticDescriptor(
        DeterminismRules.MathId, "기기마다 수학 함수의 끝자리가 다를 수 있다", "'{0}' 대신 StableMath나 결과를 검증한 공통 계산을 쓰세요",
        CATEGORY, DiagnosticSeverity.Error, isEnabledByDefault: true);
    private static readonly DiagnosticDescriptor HASH = new DiagnosticDescriptor(
        "DLDET004", "실행마다 해시가 달라질 수 있다", "'{0}' 대신 정해진 ID를 쓰고 상태를 비교할 때는 StateLog에 값을 넣으세요",
        CATEGORY, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ORDER = new DiagnosticDescriptor(
        "DLDET005", "순회 순서가 달라질 수 있다", "'{0}'의 순서가 판정에 영향을 주면 고유 ID로 동점까지 정렬하세요",
        CATEGORY, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor PREVIEW = new DiagnosticDescriptor(
        DeterminismRules.PreviewId, "빌드할 때 결정론 수학 함수로 바꾼다", "'{0}' 호출은 빌드할 때 결정론 수학 함수로 바뀝니다",
        CATEGORY, DiagnosticSeverity.Info, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor PHYSICS = new DiagnosticDescriptor(
        "DLDET007", "Unity 물리 상태에 의존한다", "'{0}' 대신 규칙의 좌표로 판정하거나 확정한 물리 결과를 틱 입력으로 기록하세요",
        CATEGORY, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SCHEDULING = new DiagnosticDescriptor(
        "DLDET008", "작업 완료 순서가 달라질 수 있다", "'{0}'의 완료 순서를 판정에 쓰지 말고 결과를 적용할 틱과 순서를 고정하세요",
        CATEGORY, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UNITY = new DiagnosticDescriptor(
        "DLDET009", "기기마다 같은지 확인하지 않은 Unity API를 쓴다", "'{0}' 대신 규칙에 저장한 값, StableMath나 기록한 입력을 쓰고 화면 코드는 규칙 밖으로 옮기세요",
        CATEGORY, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(CLOCK, RANDOM, MATH, HASH, ORDER, PREVIEW, PHYSICS, SCHEDULING, UNITY);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            Compilation compilation = start.Compilation;
            if (!DeterminismRules.IsMarked(compilation))
            {
                return;
            }

            // IDE는 치환 전의 문서를 본다. 실제 컴파일에서는 남아 있는 호출을 항상 오류로 보고한다.
            bool preview = compilation.SyntaxTrees.FirstOrDefault()?.Options is CSharpParseOptions options &&
                options.PreprocessorSymbolNames.Contains("DETERMINISTIC_REWRITE_PREVIEW");

            // 형식은 컴파일마다 한 번만 찾는다. 별칭과 using static을 풀고 게임에 있는 동명의 형식은 건너뛴다.
            var rules = new Dictionary<INamedTypeSymbol, (DiagnosticDescriptor Rule, string[] Members)>(SymbolEqualityComparer.Default);
            void Add(string name, DiagnosticDescriptor rule, params string[] members)
            {
                if (compilation.GetTypeByMetadataName(name) is { } type)
                {
                    rules[type] = (rule, members);
                }
            }

            Add("System.DateTime", CLOCK, "Now", "UtcNow", "Today");
            Add("System.DateTimeOffset", CLOCK, "Now", "UtcNow");
            Add("System.Environment", CLOCK, "TickCount", "TickCount64");
            Add("System.Diagnostics.Stopwatch", CLOCK, "StartNew", "GetTimestamp", "GetElapsedTime", "Elapsed", "ElapsedTicks", "ElapsedMilliseconds", "Frequency");
            Add("System.TimeProvider", CLOCK, "System", "GetUtcNow", "GetLocalNow", "GetTimestamp");
            Add("UnityEngine.Time", CLOCK);

            Add("System.Guid", RANDOM, "NewGuid", "CreateVersion7");
            Add("System.Random", RANDOM, ".ctor", "Shared", "Next", "NextInt64", "NextDouble", "NextSingle", "NextBytes", "Shuffle", "GetItems");
            Add("UnityEngine.Random", RANDOM);
            // 컬렉션 키로 사용하는 곳은 그대로 두고 해시를 값으로 꺼내는 코드만 검사한다.
            foreach (string name in new[]
            {
                "System.String", "System.StringComparer",
                "System.Runtime.CompilerServices.RuntimeHelpers", "System.Collections.IStructuralEquatable",
                "System.Collections.IEqualityComparer", "System.Collections.Generic.IEqualityComparer`1",
                "System.Collections.Generic.EqualityComparer`1"
            })
            {
                Add(name, HASH, "GetHashCode");
            }
            Add("System.HashCode", HASH, "Combine", "ToHashCode");

            foreach (string type in DeterminismRules.MathTypes)
            {
                Add(type, MATH);
            }

            foreach (string name in new[] { "Physics", "Physics2D", "PhysicsScene", "PhysicsScene2D",
                "Rigidbody", "Rigidbody2D", "Collider", "Collider2D", "CharacterController" })
            {
                Add("UnityEngine." + name, PHYSICS);
            }
            Add("System.Threading.Tasks.Task", SCHEDULING, "Run", "Delay", "Yield", "WhenAny", "WaitAny", "ContinueWith");
            Add("System.Threading.Tasks.Task`1", SCHEDULING, "ContinueWith");
            Add("System.Threading.Tasks.TaskFactory", SCHEDULING, "StartNew", "ContinueWhenAny");
            Add("System.Threading.Tasks.TaskFactory`1", SCHEDULING, "StartNew", "ContinueWhenAny");
            Add("System.Threading.Tasks.Parallel", SCHEDULING, "Invoke", "For", "ForEach", "ForEachAsync");
            Add("System.Threading.ThreadPool", SCHEDULING, "QueueUserWorkItem", "UnsafeQueueUserWorkItem");
            Add("System.Threading.Thread", SCHEDULING, "Start", "Sleep", "Yield");

            start.RegisterOperationAction(context =>
            {
                // await Task.Delay(...)는 호출 쪽에서 한 번만 보고한다.
                var awaited = (IAwaitOperation)context.Operation;
                if (awaited.Operation is IInvocationOperation call &&
                    rules.TryGetValue(call.TargetMethod.ContainingType.OriginalDefinition, out var rule) &&
                    rule.Rule == SCHEDULING && rule.Members.Contains(call.TargetMethod.Name))
                {
                    return;
                }
                context.ReportDiagnostic(Diagnostic.Create(SCHEDULING, awaited.Syntax.GetFirstToken().GetLocation(), "await"));
            }, OperationKind.Await);

            RegisterIterationCheck(start);
            start.RegisterOperationAction(context =>
            {
                ISymbol? symbol = Target(context.Operation);

                var type = symbol?.ContainingType;
                string? name = symbol?.Name;
                // Math.Sin(dynamicValue)처럼 수신 타입만 확실한 경우에도 조용히 통과시키지 않는다.
                if (context.Operation is IDynamicMemberReferenceOperation dynamicMember)
                {
                    type = (dynamicMember.ContainingType ?? dynamicMember.Instance?.Type) as INamedTypeSymbol;
                    name = dynamicMember.MemberName;
                }
                if (type == null || name == null)
                {
                    return;
                }
                DiagnosticDescriptor descriptor;
                if (symbol is IMethodSymbol hash && (IsObjectHash(hash) || IsComparerHash(hash)))
                {
                    descriptor = HASH;
                }
                else if (rules.TryGetValue(type.OriginalDefinition, out var rule)
                    && !(rule.Rule == PHYSICS && symbol is IFieldSymbol { IsConst: true })
                    && (rule.Members.Length > 0 ? rule.Members.Contains(name) : rule.Rule != MATH || DeterminismRules.IsPlatformMath(type, name)))
                {
                    descriptor = rule.Rule;
                }
                else if (UnityRules.IsBlocked(compilation, type, symbol, name) && !IsHarmlessUnityUse(context.Operation))
                {
                    descriptor = UNITY;
                }
                else
                {
                    return;
                }

                // 딕셔너리 키가 자기 해시를 만드는 곳이다. 그 해시를 규칙에서 꺼내 쓰는 호출은 따로 잡는다.
                if (descriptor == HASH && context.ContainingSymbol is IMethodSymbol owner &&
                    (IsObjectHash(owner) || IsComparerHash(owner)))
                {
                    return;
                }

                // new Random().Next()처럼 한 식에서 난수원을 만들고 바로 뽑으면 생성한 곳만 표시한다.
                if (descriptor == RANDOM && context.Operation is IInvocationOperation callSite &&
                    (callSite.Instance is IObjectCreationOperation created && SymbolEqualityComparer.Default.Equals(created.Type, type)
                     || callSite.Instance is IPropertyReferenceOperation { Property.Name: "Shared" } shared &&
                        SymbolEqualityComparer.Default.Equals(shared.Property.ContainingType, type)))
                {
                    return;
                }

                // nameof는 이름만 가져오고 실제로 값을 읽지 않는다.
                for (IOperation? parent = context.Operation.Parent; parent != null; parent = parent.Parent)
                {
                    if (parent.Kind == OperationKind.NameOf)
                    {
                        return;
                    }
                }

                if (preview && descriptor == MATH && context.Operation.Syntax is ExpressionSyntax node &&
                    context.Operation.SemanticModel is { } model &&
                    MathCall.Replace(model, node, node, context.CancellationToken) != null)
                {
                    descriptor = PREVIEW;
                }
                string member = name == ".ctor" ? type.Name : type.Name + "." + name;
                context.ReportDiagnostic(Diagnostic.Create(descriptor, context.Operation.Syntax.GetLocation(), member));
            }, OperationKind.Invocation, OperationKind.MethodReference, OperationKind.ObjectCreation, OperationKind.PropertyReference,
                OperationKind.FieldReference, OperationKind.EventReference, OperationKind.DynamicMemberReference);

            // [SerializeField] 같은 표시와 ScriptableObject를 물려받은 생성자는 규칙을 실행할 때 엔진의 값을 읽지 않는다.
            // Camera.main.transform.position처럼 이어 쓴 식은 처음 Unity에 들어간 곳만 표시한다.
            bool IsHarmlessUnityUse(IOperation operation)
            {
                IOperation? instance = operation switch
                {
                    IInvocationOperation call => call.Instance,
                    IMemberReferenceOperation member => member.Instance,
                    _ => null
                };
                while (instance is IConversionOperation conversion)
                {
                    instance = conversion.Operand;
                }
                return operation is IInvocationOperation { TargetMethod.MethodKind: MethodKind.Constructor } ||
                    operation.Syntax.FirstAncestorOrSelf<AttributeSyntax>() != null ||
                    (instance != null && Target(instance) is { ContainingType: { } type } target &&
                        (UnityRules.IsBlocked(compilation, type, target, target.Name) ||
                         (rules.TryGetValue(type.OriginalDefinition, out var rule) && rule.Rule == PHYSICS)));
            }
        });
    }

    private static ISymbol? Target(IOperation operation) => operation switch
    {
        IInvocationOperation call => call.TargetMethod,
        IObjectCreationOperation creation => creation.Constructor,
        IMemberReferenceOperation member => member.Member,
        _ => null
    };

    private static SpecialType UnderlyingType(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0].SpecialType
            : type?.SpecialType ?? SpecialType.None;

    // 튜플, 레코드, 익명 타입을 하나씩 열거하면 사용자 타입에서 같은 누락이 생긴다.
    // 정수 키를 직접 쓰는 기존 규칙은 유지하고 나머지는 object.GetHashCode의 재정의까지 검사한다.
    private static bool IsObjectHash(IMethodSymbol method)
    {
        if (method.Name != "GetHashCode" || method.IsStatic || method.Parameters.Length != 0 ||
            UnderlyingType(method.ContainingType) is SpecialType.System_Byte or SpecialType.System_SByte or
                SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
                SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Boolean or SpecialType.System_Char)
        {
            return false;
        }
        while (method.OverriddenMethod is { } parent)
        {
            method = parent;
        }
        return method.ContainingType.SpecialType == SpecialType.System_Object;
    }

    // 명시적으로 구현한 메서드는 이름 앞에 인터페이스가 붙으므로 이름 대신 구현 관계로 찾는다.
    private static bool IsComparerHash(IMethodSymbol method) =>
        !method.IsStatic && method.Parameters.Length == 1 && method.Name.EndsWith("GetHashCode", System.StringComparison.Ordinal) &&
        method.ContainingType.AllInterfaces.Where(i => i.Name == "IEqualityComparer")
            .SelectMany(i => i.GetMembers("GetHashCode"))
            .Any(m => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(m), method));

    private static void RegisterIterationCheck(CompilationStartAnalysisContext start)
    {
        var unordered = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (string name in new[] { "Dictionary`2", "Dictionary`2+KeyCollection", "Dictionary`2+ValueCollection", "HashSet`1" })
        {
            if (start.Compilation.GetTypeByMetadataName("System.Collections.Generic." + name) is { } type)
            {
                unordered.Add(type);
            }
        }

        var enumerable = start.Compilation.GetTypeByMetadataName("System.Linq.Enumerable");

        // 확장 메서드와 Enumerable.First(source: ...)가 같은 대상을 가리키도록 매개변수 위치로 찾는다.
        IOperation? Source(IInvocationOperation call)
        {
            if (enumerable == null || !SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, enumerable))
            {
                return null;
            }
            return call.Instance ?? call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value;
        }

        start.RegisterOperationAction(context =>
        {
            IOperation? source = context.Operation switch
            {
                IForEachLoopOperation loop => loop.Collection,
                IInvocationOperation call when call.TargetMethod.Name is "Sum" or "Average" &&
                    UnderlyingType(call.Type) is SpecialType.System_Single or SpecialType.System_Double => Source(call),
                IInvocationOperation call when call.TargetMethod.Name is
                    "First" or "FirstOrDefault" or "Last" or "LastOrDefault" or "ElementAt" or "ElementAtOrDefault" or
                    "MinBy" or "MaxBy" or "Aggregate" or "Take" or "Skip" or "TakeLast" or "SkipLast" or
                    "TakeWhile" or "SkipWhile" or "ToArray" or "ToList" or "Chunk" => Source(call),
                _ => null
            };

            var use = source?.Syntax.GetLocation();
            // OrderBy 하나로는 동점일 때 입력 순서가 남는다. ThenBy까지 명시하면 키의 고유성은 게임에서 검사한다.
            while (source != null)
            {
                if (source is IConversionOperation { OperatorMethod: null } conversion)
                {
                    source = conversion.Operand;
                    continue;
                }
                if (source.Type?.OriginalDefinition is INamedTypeSymbol type && unordered.Contains(type))
                {
                    context.ReportDiagnostic(Diagnostic.Create(ORDER, use, type.Name));
                    break;
                }
                if (source is ITranslatedQueryOperation query)
                {
                    source = query.Operation;
                    continue;
                }
                // 한 문장씩 나눠 쓴 쿼리도 초기식까지 확인한다. 같은 파일에서 앞선 선언만 따라간다.
                if (source is ILocalReferenceOperation local && local.Local.DeclaringSyntaxReferences.Length == 1 &&
                    local.Local.DeclaringSyntaxReferences[0].GetSyntax(context.CancellationToken)
                        is VariableDeclaratorSyntax { Initializer.Value: var value } &&
                    value.SyntaxTree == local.Syntax.SyntaxTree && value.Span.End <= local.Syntax.SpanStart)
                {
                    source = local.SemanticModel?.GetOperation(value, context.CancellationToken);
                    continue;
                }
                if (source is IInvocationOperation step && step.TargetMethod.Name is
                    "Where" or "Select" or "Cast" or "OfType" or "AsEnumerable" or "Reverse" or
                    "Order" or "OrderDescending" or "OrderBy" or "OrderByDescending" or "Distinct" or "DistinctBy")
                {
                    source = Source(step);
                    continue;
                }

                break;
            }
        }, OperationKind.Loop, OperationKind.Invocation);
    }
}
