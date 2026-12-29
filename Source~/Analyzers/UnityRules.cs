using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace DeterministicLockstep.Analyzers;

/// <summary>
/// 규칙에서 써도 되는 Unity API다. 여기에 없으면 막으므로 엔진에 새로 생긴 함수도 확인하기 전에는 통과하지 않는다.
/// Unity 6000.3과 7000.0의 DLL에서 네이티브 코드, 플랫폼 수학 함수, 전역 상태를 부르지 않는 것만 골랐다.
/// </summary>
internal static class UnityRules
{
    private static readonly Dictionary<string, HashSet<string>> ALLOWED = new()
    {
        // Epsilon과 Approximately는 아주 작은 수를 0으로 만드는 CPU에서 값이 다르다.
        ["UnityEngine.Mathf"] = Names("Abs Ceil CeilToInt Clamp Clamp01 ClosestPowerOfTwo DeltaAngle Floor FloorToInt InverseLerp IsPowerOfTwo " +
            "Lerp LerpAngle LerpUnclamped Max Min MoveTowards MoveTowardsAngle NextPowerOfTwo PingPong Repeat Round RoundToInt Sign SmoothStep Sqrt"),
        ["UnityEngine.Vector2"] = Names("x y zero one up down left right positiveInfinity negativeInfinity magnitude normalized sqrMagnitude " +
            "ClampMagnitude Distance Dot Lerp LerpUnclamped Max Min MoveTowards Normalize Perpendicular Reflect Scale Set SqrMagnitude"),
        ["UnityEngine.Vector3"] = Names("x y z zero one up down left right forward back positiveInfinity negativeInfinity magnitude normalized sqrMagnitude " +
            "ClampMagnitude Cross Distance Dot Lerp LerpUnclamped Magnitude Max Min MoveTowards Normalize Reflect Scale Set SqrMagnitude"),
        ["UnityEngine.Vector4"] = Names("x y z w zero one positiveInfinity negativeInfinity magnitude normalized sqrMagnitude " +
            "Distance Dot Lerp LerpUnclamped Magnitude Max Min MoveTowards Normalize Project Scale Set SqrMagnitude"),
        ["UnityEngine.Vector2Int"] = Names("x y zero one up down left right magnitude sqrMagnitude CeilToInt Clamp Distance FloorToInt Max Min RoundToInt Scale Set"),
        ["UnityEngine.Vector3Int"] = Names("x y z zero one up down left right forward back magnitude sqrMagnitude CeilToInt Clamp Distance FloorToInt Max Min RoundToInt Scale Set"),
        // 각도로 만들거나 보간하는 함수는 네이티브 코드다.
        ["UnityEngine.Quaternion"] = Names("x y z w identity Dot Set"),
        ["UnityEngine.Rect"] = Names("x y width height center max min position size xMax xMin yMax yMin zero Contains MinMaxRect NormalizedToPoint Overlaps PointToNormalized Set"),
        ["UnityEngine.RectInt"] = Names("x y width height center max min position size xMax xMin yMax yMin zero allPositionsWithin ClampToBounds Contains Overlaps SetMinMax"),
        ["UnityEngine.Bounds"] = Names("center extents max min size Encapsulate Expand Intersects SetMinMax"),
        ["UnityEngine.BoundsInt"] = Names("x y z center max min position size xMax xMin yMax yMin zMax zMin allPositionsWithin ClampToBounds Contains SetMinMax"),
        // 판정에 값을 돌려주지 않는다.
        ["UnityEngine.Debug"] = Names("Assert AssertFormat Log LogAssertion LogError LogErrorFormat LogException LogFormat LogWarning LogWarningFormat"),
        // mad는 Burst가 한 번에 계산할 수 있어서 뺀다.
        ["Unity.Mathematics.math"] = Names("abs all any asdouble asfloat asint aslong asuint asulong bitmask bool2 bool3 bool4 ceil ceillog2 ceilpow2 chgsign clamp " +
            "cmax cmin countbits cross csum degrees distance distancesq dot double2 double3 double4 float2 float3 float4 floor floorlog2 fmod frac hash int2 int3 int4 " +
            "isfinite isinf isnan ispow2 length lengthsq lerp lzcnt max min modf mul normalize normalizesafe project projectsafe radians rcp reflect remap reversebits rol ror " +
            "round rsqrt saturate select sign smoothstep sqrt square step trunc tzcnt uint2 uint3 uint4 unlerp")
    };

    private static readonly HashSet<string> MATH_VECTORS =
        Names("bool2 bool3 bool4 int2 int3 int4 uint2 uint3 uint4 float2 float3 float4 double2 double3 double4");

    /// <summary>
    /// 확인하지 않은 Unity API인지 본다. 상수와 enum 값, 대리자 호출, 게임이 직접 만든 형식은 막지 않는다.
    /// </summary>
    internal static bool IsBlocked(Compilation compilation, INamedTypeSymbol type, ISymbol? member, string name)
    {
        if (!IsUnity(type.ContainingNamespace) || type.TypeKind == TypeKind.Delegate || member is IFieldSymbol { IsConst: true } ||
            SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        if (type.ContainingNamespace.Name == "Mathematics" && MATH_VECTORS.Contains(type.Name))
        {
            return false;
        }

        // default(Vector3)는 되고 new Vector3(1, 2, 3)은 안 되는 식으로 갈리지 않게 값 형식의 생성자와 인덱서는 함께 허용한다.
        return !ALLOWED.TryGetValue(type.ToDisplayString(), out HashSet<string>? names) ||
            !(names.Contains(name) || name is ".ctor" or "this[]" or "Equals" or "ToString");
    }

    private static bool IsUnity(INamespaceSymbol? space)
    {
        string child = "";
        for (; space is { IsGlobalNamespace: false }; space = space.ContainingNamespace)
        {
            if (space.ContainingNamespace.IsGlobalNamespace)
            {
                return space.Name == "UnityEngine" || (space.Name == "Unity" && child == "Mathematics");
            }

            child = space.Name;
        }

        return false;
    }

    private static HashSet<string> Names(string names) => new(names.Split(' '), StringComparer.Ordinal);
}
