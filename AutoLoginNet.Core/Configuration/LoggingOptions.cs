namespace AutoLoginNet.Configuration;

/// <summary>日志与滚动策略（app.yaml 的 logging 段）。</summary>
public sealed class LoggingOptions
{
    /// <summary>单个日志文件上限（MB）。</summary>
    public int MaxFileSizeMb { get; set; } = 5;

    /// <summary>保留的历史日志份数。</summary>
    public int RetainedFileCount { get; set; } = 5;

    /// <summary>内存中保留的最近日志条数，供界面实时展示。</summary>
    public int InMemoryCapacity { get; set; } = 1000;

    /// <summary>
    /// 开发者日志：开启后额外记录 Debug 级别的详细诊断信息
    /// （网络探测、认证请求、DNS、hosts 与 SNI 修复过程）。日志量会明显增大，仅在排查问题时开启。
    /// </summary>
    public bool DeveloperLog { get; set; }
}

/// <summary>启动与网络就绪等待策略（app.yaml 的 startup 段）。</summary>
public sealed class StartupOptions
{
    /// <summary>等待网络就绪的最大重试次数。</summary>
    public int NetworkReadyMaxRetries { get; set; } = 12;

    /// <summary>每次重试的间隔（毫秒）。</summary>
    public int NetworkReadyRetryDelayMs { get; set; } = 1000;

    /// <summary>已完成认证后，后台巡检的间隔（分钟）；0 表示关闭巡检。</summary>
    public int HealthCheckIntervalMinutes { get; set; } = 5;

    /// <summary>登录失败时的自动重试次数。</summary>
    public int LoginRetryCount { get; set; } = 2;

    /// <summary>登录重试间隔（秒）。</summary>
    public int LoginRetryDelaySeconds { get; set; } = 3;
}
