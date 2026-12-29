using System;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 같은 입력을 넣으면 같은 결과가 나와야 하는 규칙 어셈블리에 붙인다.
/// DeterministicLockstep.Analyzers가 시간, 난수와 기기에 따라 값이 달라지는 호출을 검사한다.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class DeterministicAttribute : Attribute
{
}
