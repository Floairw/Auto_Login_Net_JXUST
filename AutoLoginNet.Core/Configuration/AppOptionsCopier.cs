using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Configuration;

/// <summary>
/// <see cref="AppOptions"/> 的深拷贝与原地同步。
/// <para>
/// 保存设置前在副本上编辑，成功后再把副本写回运行中的共享实例：
/// 既不会在保存失败时污染内存配置，也保留了各服务构造时捕获的 <see cref="AppOptions"/> 引用。
/// </para>
/// </summary>
internal static class AppOptionsCopier
{
    /// <summary>创建与来源完全独立的深拷贝：嵌套对象、列表、字典与条目都不共享引用。</summary>
    /// <param name="source">来源配置。</param>
    public static AppOptions Clone(AppOptions source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var target = new AppOptions();
        CopyInto(source, target);
        return target;
    }

    /// <summary>
    /// 把来源配置的全部内容复制进现有实例。
    /// <para>嵌套配置对象原地更新，列表整体替换，避免干扰后台可能正在进行的枚举。</para>
    /// </summary>
    /// <param name="source">来源配置。</param>
    /// <param name="target">要更新的现有配置实例。</param>
    public static void CopyInto(AppOptions source, AppOptions target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        CopyAuth(source.Auth, target.Auth ??= new AuthOptions());
        CopyProbes(source.Probes, target.Probes ??= new ProbeOptions());
        CopyLogging(source.Logging, target.Logging ??= new LoggingOptions());
        CopyStartup(source.Startup, target.Startup ??= new StartupOptions());
        (target.Update ??= new UpdateOptions()).Channel = source.Update?.Channel ?? UpdateChannel.Stable;
        CopyTools(source.Tools, target.Tools ??= new ToolsOptions());
        CopyDns(source.Dns, target.Dns ??= new DnsOptions());
        CopyHosts(source.Hosts, target.Hosts ??= new HostsOptions());
        CopySniFix(source.SniFix, target.SniFix ??= new SniFixOptions());
    }

    private static void CopyAuth(AuthOptions? source, AuthOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.Host = source.Host;
        target.Port = source.Port;
        target.LoginPath = source.LoginPath;
        target.LoginCallback = source.LoginCallback;
        target.JsVersion = source.JsVersion;
        target.HttpTimeoutSeconds = source.HttpTimeoutSeconds;
    }

    private static void CopyProbes(ProbeOptions? source, ProbeOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.CampusProbeUrl = source.CampusProbeUrl;
        target.CampusProbeTimeoutMs = source.CampusProbeTimeoutMs;
        target.ExternalProbeHost = source.ExternalProbeHost;
        target.ExternalProbeTimeoutMs = source.ExternalProbeTimeoutMs;
        target.ExternalFallbackTcpPort = source.ExternalFallbackTcpPort;
    }

    private static void CopyLogging(LoggingOptions? source, LoggingOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.MaxFileSizeMb = source.MaxFileSizeMb;
        target.RetainedFileCount = source.RetainedFileCount;
        target.InMemoryCapacity = source.InMemoryCapacity;
        target.DeveloperLog = source.DeveloperLog;
    }

    private static void CopyStartup(StartupOptions? source, StartupOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.NetworkReadyMaxRetries = source.NetworkReadyMaxRetries;
        target.NetworkReadyRetryDelayMs = source.NetworkReadyRetryDelayMs;
        target.HealthCheckIntervalMinutes = source.HealthCheckIntervalMinutes;
        target.LoginRetryCount = source.LoginRetryCount;
        target.LoginRetryDelaySeconds = source.LoginRetryDelaySeconds;
    }

    private static void CopyTools(ToolsOptions? source, ToolsOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.CampusSpeedTestUrl = source.CampusSpeedTestUrl;
        target.InternetSpeedTestUrl = source.InternetSpeedTestUrl;
        target.PingTargets = source.PingTargets is null
            ? new List<string>()
            : source.PingTargets.Where(t => t is not null).ToList();
    }

    private static void CopyDns(DnsOptions? source, DnsOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.Providers = source.Providers is null
            ? new List<DnsProvider>()
            : source.Providers.Where(p => p is not null).Select(p => p with { }).ToList();
    }

    private static void CopyHosts(HostsOptions? source, HostsOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.Enabled = source.Enabled;
        target.Entries = source.Entries is null
            ? new List<HostsEntry>()
            : source.Entries.Where(e => e is not null).Select(e => e with { }).ToList();
    }

    private static void CopySniFix(SniFixOptions? source, SniFixOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.Enabled = source.Enabled;
        target.Groups = new Dictionary<string, SniFixGroupOptions>(source.Groups?.Comparer ?? StringComparer.OrdinalIgnoreCase);
        if (source.Groups is not null)
        {
            foreach ((string key, SniFixGroupOptions group) in source.Groups)
            {
                target.Groups[key] = new SniFixGroupOptions
                {
                    Enabled = group?.Enabled ?? false,
                    Domains = group?.Domains is null
                        ? new List<SniFixDomain>()
                        : group.Domains.Where(d => d is not null).Select(d => d with { }).ToList(),
                };
            }
        }

        CopyUu(source.Uu, target.Uu ??= new SniFixUuOptions());
        CopyUdpDns(source.UdpDns, target.UdpDns ??= new SniFixUdpDnsOptions());
    }

    private static void CopyUu(SniFixUuOptions? source, SniFixUuOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.TcpChunkSize = source.TcpChunkSize;
        target.TcpChunkDelayMs = source.TcpChunkDelayMs;
        target.UdpProbePort = source.UdpProbePort;
        target.TcpPorts = source.TcpPorts is null ? new List<int>() : new List<int>(source.TcpPorts);
        target.HostIps = source.HostIps is null ? new List<string>() : new List<string>(source.HostIps);
    }

    private static void CopyUdpDns(SniFixUdpDnsOptions? source, SniFixUdpDnsOptions target)
    {
        if (source is null)
        {
            return;
        }

        target.Servers = source.Servers is null ? new List<string>() : new List<string>(source.Servers);
        target.TimeoutMs = source.TimeoutMs;
        target.CacheSeconds = source.CacheSeconds;
    }
}
