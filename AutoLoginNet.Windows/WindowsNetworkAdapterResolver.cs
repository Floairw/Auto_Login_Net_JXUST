using AutoLoginNet.Diagnostics;
using AutoLoginNet.Windows;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutoLoginNet.Network;

/// <summary>
/// 解析「当前真正用于上网」的网卡。
/// <para>
/// 关键点：优先使用 Windows 路由表为<b>具体目标地址</b>选网卡（等价于 Find-NetRoute）。
/// 仅看默认网关会误选 Hyper-V / WSL / VPN 等虚拟网卡——在这些网卡上改 DNS 不仅无效，
/// 还可能直接切断网络。
/// </para>
/// </summary>
public sealed class WindowsNetworkAdapterResolver : INetworkAdapterResolver
{
    /// <summary>执行 Find-NetRoute 的超时：只读查询正常在 1 秒内返回，15 秒足够兜底。</summary>
    private const int PowerShellTimeoutMs = 15000;

    /// <summary>脚本固定不变，目标地址经环境变量传入（见 <see cref="ResolveByRoutingAsync"/>）。</summary>
    private const string FindNetRouteScript =
        "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
        "$ErrorActionPreference='SilentlyContinue'; " +
        "$r = Find-NetRoute -RemoteIPAddress $env:ALN_ROUTE_TARGET | Select-Object -First 1; " +
        "if ($r) { [pscustomobject]@{ ip = $r.IPAddress; idx = $r.InterfaceIndex; alias = $r.InterfaceAlias } | ConvertTo-Json -Compress }";

    private const string RouteTargetVariable = "ALN_ROUTE_TARGET";

    private readonly ILogService _log;
    private readonly Func<string, IReadOnlyDictionary<string, string>, int, CancellationToken, Task<string?>> _runPowerShellScriptAsync;

    public WindowsNetworkAdapterResolver(ILogService log)
        : this(log, null)
    {
    }

