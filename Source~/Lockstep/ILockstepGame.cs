namespace DeterministicLockstep;

/// <summary>
/// 모두가 똑같이 계산하는 게임 한 판이다. 같은 시작 정보로 만들고 같은 입력을 같은 틱에 넣으면 어느 기기에서나 같은 상태가 되어야 한다.
/// 화면은 이 상태를 읽어 그리기만 한다.
/// </summary>
public interface ILockstepGame<TInput>
{
    /// <summary>
    /// 지금까지 돌린 틱 수다. 0에서 시작하고 <see cref="Step"/>마다 1씩 오른다.
    /// </summary>
    int Tick { get; }

    /// <summary>
    /// 다음 <see cref="Step"/>에 반영할 입력을 넣는다. 없는 칸이나 모자란 재화처럼 규칙에 안 맞는 입력은 게임이 무시한다.
    /// </summary>
    void Apply(int seat, in TInput input);

    /// <summary>
    /// 그 자리의 사람이 나갔다. 남은 모두에게 같은 틱에 불린다. 자동 전투로 돌릴지, 캐릭터를 없앨지는 게임이 정한다.
    /// </summary>
    void Leave(int seat);

    /// <summary>
    /// 끊겼던 그 자리의 사람이 돌아왔다. 모두에게 같은 틱에 불린다. 그 사이에 눌린 채로 남은 버튼은 게임이 비우고 조작을 돌려준다.
    /// </summary>
    void Return(int seat);

    void Step();

    /// <summary>
    /// 지금 상태를 숫자 하나로 줄인다. 이 값이 다르면 서로 다른 게임을 하고 있는 것이다.
    /// </summary>
    ulong GetChecksum();
}
