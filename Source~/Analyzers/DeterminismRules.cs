using System.Linq;
using Microsoft.CodeAnalysis;

namespace DeterministicLockstep.Analyzers;

// 분석기, IDE 수정 도구와 빌드 도구가 같은 어셈블리와 같은 함수를 찾아야 한다.
internal static class DeterminismRules
{
    internal const string MathId = "DLDET003";
    internal const string PreviewId = "DLDET006";
    internal const string Namespace = "DeterministicLockstep.Determinism";
    internal static readonly string[] MathTypes =
        ["System.Math", "System.MathF", "System.Double", "System.Single", "UnityEngine.Mathf"];

    internal static bool IsMarked(Compilation compilation)
    {
        var marker = compilation.GetTypeByMetadataName(Namespace + ".DeterministicAttribute");
        return marker?.ContainingAssembly.Name == "DeterministicLockstep.Determinism" &&
            compilation.Assembly.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker));
    }

    // 교체할 함수가 없는 경우에도 기존 오류를 유지한다. 특히 밑이 있는 Log와 Log(x)는 다른 연산이다.
    // double.Lerp와 Estimate 계열은 CPU에 따라 FMA나 근사 명령을 쓴다.
    // Mathf.Lerp는 일반 사칙연산이고 0~1로 자르므로 막지도 바꾸지도 않는다.
    internal static bool IsPlatformMath(ITypeSymbol type, string name) => name == "Lerp"
        ? type.SpecialType is SpecialType.System_Double or SpecialType.System_Single
        : ParameterCount(name) != 0 || name is
        "MultiplyAddEstimate" or "ReciprocalEstimate" or "ReciprocalSqrtEstimate" or
        "SinCos" or "Tan" or "Asin" or "Acos" or "Atan" or "Sinh" or "Cosh" or "Tanh" or
        "Asinh" or "Acosh" or "Atanh" or "Cbrt" or "Hypot" or "RootN" or
        "ExpM1" or "Exp2" or "Exp2M1" or "Exp10" or "Exp10M1" or
        "Log2" or "Log10" or "LogP1" or "Log2P1" or "Log10P1" or
        "SinPi" or "CosPi" or "SinCosPi" or "TanPi" or "AsinPi" or "AcosPi" or "AtanPi" or "Atan2Pi";

    internal static int ParameterCount(string name) => name switch
    {
        "Sin" or "Cos" or "Exp" or "Log" => 1,
        "Atan2" or "Pow" => 2,
        "Lerp" => 3,
        _ => 0
    };
}
