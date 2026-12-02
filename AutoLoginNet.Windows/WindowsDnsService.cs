using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Windows;
using System.Net;
using System.Text.RegularExpressions;

namespace AutoLoginNet.Network;

/// <summary>
/// 基于 <c>netsh</c> 的 DNS 读写实现。
/// <para>
/// 两个关键取舍：
/// 1) 网卡只用 <b>名称</b> 定位。实测 <c>netsh interface ipv4 show|set dnsservers</c>
///    <b>不接受</b> <c>idx=</c> 参数（会直接报 “'idx' is not a valid argument”），
///    只接受位置参数形式的接口名。名称单独作为 argv 传参即可，由 .NET 负责加引号，
///    因此不需要也不应该手工拼接引号。
/// 2) 写入后立即回读并比对（首选与配置的备选都要一致），只有真正生效才报告成功——避免
///    「命令退出码为 0 但设置未生效」这种最容易误导用户的假成功。
/// </para>
/// </summary>
public sealed partial class WindowsDnsService : IDnsService
{
    private readonly INetworkAdapterResolver _resolver;
    private readonly string _campusTarget;
    private readonly ILogService _log;

    /// <summary>netsh 命令执行器；抽成委托后单元测试可注入假输出，验证「写入失败怎么回滚」。</summary>
    private readonly Func<string, IReadOnlyList<string>, int, CancellationToken, Task<ProcessOutcome>> _runNetshAsync;

    /// <summary>PowerShell 命令执行器；与 netsh 分开是因为两者输出编码不同，测试也需分别注入。</summary>
    private readonly Func<string, int, CancellationToken, Task<string?>> _runPowerShellAsync;

    /// <param name="providers">
    /// 候选 DNS 提供商；未注入时使用配置层内置列表，组合根按 dns.yaml 注入自定义列表。
    /// </param>
    public WindowsDnsService(
        INetworkAdapterResolver resolver,
        string campusTarget,
        ILogService log,
        IEnumerable<DnsProvider>? providers = null)
        : this(resolver, campusTarget, log, null, null, providers)
    {
    }

    /// <summary>
    /// 测试用构造：注入命令执行器，单元测试就能验证「写失败恢复原值、复位后回读确认」，
    /// 而<b>不必真的改动机器网络设置</b>。
    /// </summary>
    internal WindowsDnsService(
        INetworkAdapterResolver resolver,
        string campusTarget,
        ILogService log,
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<ProcessOutcome>>? runNetshAsync,
        Func<string, int, CancellationToken, Task<string?>>? runPowerShellAsync,
        IEnumerable<DnsProvider>? providers = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _campusTarget = string.IsNullOrWhiteSpace(campusTarget) ? "1.1.1.1" : campusTarget;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _runNetshAsync = runNetshAsync ?? DefaultRunNetshAsync;
        _runPowerShellAsync = runPowerShellAsync ?? DefaultRunPowerShellAsync;
        Providers = ResolveProviders(providers);
    }

    /// <summary>候选 DNS 提供商；由构造注入，未注入时使用配置层内置列表。</summary>
    public IReadOnlyList<DnsProvider> Providers { get; }

    /// <summary>把注入的候选固定成快照；null 或空列表回退到配置层内置的 5 个公共 DNS。</summary>
    private static IReadOnlyList<DnsProvider> ResolveProviders(IEnumerable<DnsProvider>? providers)
    {
        IReadOnlyList<DnsProvider> snapshot = providers?.ToArray() ?? Array.Empty<DnsProvider>();
        return snapshot.Count > 0 ? snapshot : DnsOptions.CreateDefaultProviders();
    }

    public Task<AdapterInfo?> GetActiveAdapterAsync(CancellationToken cancellationToken = default)
        => _resolver.ResolveAsync(_campusTarget, cancellationToken);

    /// <summary>读取当前 DNS：命令是否成功，以及解析出的配置（<c>Value</c> 为 null 表示没有配置）。</summary>
    internal readonly record struct DnsProbeResult(bool CommandSucceeded, DnsPair? Value);

