using System;
using System.Collections.Generic;
using System.IO;

namespace DeterministicLockstep;

internal enum EMessage : byte
{
    // 양쪽 모두
    Ping,
    Note,

    // 친구가 방장에게
    Hello,
    Card,
    Answer,
    Ready,
    Input,
    Checksum,
    Quit,
    Rejoin,

    // 방장이 친구에게
    Refused,
    Roster,
    Call,
    Start,
    Turn,
    History,
    Desync,
    Closed,
    End
}

/// <summary>
/// 한 틱에 한 자리에서 일어난 일이다.
/// </summary>
/// <param name="Input">입력을 바꾼 바이트다. 비어 있으면(null) 그 자리의 사람이 나갔거나 돌아온 것이다</param>
/// <param name="IsReturn">끊겼던 사람이 돌아왔다. 이때는 입력이 없다</param>
internal readonly record struct TurnItem(int Seat, byte[]? Input, bool IsReturn = false);

/// <summary>
/// 메시지를 바이트로 바꾸고 되돌린다. 읽은 값은 믿지 않고 하나씩 확인한다.
/// </summary>
internal static class Message
{
    public const int MAX_INPUT_BYTES = 1024;

    /// <summary>
    /// 메시지 하나에 담는 입력 수다. 더 많으면 나눠 보낸다.
    /// </summary>
    public const int MAX_INPUTS = 256;

    internal const int MAX_BYTES = 1 << 20;
    private const ushort LEAVE = ushort.MaxValue;
    private const ushort RETURN = ushort.MaxValue - 1;

    public static readonly byte[] Ping = Write(EMessage.Ping);

    public static byte[] Write(EMessage type, Action<BinaryWriter>? body = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)type);
        body?.Invoke(writer);
        writer.Flush();
        return stream.ToArray();
    }

    public static EMessage Open(byte[] message, out BinaryReader body)
    {
        body = new BinaryReader(new MemoryStream(message, writable: false));
        return message.Length > 0 && message[0] <= (byte)EMessage.End ? (EMessage)body.ReadByte() : throw new BadMessageException("모르는 메시지다.");
    }

    public static void WriteBytes(BinaryWriter writer, byte[] bytes)
    {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    public static byte[] ReadBytes(BinaryReader reader, int limit = MAX_BYTES) => ReadBytes(reader, reader.ReadInt32(), limit);

    public static void WriteKey(BinaryWriter writer, Guid key) => writer.Write(key.ToByteArray());

    public static Guid ReadKey(BinaryReader reader)
    {
        const int KEY_BYTES = 16;

        byte[] bytes = reader.ReadBytes(KEY_BYTES);
        return bytes.Length == KEY_BYTES ? new Guid(bytes) : throw new BadMessageException("중간에 잘렸다.");
    }

    /// <summary>
    /// <see cref="WriteTurn"/>이 쓰는 바이트 수다.
    /// </summary>
    public static int GetTurnSize(TurnItem[] items)
    {
        const int ITEM_HEADER = sizeof(byte) + sizeof(ushort);

        int size = sizeof(ushort);
        foreach (TurnItem item in items)
        {
            size += ITEM_HEADER + (item.Input?.Length ?? 0);
        }

        return size;
    }

    public static void WriteTurn(BinaryWriter writer, TurnItem[] items)
    {
        writer.Write((ushort)items.Length);
        foreach (TurnItem item in items)
        {
            writer.Write((byte)item.Seat);
            writer.Write((ushort)(item.Input?.Length ?? (item.IsReturn ? RETURN : LEAVE)));
            if (item.Input != null)
            {
                writer.Write(item.Input);
            }
        }
    }

    public static TurnItem[] ReadTurn(BinaryReader reader, int seatCount)
    {
        int count = reader.ReadUInt16();
        if (count == 0)
        {
            return [];
        }

        var items = new List<TurnItem>();
        for (int index = 0; index < count; index++)
        {
            int seat = reader.ReadByte();
            int length = reader.ReadUInt16();
            byte[]? input = length is LEAVE or RETURN ? null : ReadBytes(reader, length, MAX_INPUT_BYTES);
            items.Add(seat < seatCount ? new TurnItem(seat, input, length == RETURN) : throw new BadMessageException("없는 자리다."));
        }

        return items.ToArray();
    }

    public static T ReadEnum<T>(BinaryReader reader) where T : struct, Enum
    {
        var value = (T)Enum.ToObject(typeof(T), reader.ReadByte());
        return Enum.IsDefined(typeof(T), value) ? value : throw new BadMessageException("없는 값이다.");
    }

    // 잘못된 길이를 받고 메모리를 통째로 잡는 일을 막는다.
    private static byte[] ReadBytes(BinaryReader reader, int length, int limit)
    {
        byte[] bytes = length >= 0 && length <= limit ? reader.ReadBytes(length) : throw new BadMessageException("너무 길다.");
        return bytes.Length == length ? bytes : throw new BadMessageException("중간에 잘렸다.");
    }
}
