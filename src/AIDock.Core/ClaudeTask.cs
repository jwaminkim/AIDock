namespace AIDock.Core;

/// <summary>화면에 보여줄 순서대로 적는다.</summary>
public enum TaskState
{
    /// <summary>작업 중이거나 답을 기다리던 중에 터미널이 꺼졌다.</summary>
    Stopped,
    WaitingApproval,
    WaitingAnswer,
    /// <summary>작업이 끝났고 사용자가 아직 확인하지 않았다.</summary>
    Done,
    Running,
    /// <summary>켜져 있지만 확인할 것이 없다.</summary>
    Open,
}

/// <param name="Since">지금 상태가 된 시각</param>
public sealed record ClaudeTask(string SessionId, string Directory, int ProcessId, TaskState State, DateTimeOffset Since)
{
    public bool IsLive => State != TaskState.Stopped;
    public bool IsWaiting => State is TaskState.WaitingApproval or TaskState.WaitingAnswer;
}
