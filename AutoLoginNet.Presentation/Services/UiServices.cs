namespace AutoLoginNet.Presentation.Services;

/// <summary>主题模式：跟随系统 / 浅色 / 深色。</summary>
public enum ThemeMode
{
    System,
    Light,
    Dark,
}

/// <summary>
/// 确认与提示对话框。视图模型只依赖这个抽象，因此不需要 <c>XamlRoot</c> 之类的 WinUI 类型。
/// </summary>
public interface IDialogService
{
    /// <summary>
    /// 确认对话框；返回是否确认。
    /// <para>
    /// 窗口尚未就绪、已有对话框打开或对话框自身失败时同样返回 false：
    /// 调用方必须把它当作用户没确认，并保证状态文本里另有说明，不能只依赖弹窗。
    /// </para>
    /// </summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定");

    /// <summary>提示对话框；返回是否真的显示出来（对话框不可用时为 false）。</summary>
    Task<bool> ShowMessageAsync(string title, string message);
}

/// <summary>打开目录、网址与文件。抽成接口后视图模型不必调用静态辅助类。</summary>
public interface IShellLauncher
{
    void OpenFolder(string path);

    void OpenUrl(string url);

    bool TryRunFile(string path);

    bool TryOpenFileAsAdministrator(string path);
}

/// <summary>应用主题。WinUI 实现负责把 <see cref="ThemeMode"/> 映射到具体主题资源。</summary>
public interface IThemeApplier
{
    ThemeMode Current { get; }

    void Apply(ThemeMode mode);
}

/// <summary>全局忙碌指示条。</summary>
public interface IBusyIndicator
{
    void SetBusy(bool busy);
}
