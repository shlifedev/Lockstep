using System;
using System.ComponentModel;
using System.IO;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 추적 빌드에서 현재 스레드가 계산한 수학 함수와 산술식의 결과를 비트로 기록한다.
/// 비교할 틱만 using으로 감싸고 같은 스레드에서 마친다. 출력 스트림은 호출자가 닫는다.
/// </summary>
// Unity의 Play 수명과 무관하다. 한 틱이 끝나면 Dispose가 그 스레드에서만 직전 기록기를 복원한다.
#pragma warning disable UAL0010, UAL0013
public sealed class DeterminismTrace : IDisposable
{
    [ThreadStatic]
    private static DeterminismTrace? _current;
#pragma warning restore UAL0010, UAL0013

    private readonly TextWriter _output;
    private readonly DeterminismTrace? _previous;
    private bool _disposed;

    public DeterminismTrace(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
        _previous = _current;
        _current = this;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_current != this)
        {
            throw new InvalidOperationException("추적을 시작한 스레드에서 안쪽 기록부터 닫으세요.");
        }
        _current = _previous;
        _disposed = true;
    }

    // 빌드 도구가 삽입하는 호출이다. 입력은 한 번만 계산하고 같은 타입과 비트로 돌려준다.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static float Record(float value, string site)
    {
        _current?._output.Write($"{site} f32 {BitConverter.SingleToInt32Bits(value):x8}\n");
        return value;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static double Record(double value, string site)
    {
        _current?._output.Write($"{site} f64 {BitConverter.DoubleToInt64Bits(value):x16}\n");
        return value;
    }
}
