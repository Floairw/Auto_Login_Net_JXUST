namespace AutoLoginNet.Configuration;

/// <summary>认证服务器与登录端点（auth.yaml 的 auth 段）。</summary>
public sealed class AuthOptions
{
    /// <summary>Dr.COM ePortal 认证服务器地址。</summary>
    public string Host { get; set; } = "10.17.8.18";

    /// <summary>认证服务器端口。</summary>
    public int Port { get; set; } = 801;

    /// <summary>登录接口路径。</summary>
    public string LoginPath { get; set; } = "/eportal/portal/login";

    /// <summary>JSONP 回调名。</summary>
    public string LoginCallback { get; set; } = "dr1003";

    /// <summary>门户前端脚本版本。</summary>
    public string JsVersion { get; set; } = "4.1.3";

    /// <summary>HTTP 请求超时（秒）。</summary>
    public int HttpTimeoutSeconds { get; set; } = 12;
}

/// <summary>网络探测参数（auth.yaml 的 probes 段）。</summary>
public sealed class ProbeOptions
{
    /// <summary>校园网探测地址，用于判断是否处于校园网内。</summary>
    public string CampusProbeUrl { get; set; } = "http://10.17.8.18/";

    /// <summary>校园网探测超时（毫秒）。</summary>
    public int CampusProbeTimeoutMs { get; set; } = 3000;

    /// <summary>外网探测主机。</summary>
    public string ExternalProbeHost { get; set; } = "baidu.com";

    /// <summary>外网探测超时（毫秒）。</summary>
    public int ExternalProbeTimeoutMs { get; set; } = 1500;

    /// <summary>Ping 失败时回退 TCP 探测的端口。</summary>
    public int ExternalFallbackTcpPort { get; set; } = 443;
}
