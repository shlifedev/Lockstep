using System;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace DeterministicLockstep;

/// <summary>
/// 주소로 바로 잇는 줄이다. 메시지마다 앞에 길이를 붙여 보낸다.
/// </summary>
public sealed class TcpLink : ILink
{
    // 이보다 큰 메시지는 없다. 잘못된 길이를 받고 메모리를 통째로 잡는 일을 막는다.
    private const int MAX_MESSAGE = 1 << 22;
    private const int HEADER = sizeof(int);

    private readonly Socket _socket;
    private byte[] _incoming = new byte[4096];
    private int _incomingCount;
    private byte[] _outgoing = new byte[4096];
    private int _outgoingCount;

    public bool IsOpen { get; private set; } = true;

    internal TcpLink(Socket socket)
    {
        _socket = socket;
        _socket.Blocking = false;
        _socket.NoDelay = true; // 작은 입력을 모아서 보내느라 늦어지지 않게 한다.
    }

    /// <summary>
    /// 이어지지 않으면 SocketException이나 TimeoutException을 던진다.
    /// </summary>
    public static async Task<TcpLink> ConnectAsync(IPAddress address, int port)
    {
        const int TIMEOUT_MILLISECONDS = 4000;

        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            Task connecting = socket.ConnectAsync(address, port);
            if (await Task.WhenAny(connecting, Task.Delay(TIMEOUT_MILLISECONDS)) != connecting)
            {
                throw new TimeoutException("상대가 대답하지 않습니다.");
            }

            await connecting;
            return new TcpLink(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Send(byte[] message)
    {
        if (!IsOpen)
        {
            return;
        }

        Reserve(ref _outgoing, _outgoingCount + HEADER + message.Length);
        BinaryPrimitives.WriteInt32LittleEndian(_outgoing.AsSpan(_outgoingCount), message.Length);
        message.CopyTo(_outgoing, _outgoingCount + HEADER);
        _outgoingCount += HEADER + message.Length;
        Flush();
    }

    public bool TryReceive([NotNullWhen(true)] out byte[]? message)
    {
        Flush();
        Fill();
        message = null;
        if (_incomingCount < HEADER)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(_incoming);
        if (length is < 0 or > MAX_MESSAGE)
        {
            Close();
            _incomingCount = 0;
            return false;
        }

        if (_incomingCount < HEADER + length)
        {
            return false;
        }

        message = _incoming.AsSpan(HEADER, length).ToArray();
        _incomingCount -= HEADER + length;
        Buffer.BlockCopy(_incoming, HEADER + length, _incoming, 0, _incomingCount);
        return true;
    }

    public void Dispose()
    {
        Flush();
        Close();
    }

    // 상대가 받는 속도보다 빨리 보내면 소켓이 꽉 찬다. 남은 것은 다음에 이어서 보낸다.
    private void Flush()
    {
        while (IsOpen && _outgoingCount > 0)
        {
            int sent = _socket.Send(_outgoing, 0, _outgoingCount, SocketFlags.None, out SocketError error);
            if (Check(error) && sent > 0)
            {
                _outgoingCount -= sent;
                Buffer.BlockCopy(_outgoing, sent, _outgoing, 0, _outgoingCount);
            }
            else
            {
                return;
            }
        }
    }

    private void Fill()
    {
        const int CHUNK = 4096;

        while (IsOpen)
        {
            Reserve(ref _incoming, _incomingCount + CHUNK);
            int received = _socket.Receive(_incoming, _incomingCount, CHUNK, SocketFlags.None, out SocketError error);
            if (!Check(error))
            {
                return;
            }

            if (received == 0)
            {
                Close(); // 상대가 끊었다.
                return;
            }

            _incomingCount += received;
        }
    }

    private bool Check(SocketError error)
    {
        if (error is not (SocketError.Success or SocketError.WouldBlock))
        {
            Close();
        }

        return error == SocketError.Success;
    }

    private void Close()
    {
        if (IsOpen)
        {
            IsOpen = false;
            _socket.Dispose();
        }
    }

    private static void Reserve(ref byte[] buffer, int size)
    {
        if (buffer.Length < size)
        {
            Array.Resize(ref buffer, Math.Max(size, buffer.Length * 2));
        }
    }
}

/// <summary>
/// 정해진 포트로 들어오는 사람을 받는다.
/// </summary>
public sealed class TcpLinkListener : ILinkListener
{
    private const int BACKLOG = 4;

    private readonly Socket _socket;

    /// <summary>
    /// 실제로 연 포트다. 0으로 열었으면 비어 있는 포트가 골라진다.
    /// </summary>
    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    /// <param name="address">Loopback이면 이 컴퓨터에서 켠 게임만 들어온다</param>
    public TcpLinkListener(IPAddress address, int port)
    {
        _socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            _socket.Bind(new IPEndPoint(address, port));
            _socket.Listen(BACKLOG);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    public bool TryAccept([NotNullWhen(true)] out ILink? link)
    {
        try
        {
            link = _socket.Poll(0, SelectMode.SelectRead) ? new TcpLink(_socket.Accept()) : null;
        }
        catch (SocketException)
        {
            link = null; // 받기 직전에 상대가 끊었다.
        }

        return link != null;
    }

    public void Dispose() => _socket.Dispose();
}