    /// <summary>
    /// 测试用构造：注入 PowerShell 脚本执行器，单元测试就能用假输出覆盖
    /// 「成功 / 空输出 / 非法 JSON / 非 IPv4」这些解析分支，
    /// 不必依赖真实 <c>Find-NetRoute</c> 与本机网卡状态。
    /// </summary>
    internal WindowsNetworkAdapterResolver(
        ILogService log,
        Func<string, IReadOnlyDictionary<string, string>, int, CancellationToken, Task<string?>>? runPowerShellScriptAsync)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _runPowerShellScriptAsync = runPowerShellScriptAsync ?? DefaultRunPowerShellScriptAsync;
    }

    public async Task<AdapterInfo?> ResolveAsync(string? target = null, CancellationToken cancellationToken = default)
    {
        string destination = string.IsNullOrWhiteSpace(target) ? "1.1.1.1" : target.Trim();

        AdapterInfo? resolved = await ResolveByRoutingAsync(destination, cancellationToken).ConfigureAwait(false);
        if (resolved is not null)
        {
            return resolved;
        }

        // 路由表解析失败时按默认网关回退（回退结果不记日志）
        return ResolveByGateway();
    }

    /// <summary>IPv4/IPv6 字面量与主机名：主机名只允许字母、数字、连字符与点。</summary>
    private static readonly Regex HostNamePattern = new(
        @"^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// 校验并规范化路由解析的目标地址。
    /// <para>
    /// 目标地址来自可手工编辑的配置文件，虽然现在经环境变量传入脚本（见 <see cref="ResolveByRoutingAsync"/>），
    /// 仍按「IP 字面量或合法主机名」收敛字符集，作为纵深防线。
    /// </para>
    /// </summary>
    internal static bool TryNormalizeDestination(string? destination, out string normalized)
    {
        normalized = string.Empty;
        string text = destination?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > 253)
        {
            return false;
        }

        if (IPAddress.TryParse(text, out IPAddress? address))
        {
            normalized = address.ToString();
            return true;
        }

        if (!HostNamePattern.IsMatch(text))
        {
            return false;
        }

        normalized = text;
        return true;
    }

    /// <summary>
    /// 按系统路由表为具体目标地址选网卡。抽成 internal 便于测试直接注入假输出验证解析，
    /// 而不触发 <see cref="ResolveAsync"/> 里的「按默认网关回退」（回退会读真实网卡，测试环境下结果不确定）。
    /// </summary>
    internal async Task<AdapterInfo?> ResolveByRoutingAsync(string destination, CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeDestination(destination, out string safeDestination))
        {
            _log.Warn($"目标地址含非法字符，已跳过路由解析并回退到默认网关：{destination}", "网络");
            return null;
        }

        // 强制以 UTF-8 输出，避免网卡中文名（如「以太网」「WLAN」）在重定向时变成乱码。
        // 目标地址走环境变量：脚本正文固定，命令行里不出现任何外部数据。
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RouteTargetVariable] = safeDestination,
        };

        string? json = await _runPowerShellScriptAsync(FindNetRouteScript, environment, PowerShellTimeoutMs, cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        _log.Debug($"Find-NetRoute {safeDestination} 输出：{json}", "网络");

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (!root.TryGetProperty("ip", out var ipElement) || ipElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string ip = ipElement.GetString() ?? string.Empty;
            if (!IsIPv4(ip))
            {
                return null;
            }

            int index = root.TryGetProperty("idx", out var indexElement) && indexElement.TryGetInt32(out int parsedIndex)
                ? parsedIndex
                : -1;

            string alias = root.TryGetProperty("alias", out var aliasElement) && aliasElement.ValueKind == JsonValueKind.String
                ? aliasElement.GetString() ?? string.Empty
                : string.Empty;

            return new AdapterInfo(index, alias, ip);
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<AdapterInfo> ListAdapters()
    {
        var adapters = new List<AdapterInfo>();

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                AdapterInfo? adapter = Describe(nic);
                if (adapter is not null)
                {
                    adapters.Add(adapter.Value);
                }
            }
        }
        catch
        {
            // 枚举失败返回已收集到的网卡（通常为空），不阻断界面
        }

        return adapters;
    }

    /// <summary>回退方案：取第一个已连接、拥有 IPv4 网关与非回环地址的网卡。</summary>
    private static AdapterInfo? ResolveByGateway()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                IPInterfaceProperties properties = nic.GetIPProperties();

                bool hasGateway = properties.GatewayAddresses.Any(gateway =>
                    gateway.Address.AddressFamily == AddressFamily.InterNetwork
                    && !gateway.Address.Equals(System.Net.IPAddress.Any));

                if (!hasGateway)
                {
                    continue;
                }

                AdapterInfo? adapter = Describe(nic);
                if (adapter is not null)
                {
                    return adapter;
                }
            }
        }
        catch
        {
            // 忽略枚举失败
        }

        return null;
    }

    /// <summary>把网卡描述成候选上网网卡；不符合条件（已断开、回环、隧道、无 IPv4）时返回 null。</summary>
    private static AdapterInfo? Describe(NetworkInterface nic)
    {
        if (nic.OperationalStatus != OperationalStatus.Up
            || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        {
            return null;
        }

        IPInterfaceProperties properties = nic.GetIPProperties();

        var unicast = properties.UnicastAddresses.FirstOrDefault(address =>
            address.Address.AddressFamily == AddressFamily.InterNetwork
            && !System.Net.IPAddress.IsLoopback(address.Address));

        if (unicast is null)
        {
            return null;
        }

        int index = properties.GetIPv4Properties()?.Index ?? -1;
        return new AdapterInfo(index, nic.Name, unicast.Address.ToString());
    }

    private static bool IsIPv4(string value)
        => System.Net.IPAddress.TryParse(value, out var address)
            && address.AddressFamily == AddressFamily.InterNetwork;

    /// <summary>生产默认执行器：执行固定脚本（重定向输出按 UTF-8 解码），失败返回 null。</summary>
    private static Task<string?> DefaultRunPowerShellScriptAsync(
        string script,
        IReadOnlyDictionary<string, string> environment,
        int timeoutMs,
        CancellationToken cancellationToken)
        => ProcessRunner.RunPowerShellScriptAsync(script, environment, timeoutMs, cancellationToken);
}
