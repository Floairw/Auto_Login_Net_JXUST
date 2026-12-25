using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Windows;
using System.Globalization;
using System.Net;

namespace AutoLoginNet.Network;

/// <summary>
/// 基于 <c>netsh</c> 的 DNS 读写实现。
/// <para>
/// 两个关键取舍：
/// 1) 网卡只用名称定位。实测 <c>netsh interface ipv4 show|set dnsservers</c>
///    不接受 <c>idx=</c> 参数（会直接报 “'idx' is not a valid argument”），
///    只接受位置参数形式的接口名。名称单独作为 argv 传参即可，由 .NET 负责加引号，
///    因此不需要也不应该手工拼接引号。
/// 2) 写入后立即回读并比对完整地址列表（命令成功、静态配置、数量与每一项都与期望一致），
///    只有真正生效才报告成功——避免「命令退出码为 0 但设置未生效」这种最容易误导用户的假成功。
/// </para>
/// </summary>
public sealed class WindowsDnsService : IDnsService
{
    private const int PowerShellTimeoutMs = 20000;

    /// <summary>脚本固定不变，接口索引与地址全部经环境变量传入（见 <see cref="TryApplyWithPowerShellAsync"/>）。</summary>
    private const string SetDnsScript =
        "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
        "$ErrorActionPreference='Stop'; " +
        "$servers = @($env:ALN_DNS_PRIMARY); " +
        "if ($env:ALN_DNS_BACKUP) { $servers += $env:ALN_DNS_BACKUP }; " +
        "Set-DnsClientServerAddress -InterfaceIndex ([int]$env:ALN_IF_INDEX) -ServerAddresses $servers; " +
        "'ok'";

    /// <summary>复位脚本：只传接口索引。</summary>
    private const string ResetDnsScript =
        "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
        "$ErrorActionPreference='Stop'; " +
        "Set-DnsClientServerAddress -InterfaceIndex ([int]$env:ALN_IF_INDEX) -ResetServerAddresses; " +
        "'ok'";

    private const string InterfaceIndexVariable = "ALN_IF_INDEX";
    private const string PrimaryDnsVariable = "ALN_DNS_PRIMARY";
    private const string BackupDnsVariable = "ALN_DNS_BACKUP";

    private readonly ILogService _log;
    private IReadOnlyList<DnsProvider> _providers;

    /// <summary>netsh 命令执行器；抽成委托后单元测试可注入假输出，验证「写入失败怎么回滚」。</summary>
    private readonly Func<string, IReadOnlyList<string>, int, CancellationToken, Task<ProcessOutcome>> _runNetshAsync;

    /// <summary>PowerShell 脚本执行器；参数走环境变量，测试可注入并断言脚本与环境变量。</summary>
    private readonly Func<string, IReadOnlyDictionary<string, string>, int, CancellationToken, Task<string?>> _runPowerShellScriptAsync;

    /// <summary>创建使用默认命令执行器的 DNS 服务实例；候选提供商可由配置层注入。</summary>
    /// <param name="log">日志服务；不能为 null。</param>
    /// <param name="providers">
    /// 候选 DNS 提供商；未注入时使用配置层内置列表，组合根按 dns.yaml 注入自定义列表。
    /// </param>
    public WindowsDnsService(
        ILogService log,
        IEnumerable<DnsProvider>? providers = null)
        : this(log, null, null, providers)
    {
    }

