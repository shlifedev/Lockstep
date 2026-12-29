using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 처음 만날 때 서로 같은 게임인지 견준다.
/// </summary>
internal static class Handshake
{
    // 주고받는 모양이 바뀌면 올린다.
    private const int PROTOCOL = 3;

    public static void Write(BinaryWriter writer, RoomOptions options)
    {
        writer.Write(PROTOCOL);
        writer.Write(options.Version);
        writer.Write(options.TickRate);
        writer.Write(options.CheckInterval);
        writer.Write(options.Probe);
    }

    /// <summary>
    /// 같이 할 수 없으면 그 까닭을 돌려준다.
    /// </summary>
    public static ERoomNews? Check(BinaryReader reader, RoomOptions options)
    {
        // 통신 버전이 다르면 그 뒤에 무엇이 적혀 있는지도 모른다.
        if (reader.ReadInt32() != PROTOCOL
            || reader.ReadUInt64() != options.Version
            || reader.ReadInt32() != options.TickRate
            || reader.ReadInt32() != options.CheckInterval)
        {
            return ERoomNews.VersionMismatch;
        }

        return reader.ReadUInt64() == options.Probe ? null : ERoomNews.DeviceMismatch;
    }
}
