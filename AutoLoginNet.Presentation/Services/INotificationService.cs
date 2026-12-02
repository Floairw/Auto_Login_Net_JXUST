namespace AutoLoginNet.Presentation.Services;

/// <summary>通知级别，决定气泡图标。</summary>
public enum NotificationLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// 后台结果通知。抽成接口是为了让视图模型不直接依赖具体实现，便于单元测试注入假实现。
/// </summary>
public interface INotificationService
{
    /// <summary>弹一条通知；通知不可用时静默失败，绝不抛出。</summary>
    void Notify(string title, string message, NotificationLevel level = NotificationLevel.Info);
}