    /// <summary>
    /// 测试用构造：注入命令执行器，单元测试就能验证「写失败恢复原值、复位后回读确认」，
    /// 而不必真的改动机器网络设置。
    /// </summary>
    /// <param name="log">日志服务；不能为 null。</param>
    /// <param name="runNetshAsync">netsh 命令执行器；null 时使用真实进程。</param>
    /// <param name="runPowerShellScriptAsync">PowerShell 脚本执行器；null 时使用真实进程。</param>
    /// <param name="providers">
    /// 候选 DNS 提供商；未注入时使用配置层内置列表。
    /// </param>
    internal WindowsDnsService(
        ILogService log,
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<ProcessOutcome>>? runNetshAsync,
        Func<string, IReadOnlyDictionary<string, string>, int, CancellationToken, Task<string?>>? runPowerShellScriptAsync,
        IEnumerable<DnsProvider>? providers = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _runNetshAsync = runNetshAsync ?? DefaultRunNetshAsync;
        _runPowerShellScriptAsync = runPowerShellScriptAsync ?? ProcessRunner.RunPowerShellScriptAsync;
        _providers = ResolveProviders(providers);
    }

    /// <summary>候选 DNS 提供商；由构造注入，未注入时使用配置层内置列表。</summary>
    public IReadOnlyList<DnsProvider> Providers => Volatile.Read(ref _providers);

    /// <summary>配置重新加载后替换候选 DNS 提供商快照；空列表回退到内置 5 个公共 DNS。</summary>
    /// <param name="providers">新的候选提供商列表。</param>
    public void UpdateProviders(IEnumerable<DnsProvider>? providers)
    {
        Volatile.Write(ref _providers, ResolveProviders(providers));
    }

    /// <summary>
    /// 写闸：自动登录路径与界面开关是两个入口，改的是同一张网卡的 DNS。
    /// <para>
    /// 非阻塞获取，占用时直接返回失败。交错写入的代价很具体：一路的 <c>source=dhcp</c>
    /// 可能落在另一路的 <c>set static</c> 与回读校验之间，而回滚用的还是竞态前的探测值，
    /// 结果是网卡停在半改状态且无法复原。
    /// </para>
    /// </summary>
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>把注入的候选固定成快照；null 或空列表回退到配置层内置的 5 个公共 DNS。</summary>
    private static IReadOnlyList<DnsProvider> ResolveProviders(IEnumerable<DnsProvider>? providers)
    {
        IReadOnlyList<DnsProvider> snapshot = providers?.ToArray() ?? Array.Empty<DnsProvider>();
        return snapshot.Count > 0 ? snapshot : DnsOptions.CreateDefaultProviders();
    }