    /// <summary>
    /// 读取网卡当前的 DNS 配置。
    /// <para>
    /// 与 <see cref="GetCurrentDnsAsync"/> 的区别在于把「命令执行失败」和「命令成功但没有配置」
    /// 分开报告：写入前需要前者来判定能否保证回滚，后者则是可以安全恢复的正常状态。
    /// </para>
    /// </summary>
    internal async Task<DnsProbeResult> ProbeCurrentDnsAsync(
        AdapterInfo adapter,
        CancellationToken cancellationToken = default)
    {
        var outcome = await _runNetshAsync(
            "netsh.exe",
            new[] { "interface", "ipv4", "show", "dnsservers", adapter.Name },
            8000,
            cancellationToken).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            _log.Warn($"读取 DNS 失败（{adapter.Display}）：{FirstLine(outcome.StdErr)}", "DNS");
            return new DnsProbeResult(false, null);
        }

        return new DnsProbeResult(true, ParseDnsConfiguration(outcome.StdOut));
    }

    public async Task<DnsPair?> GetCurrentDnsAsync(AdapterInfo adapter, CancellationToken cancellationToken = default)
        => (await ProbeCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false)).Value;

    public async Task<bool> ApplyAsync(
        AdapterInfo adapter,
        DnsPair dns,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(dns.Primary))
        {
            return false;
        }

        // 地址会拼进 PowerShell 命令行（见 TryApplyWithPowerShellAsync），必须限定为 IP 字面量：
        // 配置来自可手工编辑的 dns.yaml，一个引号就足以改变命令语义。
        if (!TryNormalizeIpAddress(dns.Primary, out string primary))
        {
            _log.Error($"拒绝写入非 IP 的 DNS 地址（{adapter.Display}）：{dns.Primary}", "DNS");
            return false;
        }

        string backup = string.Empty;
        if (!string.IsNullOrWhiteSpace(dns.Backup) && !TryNormalizeIpAddress(dns.Backup, out backup))
        {
            _log.Error($"拒绝写入非 IP 的备选 DNS 地址（{adapter.Display}）：{dns.Backup}", "DNS");
            return false;
        }

        dns = new DnsPair(primary, backup, dns.IsStatic);

        // 先记住写入前的 DNS：两条命令路径都失败、或命令成功但回读未生效时要按原样恢复，
        // 否则网卡可能停在「首选改了、备选没改」这类半改状态，用户还得手动去网络连接里改回来。
        // 读取失败时无法保证回滚，宁可不写——「先清空旧静态配置」这一步是不可逆的。
        DnsProbeResult probe = await ProbeCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false);
        if (!probe.CommandSucceeded)
        {
            // 开机瞬间网络栈偶有未就绪，再试一次
            probe = await ProbeCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false);
        }

        if (!probe.CommandSucceeded)
        {
            _log.Error(
                $"读取写入前的 DNS 失败（{adapter.Display}），无法保证失败后恢复原配置，已取消本次写入",
                "DNS");
            return false;
        }

        // previous 为 null 表示写入前没有配置（无静态、DHCP 未下发），恢复动作就是改回自动获取。
        DnsPair? previous = probe.Value;

        _log.Debug(
            $"应用 DNS：{adapter.Display}（{adapter.IPv4Address}）→ {dns.AddressText}，写入前 {(previous is null ? "无配置" : previous.Value.AddressText)}",
            "DNS");

        try
        {
            if (await TryApplyWithNetshAsync(adapter, dns, cancellationToken).ConfigureAwait(false)
                || await TryApplyWithPowerShellAsync(adapter, dns, cancellationToken).ConfigureAwait(false))
            {
                // 回读确认，避免「命令成功但设置未生效」的假成功。
                // 必须同时校验：静态配置、首选一致、配置了备选时备选也一致；
                // 只比对首选时，备选写失败或旧备选残留都会被当成成功。
                DnsPair? applied = await GetCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false);
                if (applied is DnsPair current
                    && current.IsStatic
                    && AddressesMatch(current.Primary, dns.Primary)
                    && (string.IsNullOrWhiteSpace(dns.Backup) || AddressesMatch(current.Backup, dns.Backup)))
                {
                    _log.Info($"已将 {adapter.Display} 的 DNS 设置为 {current.AddressText}", "DNS");
                    return true;
                }

                _log.Error(
                    $"DNS 设置未生效（{adapter.Display}）：期望 {dns.AddressText}，实际 {applied?.AddressText ?? "无"}",
                    "DNS");
                await TryRestorePreviousDnsAsync(adapter, previous, CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            _log.Error($"设置 DNS 失败（{adapter.Display}）：netsh 与 PowerShell 两条路径均未成功", "DNS");
            await TryRestorePreviousDnsAsync(adapter, previous, CancellationToken.None).ConfigureAwait(false);
            return false;
        }
        catch (OperationCanceledException)
        {
            // 取消可能正好落在「已清空旧静态配置、尚未写入新地址」之间：恢复动作不能沿用已取消的 token
            await TryRestorePreviousDnsAsync(adapter, previous, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// 写入失败后的尽力恢复：原为手动配置就重新写回原地址，原为自动获取或没有配置就改回 DHCP。
    /// <para>
    /// 恢复本身失败只记日志，不改变调用方已得出的「设置 DNS 失败」结论（返回值仍是 false）。
    /// </para>
    /// </summary>
    private async Task TryRestorePreviousDnsAsync(
        AdapterInfo adapter,
        DnsPair? previous,
        CancellationToken cancellationToken)
    {
        string description;
        bool restored;

        if (previous is DnsPair original && original.IsStatic)
        {
            description = original.AddressText;
            restored = await TryApplyWithNetshAsync(adapter, original, cancellationToken).ConfigureAwait(false)
                || await TryApplyWithPowerShellAsync(adapter, original, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // 写入前没有静态配置：恢复到「自动获取」即为原状态
            description = "自动获取";
            restored = await ResetToAutomaticAsync(adapter, cancellationToken).ConfigureAwait(false);
        }

        if (restored)
        {
            _log.Warn($"设置 DNS 失败，已恢复原 DNS 配置（{adapter.Display}）：{description}", "DNS");
        }
        else
        {
            _log.Error($"设置 DNS 失败，恢复原 DNS 配置也失败（{adapter.Display}）：{description}", "DNS");
        }
    }

    public async Task<bool> ResetToAutomaticAsync(AdapterInfo adapter, CancellationToken cancellationToken = default)
    {
        var netsh = await _runNetshAsync(
            "netsh.exe",
            new[] { "interface", "ipv4", "set", "dnsservers", adapter.Name, "source=dhcp" },
            10000,
            cancellationToken).ConfigureAwait(false);

        bool ok = netsh.Succeeded;

        if (!ok)
        {
            _log.Warn(
                $"netsh 改为自动获取失败（{adapter.Display}）：{FirstLine(netsh.StdErr)}，改用 PowerShell 重试",
                "DNS");
            ok = await ResetWithPowerShellAsync(adapter, cancellationToken).ConfigureAwait(false);
        }

        if (!ok)
        {
            _log.Error($"改为自动获取失败（{adapter.Display}）", "DNS");
            return false;
        }

        // 退出码为 0 不代表真的变成了自动获取：必须回读确认静态配置已被清空，
        // 否则组策略/驱动拒绝写入时会向用户报告「假成功」。
        // 解析不到任何 DNS（null）按「没有静态配置」处理：DHCP 没下发 DNS 时 netsh 就显示 None。
        DnsPair? current = await GetCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false);
        if (current is { IsStatic: true } currentDns)
        {
            _log.Error($"改为自动获取未生效（{adapter.Display}）：仍为静态 {currentDns.AddressText}", "DNS");
            return false;
        }

        _log.Info($"已将 {adapter.Display} 的 DNS 改为自动获取", "DNS");
        return true;
    }

    /// <summary>
    /// 主路径：netsh（使用接口名作为位置参数）。
    /// <para>
    /// 设置前先把网卡改回 DHCP，清空旧的静态 DNS 列表：<c>set source=static</c> 只替换首项，
    /// 不会删除 index=2 及以后的旧备选，用户从「主+备」切到「仅主」时旧备选仍会生效。
    /// 清空失败只记 Warn 不中断——紧接着的 <c>set source=static</c> 会把首选重新设上。
    /// </para>
    /// </summary>
    private async Task<bool> TryApplyWithNetshAsync(
        AdapterInfo adapter,
        DnsPair dns,
        CancellationToken cancellationToken)
    {
        if (!IsSafeDnsPair(dns))
        {
            _log.Error($"拒绝写入非 IP 的 DNS 地址（{adapter.Display}）：{dns.AddressText}", "DNS");
            return false;
        }

        // 清掉旧的静态 DNS 列表（含旧备选）；失败不中断，后续 set static 会重新写入主 DNS。
        var clearStatic = await _runNetshAsync(
            "netsh.exe",
            new[] { "interface", "ipv4", "set", "dnsservers", adapter.Name, "source=dhcp" },
            10000,
            cancellationToken).ConfigureAwait(false);

        if (!clearStatic.Succeeded)
        {
            _log.Warn(
                $"netsh 清理旧 DNS 列表失败（{adapter.Display}）：{FirstLine(clearStatic.StdErr)}，继续设置新 DNS",
                "DNS");
        }

        var setPrimary = await _runNetshAsync(
            "netsh.exe",
            new[]
            {
                "interface", "ipv4", "set", "dnsservers",
                adapter.Name, "source=static", $"address={dns.Primary}", "register=PRIMARY", "validate=no",
            },
            10000,
            cancellationToken).ConfigureAwait(false);

        if (!setPrimary.Succeeded)
        {
            _log.Warn(
                $"netsh 设置首选 DNS 失败（{adapter.Display}）：{FirstLine(setPrimary.StdErr)}，改用 PowerShell 重试",
                "DNS");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(dns.Backup))
        {
            var addBackup = await _runNetshAsync(
                "netsh.exe",
                new[]
                {
                    "interface", "ipv4", "add", "dnsservers",
                    adapter.Name, $"address={dns.Backup}", "index=2", "validate=no",
                },
                10000,
                cancellationToken).ConfigureAwait(false);

            if (!addBackup.Succeeded)
            {
                // 不在这里判整体失败：ApplyAsync 的回读校验会同时比对首选与备选，不一致即回滚
                _log.Warn($"添加备选 DNS 失败（{adapter.Display}）：{FirstLine(addBackup.StdErr)}", "DNS");
            }
        }

        return true;
    }

    /// <summary>
    /// 备用路径：DnsClient 模块的 cmdlet，按接口<b>索引</b>寻址，
    /// 与 netsh 完全独立——两者同时失效的概率极低。
    /// </summary>
    private async Task<bool> TryApplyWithPowerShellAsync(
        AdapterInfo adapter,
        DnsPair dns,
        CancellationToken cancellationToken)
    {
        if (adapter.Index <= 0)
        {
            return false;
        }

        if (!IsSafeDnsPair(dns))
        {
            _log.Error($"拒绝写入非 IP 的 DNS 地址（{adapter.Display}）：{dns.AddressText}", "DNS");
            return false;
        }

        string servers = string.IsNullOrWhiteSpace(dns.Backup)
            ? $"'{dns.Primary}'"
            : $"'{dns.Primary}','{dns.Backup}'";

        string command =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
            "$ErrorActionPreference='Stop'; " +
            $"Set-DnsClientServerAddress -InterfaceIndex {adapter.Index} -ServerAddresses @({servers}); " +
            "'ok'";

        return await RunPowerShellDnsCommandAsync(command, "Set-DnsClientServerAddress", adapter, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<bool> ResetWithPowerShellAsync(AdapterInfo adapter, CancellationToken cancellationToken)
    {
        if (adapter.Index <= 0)
        {
            return false;
        }

        string command =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
            "$ErrorActionPreference='Stop'; " +
            $"Set-DnsClientServerAddress -InterfaceIndex {adapter.Index} -ResetServerAddresses; " +
            "'ok'";

        return await RunPowerShellDnsCommandAsync(command, "ResetServerAddresses", adapter, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<bool> RunPowerShellDnsCommandAsync(
        string command,
        string operation,
        AdapterInfo adapter,
        CancellationToken cancellationToken)
    {
        string? output = await _runPowerShellAsync(command, 20000, cancellationToken)
            .ConfigureAwait(false);

        if (output is null)
        {
            _log.Warn($"PowerShell {operation} 执行失败（{adapter.Display}）", "DNS");
            return false;
        }

        return output.Contains("ok", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>DNS 服务器地址必须是 IP 字面量：地址会进入命令行，其他字符一律拒绝。</summary>
    internal static bool TryNormalizeIpAddress(string? address, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        if (!IPAddress.TryParse(address.Trim(), out IPAddress? parsed))
        {
            return false;
        }

        normalized = parsed.ToString();
        return true;
    }

    /// <summary>首选与备选（若配置）都必须是 IP 字面量。</summary>
    private static bool IsSafeDnsPair(DnsPair dns)
        => TryNormalizeIpAddress(dns.Primary, out _)
            && (string.IsNullOrWhiteSpace(dns.Backup) || TryNormalizeIpAddress(dns.Backup, out _));

    /// <summary>比较两个 DNS 地址是否指向同一台服务器（容忍 IPv6 映射前缀等写法差异）。</summary>
    internal static bool AddressesMatch(string left, string right)    {
        static string Normalize(string value)
        {
            string text = value.Trim();
            const string mappedPrefix = "::ffff:";
            if (text.StartsWith(mappedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[mappedPrefix.Length..];
            }

            return text;
        }

        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 解析 netsh 的 DNS 配置输出：静态配置优先，其次为 DHCP 下发。
    /// <para>
    /// 必须同时处理两种小节，否则「手动改回自动获取」之后会把 DHCP 下发的地址
    /// 误读成「没有 DNS」。首地址与标题同行，其余为缩进续行。
    /// </para>
    /// </summary>
    internal static DnsPair? ParseDnsConfiguration(string output)
    {
        List<string> staticAddresses = ExtractSection(output, IsStaticDnsHeader);
        if (staticAddresses.Count > 0)
        {
            return new DnsPair(staticAddresses[0], staticAddresses.Count > 1 ? staticAddresses[1] : string.Empty, IsStatic: true);
        }

        List<string> dhcpAddresses = ExtractSection(output, IsDhcpDnsHeader);
        if (dhcpAddresses.Count > 0)
        {
            return new DnsPair(dhcpAddresses[0], dhcpAddresses.Count > 1 ? dhcpAddresses[1] : string.Empty, IsStatic: false);
        }

        return null;
    }

    private static List<string> ExtractSection(string output, Func<string, bool> isHeader)
    {
        var addresses = new List<string>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return addresses;
        }

        string[] lines = output.Split('\n');

        int headerIndex = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (isHeader(lines[i]))
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex < 0)
        {
            return addresses;
        }

        // 从标题行开始收集：首地址与标题同行，后续为缩进续行；遇到不含地址的行即结束
        for (int i = headerIndex; i < lines.Length; i++)
        {
            var matches = IPv4Regex().Matches(lines[i]);
            if (matches.Count == 0)
            {
                break;
            }

            foreach (Match match in matches)
            {
                addresses.Add(match.Value);
            }
        }

        return addresses.Distinct().ToList();
    }

    /// <summary>判断是否为「已静态配置的 DNS 服务器」小节标题。</summary>
    private static bool IsStaticDnsHeader(string line)
        => line.Contains("Statically Configured DNS Servers", StringComparison.OrdinalIgnoreCase)
            || line.Contains("静态配置的 DNS 服务器", StringComparison.Ordinal);

    /// <summary>判断是否为「通过 DHCP 配置的 DNS 服务器」小节标题。</summary>
    private static bool IsDhcpDnsHeader(string line)
        => (line.Contains("DNS", StringComparison.OrdinalIgnoreCase)
                && line.Contains("DHCP", StringComparison.OrdinalIgnoreCase))
            || line.Contains("通过 DHCP 配置的 DNS 服务器", StringComparison.Ordinal);

    /// <summary>生产默认 netsh 执行器：真实调用 netsh，输出按控制台 OEM 代码页解码。</summary>
    private static Task<ProcessOutcome> DefaultRunNetshAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMs,
        CancellationToken cancellationToken)
        => ProcessRunner.RunAsync(fileName, arguments, timeoutMs, cancellationToken);

    /// <summary>生产默认 PowerShell 执行器：重定向输出按 UTF-8 解码，执行失败返回 null。</summary>
    private static Task<string?> DefaultRunPowerShellAsync(
        string command,
        int timeoutMs,
        CancellationToken cancellationToken)
        => ProcessRunner.RunPowerShellAsync(command, timeoutMs, cancellationToken);

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(无输出)";
        }

        string trimmed = text.Trim();
        int newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex IPv4Regex();
}
