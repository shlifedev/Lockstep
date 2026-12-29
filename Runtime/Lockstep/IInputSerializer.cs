using System;
using System.IO;

namespace DeterministicLockstep;

/// <summary>
/// 입력을 바이트로 바꾸고 되돌린다.
/// </summary>
public interface IInputSerializer<TInput>
{
    void Write(BinaryWriter writer, in TInput input);

    /// <summary>
    /// 없는 버튼처럼 약속과 다른 값이면 <see cref="BadMessageException"/>을 던진다. 그 입력은 모두가 똑같이 건너뛴다.
    /// </summary>
    TInput Read(BinaryReader reader);
}

/// <summary>
/// 받은 바이트가 약속과 다르다.
/// </summary>
public sealed class BadMessageException : Exception
{
    public BadMessageException(string message) : base(message)
    {
    }
}