    /// <summary>
    /// 读取当前 DNS：命令是否成功、解析出的配置（<c>Value</c> 为 null 表示没有配置），
    /// 以及完整的地址列表（<c>Value</c> 只装得下主备两条，回滚需要全部）。
    /// </summary>
    internal readonly record struct DnsProbeResult(bool CommandSucceeded, DnsPair? Value, IReadOnlyList<string> Addresses);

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
            _log.Warn($"读取 DNS 失败（{adapter.Display}）：{outcome.Diagnostic}", "DNS");
            return new DnsProbeResult(false, null, Array.Empty<string>());
        }

        DnsPair? value = ParseDnsConfiguration(outcome.StdOut);
        return new DnsProbeResult(
            true,
            value,
            value is null ? Array.Empty<string>() : NetshOutputParser.ParseDnsServerAddresses(outcome.StdOut));
    }

    public async Task<DnsPair?> GetCurrentDnsAsync(AdapterInfo adapter, CancellationToken cancellationToken = default)
        => (await ProbeCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false)).Value;

    public async Task<bool> ApplyAsync(
        AdapterInfo adapter,
        DnsPair dns,
        CancellationToken cancellationToken = default)
    {
        if (!_writeGate.Wait(0))
        {
            _log.Warn($"DNS 正在被另一处修改，本次写入已跳过（{adapter.Display}）", "DNS");
            return false;
        }

        try
        {
            return await ApplyCoreAsync(adapter, dns, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<bool> ApplyCoreAsync(
        AdapterInfo adapter,
        DnsPair dns,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(dns.Primary))
        {
            return false;
        }

        // 地址会进入 PowerShell 进程（见 TryApplyWithPowerShellAsync），仍须限定为 IP 字面量，
        // 作为纵深防线：配置来自可手工编辑的 dns.yaml，不能假设它一定是地址。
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

        // 恢复要用完整列表：Windows 允许两条以上静态 DNS，只回写主备会丢掉第 3 条及以后
        IReadOnlyList<string> previousAddresses = probe.Addresses;

        _log.Debug(
            $"应用 DNS：{adapter.Display}（{adapter.IPv4Address}）→ {dns.AddressText}，写入前 {(previous is null ? "无配置" : previous.Value.AddressText)}",
            "DNS");

        try
        {
            if (await TryApplyWithNetshAsync(adapter, dns, cancellationToken).ConfigureAwait(false)
                || await TryApplyWithPowerShellAsync(adapter, dns, cancellationToken).ConfigureAwait(false))
            {
                // 回读确认，避免「命令成功但设置未生效」的假成功。
                // 必须校验命令成功、当前为静态配置，且完整地址列表（主 + 可选备选）在数量与每一项上都与期望一致：
                // 旧静态列表第 3 条及以后清理失败时，只比对主备会把多出的旧地址误判成成功。
                DnsProbeResult applied = await ProbeCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false);
                if (MatchesAppliedDns(applied, dns))
                {
                    _log.Info($"已将 {adapter.Display} 的 DNS 设置为 {dns.AddressText}", "DNS");
                    return true;
                }

                string actualText = applied.CommandSucceeded
                    ? (applied.Addresses.Count > 0 ? string.Join(" / ", applied.Addresses) : "无")
                    : "读取失败";
                _log.Error(
                    $"DNS 设置未生效（{adapter.Display}）：期望 {dns.AddressText}，实际 {actualText}",
                    "DNS");
                await TryRestorePreviousDnsAsync(adapter, previous, previousAddresses, CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            _log.Error($"设置 DNS 失败（{adapter.Display}）：netsh 与 PowerShell 两条路径均未成功", "DNS");
            await TryRestorePreviousDnsAsync(adapter, previous, previousAddresses, CancellationToken.None).ConfigureAwait(false);
            return false;
        }
        catch (OperationCanceledException)
        {
            // 取消可能正好落在「已清空旧静态配置、尚未写入新地址」之间：恢复动作不能沿用已取消的 token
            await TryRestorePreviousDnsAsync(adapter, previous, previousAddresses, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// 写入失败后的尽力恢复：原为手动配置就按原列表逐条写回，原为自动获取或没有配置就改回 DHCP。
    /// <para>
    /// 必须按 <paramref name="previousAddresses"/> 的完整列表恢复：写入前会清空全部静态配置，
    /// 只写回主备两条会让第 3 条及以后永久丢失。
    /// </para>
    /// <para>
    /// 恢复本身失败只记日志，不改变调用方已得出的「设置 DNS 失败」结论（返回值仍是 false）。
    /// </para>
    /// </summary>
    private async Task TryRestorePreviousDnsAsync(
        AdapterInfo adapter,
        DnsPair? previous,
        IReadOnlyList<string> previousAddresses,
        CancellationToken cancellationToken)
    {
        string description;
        bool restored;

        if (previous is DnsPair original && original.IsStatic)
        {
            IReadOnlyList<string> targets = previousAddresses.Count > 0
                ? previousAddresses
                : new[] { original.Primary, original.Backup }.Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
            description = string.Join(" / ", targets);

            restored = await TryApplyDnsListWithNetshAsync(adapter, targets, cancellationToken).ConfigureAwait(false);
            if (!restored && targets.Count is > 0 and <= 2)
            {
                // 兜底脚本只能表达主备两条，仅在 netsh 完全失败且原配置不超过两条时再试
                var pair = new DnsPair(targets[0], targets.Count > 1 ? targets[1] : string.Empty, IsStatic: true);
                restored = await TryApplyWithPowerShellAsync(adapter, pair, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            // 写入前没有静态配置：恢复到「自动获取」即为原状态。
            // 走不取闸的核心方法：本方法由 ApplyCoreAsync 调用，那一层已经持有写闸。
            description = "自动获取";
            restored = await ResetToAutomaticCoreAsync(adapter, cancellationToken).ConfigureAwait(false);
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
        if (!_writeGate.Wait(0))
        {
            _log.Warn($"DNS 正在被另一处修改，本次改为自动获取已跳过（{adapter.Display}）", "DNS");
            return false;
        }

        try
        {
            return await ResetToAutomaticCoreAsync(adapter, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<bool> ResetToAutomaticCoreAsync(AdapterInfo adapter, CancellationToken cancellationToken)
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
                $"netsh 改为自动获取失败（{adapter.Display}）：{netsh.Diagnostic}，改用 PowerShell 重试",
                "DNS");
            ok = await ResetWithPowerShellAsync(adapter, cancellationToken).ConfigureAwait(false);
        }

        if (!ok)
        {
            _log.Error($"改为自动获取失败（{adapter.Display}）", "DNS");
            return false;
        }

        // 退出码为 0 不代表真的变成了自动获取：必须回读确认读取命令成功且静态配置已被清空，
        // 否则组策略/驱动拒绝写入、或回读失败都会向用户报告「假成功」。
        // 命令成功但没有解析到任何 DNS（null）才算「没有静态配置」；读取失败不能当作自动获取成功。
        DnsProbeResult current = await ProbeCurrentDnsAsync(adapter, cancellationToken).ConfigureAwait(false);
        if (!current.CommandSucceeded)
        {
            _log.Error($"改为自动获取后读取 DNS 失败（{adapter.Display}），无法确认是否已生效", "DNS");
            return false;
        }

        if (current.Value is { IsStatic: true } currentDns)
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
                $"netsh 清理旧 DNS 列表失败（{adapter.Display}）：{clearStatic.Diagnostic}，继续设置新 DNS",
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
                $"netsh 设置首选 DNS 失败（{adapter.Display}）：{setPrimary.Diagnostic}，改用 PowerShell 重试",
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
                _log.Warn($"添加备选 DNS 失败（{adapter.Display}）：{addBackup.Diagnostic}", "DNS");
            }
        }

        return true;
    }

    /// <summary>
    /// 按顺序写入一组静态 DNS：首个用 <c>source=static</c> 覆盖，其余用 <c>add index=N</c> 追加。
    /// <para>
    /// 与 <see cref="TryApplyWithNetshAsync"/> 的区别是不假设只有主备两条，用于把写入前的完整列表恢复回去。
    /// 先清空再逐条写：netsh 的 add 只能追加，旧列表不清会在恢复后多出未预期的地址。
    /// 单条失败只记日志并继续，能恢复多少算多少；返回值只表示是否全部恢复成功。
    /// </para>
    /// </summary>
    private async Task<bool> TryApplyDnsListWithNetshAsync(
        AdapterInfo adapter,
        IReadOnlyList<string> addresses,
        CancellationToken cancellationToken)
    {
        if (addresses.Count == 0)
        {
            return false;
        }

        var clearStatic = await _runNetshAsync(
            "netsh.exe",
            new[] { "interface", "ipv4", "set", "dnsservers", adapter.Name, "source=dhcp" },
            10000,
            cancellationToken).ConfigureAwait(false);

        if (!clearStatic.Succeeded)
        {
            _log.Warn(
                $"netsh 清理旧 DNS 列表失败（{adapter.Display}）：{clearStatic.Diagnostic}，继续逐条恢复",
                "DNS");
        }

        bool allRestored = true;
        for (int index = 0; index < addresses.Count; index++)
        {
            string address = addresses[index];
            string[] arguments = index == 0
                ? new[]
                {
                    "interface", "ipv4", "set", "dnsservers",
                    adapter.Name, "source=static", $"address={address}", "register=PRIMARY", "validate=no",
                }
                : new[]
                {
                    "interface", "ipv4", "add", "dnsservers",
                    adapter.Name, $"address={address}", $"index={index + 1}", "validate=no",
                };

            var outcome = await _runNetshAsync("netsh.exe", arguments, 10000, cancellationToken).ConfigureAwait(false);
            if (!outcome.Succeeded)
            {
                allRestored = false;
                _log.Warn(
                    $"恢复第 {index + 1} 个 DNS 地址失败（{adapter.Display}，{address}）：{outcome.Diagnostic}",
                    "DNS");
            }
        }

        return allRestored;
    }

    /// <summary>
    /// 备用路径：DnsClient 模块的 cmdlet，按接口索引寻址，
    /// 与 netsh 完全独立——两者同时失效的概率极低。
    /// <para>
    /// 脚本正文固定不变，索引与地址经环境变量传入：命令行里不出现任何外部数据，
    /// 从机制上消除命令拼接（IP 字面量校验仍作为纵深保留）。
    /// </para>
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

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [InterfaceIndexVariable] = adapter.Index.ToString(CultureInfo.InvariantCulture),
            [PrimaryDnsVariable] = dns.Primary,
        };

        if (!string.IsNullOrWhiteSpace(dns.Backup))
        {
            environment[BackupDnsVariable] = dns.Backup;
        }

        return await RunPowerShellDnsCommandAsync(
            SetDnsScript,
            environment,
            "Set-DnsClientServerAddress",
            adapter,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ResetWithPowerShellAsync(AdapterInfo adapter, CancellationToken cancellationToken)
    {
        if (adapter.Index <= 0)
        {
            return false;
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [InterfaceIndexVariable] = adapter.Index.ToString(CultureInfo.InvariantCulture),
        };

        return await RunPowerShellDnsCommandAsync(
            ResetDnsScript,
            environment,
            "ResetServerAddresses",
            adapter,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> RunPowerShellDnsCommandAsync(
        string script,
        IReadOnlyDictionary<string, string> environment,
        string operation,
        AdapterInfo adapter,
        CancellationToken cancellationToken)
    {
        string? output = await _runPowerShellScriptAsync(script, environment, PowerShellTimeoutMs, cancellationToken)
            .ConfigureAwait(false);

        if (output is null)
        {
            _log.Warn($"PowerShell {operation} 执行失败（{adapter.Display}）", "DNS");
            return false;
        }

        return output.Contains("ok", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>DNS 服务器地址必须是 IP 字面量：地址会进入 PowerShell 进程，其他字符一律拒绝。</summary>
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
    internal static bool AddressesMatch(string left, string right)
    {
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
    /// 回读结果是否与期望完全一致：命令成功、当前确为静态配置，且完整地址列表（主 + 可选备选）
    /// 在数量与每一项上都匹配（容忍 IPv6 映射前缀等写法差异）。
    /// </summary>
    private static bool MatchesAppliedDns(DnsProbeResult applied, DnsPair expected)
    {
        if (!applied.CommandSucceeded || applied.Value is not { IsStatic: true })
        {
            return false;
        }

        string[] expectedAddresses = string.IsNullOrWhiteSpace(expected.Backup)
            ? new[] { expected.Primary }
            : new[] { expected.Primary, expected.Backup };
        if (applied.Addresses.Count != expectedAddresses.Length)
        {
            return false;
        }

        for (int i = 0; i < expectedAddresses.Length; i++)
        {
            if (!AddressesMatch(applied.Addresses[i], expectedAddresses[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>解析 netsh 的 DNS 配置输出（实现见 <see cref="NetshOutputParser"/>）。</summary>
    internal static DnsPair? ParseDnsConfiguration(string output)
        => NetshOutputParser.ParseDnsConfiguration(output);

    /// <summary>生产默认 netsh 执行器：真实调用 netsh，输出按控制台 OEM 代码页解码。</summary>
    private static Task<ProcessOutcome> DefaultRunNetshAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMs,
        CancellationToken cancellationToken)
        => ProcessRunner.RunAsync(fileName, arguments, timeoutMs, cancellationToken);
}
