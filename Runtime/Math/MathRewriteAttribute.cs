using System;
using System.ComponentModel;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 빌드할 때 수학 함수를 바꾼 규칙 어셈블리라는 표시다. 빌드 도구가 붙이므로 직접 쓰지 않는다.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class MathRewriteAttribute : Attribute
{
    public int Version { get; }

    public MathRewriteAttribute(int version) => Version = version;
}
