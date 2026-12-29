using System;
using System.IO;

namespace DeterministicLockstep.Tests;

/// <summary>
/// 같은 파일과 게임을 .NET, NativeAOT, Unity Player에서 돌린다. 실행할 때는 기준 파일을 새로 만들지 않는다.
/// </summary>
public static class VillageReplay
{
    public const int TICKS = 600;
    public const ulong VERSION = 1;

    public static string Verify(Stream file)
    {
        TurnLog log = TurnLog.Load(file);
        if (log.Version != VERSION || log.EndTick != TICKS)
        {
            throw new InvalidDataException("기준 기록의 버전이나 길이가 다릅니다.");
        }

        var game = VillageGame.Create(log.Start);
        var replay = new ReplaySession<PlaceInput>(game, new PlaceSerializer(), log, checkInterval: 1);
        while (replay.TryStep())
        {
            if (replay.DivergedTick is { } tick)
            {
                using var state = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
                game.Log.TryWrite(tick, state);
                throw new InvalidDataException($"기준 기록과 {tick}틱에서 처음 달라졌습니다.\n{state}");
            }
        }

        // 모든 검사 틱을 포함해야 한다. 체크섬 자체가 빠진 파일은 DivergedTick만으로 구분할 수 없다.
        using var expected = new MemoryStream();
        using var actual = new MemoryStream();
        log.Save(expected);
        replay.Log.Save(actual);
        if (!expected.ToArray().AsSpan().SequenceEqual(actual.ToArray()))
        {
            throw new InvalidDataException("기준 파일과 재생한 기록의 입력 또는 검사 틱이 다릅니다.");
        }

        if (game.Tick != TICKS || game.Applied.Count == 0 || game.Departures.Count != 1 || game.Returns.Count != 1)
        {
            throw new InvalidDataException("입력이나 이탈·복귀 기록을 확인하세요.");
        }

        return FormattableString.Invariant($"tick={game.Tick} inputs={game.Applied.Count} left={game.Departures[0].Tick} back={game.Returns[0].Tick} checksum={game.GetChecksum():x16}");
    }
}
