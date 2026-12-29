using System;
using System.Reflection;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 게임 버전에 수학 함수의 버전과 규칙의 자동 치환 설정을 섞는다. 어느 하나라도 다르면 값이 달라진다.
/// </summary>
public static class DeterminismVersion
{
    /// <summary>
    /// 방과 리플레이에 넘길 버전을 만든다. 규칙이나 표가 바뀌었는지는 모르므로 gameVersion은 게임이 계속 관리한다.
    /// </summary>
    /// <param name="gameVersion">규칙 번호와 표를 줄인 값</param>
    /// <param name="rules">[assembly: Deterministic]을 붙인 규칙 어셈블리 전부. 언제나 같은 순서로 넘긴다</param>
    public static ulong Combine(ulong gameVersion, params Assembly[] rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Length == 0)
        {
            throw new ArgumentException("규칙 어셈블리를 하나 이상 넘겨야 합니다.", nameof(rules));
        }

        var log = new StateLog(1);
        log.Begin(0);
        log.Add("game", gameVersion);
        log.Add("math", StableMath.VERSION);
        foreach (Assembly assembly in rules)
        {
            // 화면 어셈블리를 잘못 넘기면 치환 설정이 달라도 늘 같은 값이 나온다.
            if (assembly.GetCustomAttribute<DeterministicAttribute>() == null)
            {
                throw new ArgumentException($"{assembly.GetName().Name}에 [assembly: Deterministic]이 없습니다.", nameof(rules));
            }

            log.Add("rewrite", assembly.GetCustomAttribute<MathRewriteAttribute>()?.Version ?? 0);
        }

        return log.End();
    }
}
