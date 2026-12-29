namespace DeterministicLockstep.Determinism;

/// <summary>
/// 실수 하나당 32비트를 쓰는 규칙용 수학 함수다. 입력을 float로 받은 뒤 공통 계산 결과를 float로 한 번 반올림한다.
/// StableMath와 이름을 나눠 기존에 정수를 넘기던 코드의 반환 타입을 유지한다.
/// </summary>
public static class StableMathF
{
    public static float Sin(float radians) => (float)StableMath.Sin(radians);
    public static float Cos(float radians) => (float)StableMath.Cos(radians);
    public static float Atan2(float y, float x) => (float)StableMath.Atan2(y, x);
    public static float Exp(float value) => (float)StableMath.Exp(value);
    public static float Log(float value) => (float)StableMath.Log(value);
    public static float Pow(float value, float exponent) => (float)StableMath.Pow(value, exponent);

    /// <inheritdoc cref="StableMath.Lerp"/>
    public static float Lerp(float start, float end, float amount) => (float)StableMath.Lerp(start, end, amount);
}
