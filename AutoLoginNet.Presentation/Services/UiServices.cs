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
    /// <summary>确认对话框；无法显示或被取消时返回 false。</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定");

    /// <summary>提示对话框；显示失败时静默忽略。</summary>
    Task ShowMessageAsync(string title, string message);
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
