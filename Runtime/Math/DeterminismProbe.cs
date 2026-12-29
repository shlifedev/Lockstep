using System;
using DeterministicLockstep.Randomness;

namespace DeterministicLockstep.Determinism;

/// <summary>
/// 방에 들어가기 전에 같은 짧은 계산을 실행해 기기마다 결과가 달라지는지 비교한다.
/// 게임 규칙과 표의 버전, 실제 판의 체크섬 검사는 별도로 유지해야 한다.
/// </summary>
public static class DeterminismProbe
{
    /// <summary>
    /// 같은 시드에서 64틱을 돌리고 매 틱의 결과를 누적한다. 실제 게임의 난수나 시계에는 접근하지 않는다.
    /// 게임 규칙을 실행할 환경에서 한 번 호출해 RoomOptions.Probe에 넘긴다.
    /// </summary>
    public static ulong Measure()
    {
        var random = new Pcg32(701);
        var log = new StateLog(1);
        ulong digest = 0;
        double x = 1;
        double y = 0;

        // 입력과 상수가 바뀌면 이전 기기와 결과가 달라진다. 변경할 때는 기준 기록도 다시 검증한다.
        for (int tick = 0; tick < 64; tick++)
        {
            double turn = (random.NextInt(8192) - 4096) / 1024.0;
            double scale = 0.25 + random.NextInt(4096) / 2048.0;
            double angle = StableMath.Atan2(y, x) + turn;
            double speed = StableMath.Pow(scale, 1.375);
            x += StableMath.Cos(angle) * speed;
            y += StableMath.Sin(angle) * speed;

            log.Begin(tick);
            log.Add("previous", digest);
            log.Add("random", random.State);
            log.Add("angle", angle);
            log.Add("speed", speed);
            log.Add("x", x);
            log.Add("y", y);
            log.Add("distance", Math.Sqrt((x * x) + (y * y)));
            log.Add("decay", StableMath.Exp(-scale));
            log.Add("log", StableMath.Log(scale));
            digest = log.End();
        }

        return digest;
    }
}
