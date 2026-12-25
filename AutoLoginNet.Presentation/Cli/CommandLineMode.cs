namespace AutoLoginNet.Presentation.Cli;

/// <summary>命令行模式。</summary>
public enum CommandLineMode
{
    /// <summary>不是命令行模式（正常启动界面）。</summary>
    None,

    /// <summary>使用已保存的凭据登录一次。</summary>
    Login,

    /// <summary>注销当前在线会话。</summary>
    Logout,

    /// <summary>探测当前网络状态。</summary>
    Status,

    /// <summary>生成诊断包。</summary>
    Diagnose,
}
