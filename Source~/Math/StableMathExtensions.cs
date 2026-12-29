namespace DeterministicLockstep.Determinism;

/// <summary>
/// StableMath를 값 뒤에 이어 쓴다. DT를 붙여 두면 자동 완성에서 어느 기기에서나 결과가 같은 함수만 모인다.
/// Atan2는 y와 x 중 무엇을 앞에 쓰는지 헷갈리므로 넣지 않는다.
/// </summary>
public static class StableMathExtensions
{
    public static double DTSin(this double radians) => StableMath.Sin(radians);
    public static double DTCos(this double radians) => StableMath.Cos(radians);
    public static double DTExp(this double value) => StableMath.Exp(value);
    public static double DTLog(this double value) => StableMath.Log(value);
    public static double DTPow(this double value, double exponent) => StableMath.Pow(value, exponent);

    /// <inheritdoc cref="StableMath.Lerp"/>
    public static double DTLerp(this double start, double end, double amount) => StableMath.Lerp(start, end, amount);

    public static float DTSin(this float radians) => StableMathF.Sin(radians);
    public static float DTCos(this float radians) => StableMathF.Cos(radians);
    public static float DTExp(this float value) => StableMathF.Exp(value);
    public static float DTLog(this float value) => StableMathF.Log(value);
    public static float DTPow(this float value, float exponent) => StableMathF.Pow(value, exponent);

    /// <inheritdoc cref="StableMath.Lerp"/>
    public static float DTLerp(this float start, float end, float amount) => StableMathF.Lerp(start, end, amount);
}
