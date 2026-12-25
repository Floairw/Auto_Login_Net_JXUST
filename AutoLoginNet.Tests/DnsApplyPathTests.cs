using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;
using AutoLoginNet.Processes;
using AutoLoginNet.Windows;
using System.Net;

namespace AutoLoginNet.Tests;

/// <summary>
/// <see cref="WindowsDnsService"/> 的可注入逻辑测试。
/// 进程调用（netsh / PowerShell）无法注入，因此这里只覆盖构造、网卡解析委托、
/// 候选列表与「命令必然失败」时的结果判定；不依赖真实网卡状态。
/// </summary>
[TestClass]
public sealed class WindowsDnsServiceInjectableTests
{
    [TestMethod]
    public void Constructor_NullResolver_Throws()
    {
        var ex = Assert.ThrowsExactly<ArgumentNullException>(
            () => new WindowsDnsService(null!, "1.1.1.1", new RecordingLogService()));
        Assert.AreEqual("resolver", ex.ParamName);
    }

    [TestMethod]
    public void Constructor_NullLog_Throws()
    {
        var ex = Assert.ThrowsExactly<ArgumentNullException>(
            () => new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", null!));
        Assert.AreEqual("log", ex.ParamName);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void GetActiveAdapterAsync_BlankCampusTarget_FallsBackToPublicDns(string campusTarget)
    {
        var adapter = new AdapterInfo(7, "以太网", "10.22.0.5");
        var resolver = new StubAdapterResolver(adapter);
        var service = new WindowsDnsService(resolver, campusTarget, new RecordingLogService());

        _ = service.GetActiveAdapterAsync().GetAwaiter().GetResult();

        Assert.AreEqual("1.1.1.1", resolver.LastTarget, "空白探测目标应回退到 1.1.1.1，否则解析网卡会失败");
    }

    [TestMethod]
    public void GetActiveAdapterAsync_ForwardsTargetAndCancellationToken()
    {
        var adapter = new AdapterInfo(7, "以太网", "10.22.0.5");
        var resolver = new StubAdapterResolver(adapter);
        var service = new WindowsDnsService(resolver, "10.22.187.75", new RecordingLogService());
        using var cts = new CancellationTokenSource();

        AdapterInfo? resolved = service.GetActiveAdapterAsync(cts.Token).GetAwaiter().GetResult();

        Assert.AreEqual(adapter, resolved, "应原样返回解析器选出的网卡");
        Assert.AreEqual("10.22.187.75", resolver.LastTarget, "校园网探测目标应透传给解析器");
        Assert.AreEqual(cts.Token, resolver.LastToken, "取消令牌应透传，便于提权等场景提前放弃");
    }

    [TestMethod]
    public void GetActiveAdapterAsync_WhenResolverFindsNothing_ReturnsNull()
    {
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", new RecordingLogService());

        Assert.IsNull(service.GetActiveAdapterAsync().GetAwaiter().GetResult());
    }

    [TestMethod]
    public void Providers_ExposeFiveDistinctPublicDnsPairs()
    {
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", new RecordingLogService());

        Assert.AreEqual(5, service.Providers.Count, "内置候选应为 5 个公共 DNS 提供商");

        var primaries = new HashSet<string>(StringComparer.Ordinal);
        foreach (DnsProvider provider in service.Providers)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(provider.Name), "提供商名称不能为空");
            Assert.IsTrue(IPAddress.TryParse(provider.Primary, out _), $"{provider.Name} 的首选地址应为合法 IPv4");
            Assert.IsTrue(IPAddress.TryParse(provider.Backup, out _), $"{provider.Name} 的备选地址应为合法 IPv4");
            Assert.AreNotEqual(provider.Primary, provider.Backup, $"{provider.Name} 的主备地址不应相同");
            Assert.IsTrue(primaries.Add(provider.Primary), $"{provider.Name} 的首选地址与其他提供商重复");
        }
    }

    [TestMethod]
    public void Providers_UseInjectedCandidates()
    {
        // dns.yaml 的候选由组合根注入，服务不再硬编码；注入后应原样返回
        var injected = new List<DnsProvider>
        {
            new("自定义 DNS", "9.9.9.9", "9.9.9.10"),
            new("自定义 DNS 2", "9.9.9.11", "9.9.9.12"),
        };
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", new RecordingLogService(), injected);

        Assert.AreEqual(2, service.Providers.Count, "应使用注入的候选列表，而不是内置的 5 个");
        CollectionAssert.AreEqual(
            injected.Select(provider => provider.Primary).ToArray(),
            service.Providers.Select(provider => provider.Primary).ToArray(),
            "注入的候选应原样返回");
        Assert.AreEqual("9.9.9.10", service.Providers[0].Backup, "备选地址也应原样保留");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void ApplyAsync_BlankPrimary_ReturnsFalseWithoutTouchingSystem(string primary)
    {
        var log = new RecordingLogService();
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", log);
        var adapter = new AdapterInfo(7, "以太网", "10.22.0.5");

        bool ok = service.ApplyAsync(adapter, new DnsPair(primary, "8.8.8.8")).GetAwaiter().GetResult();

        Assert.IsFalse(ok, "首选为空时应直接判定失败");
        Assert.AreEqual(0, log.Entries.Count, "首选为空时不应调用任何外部命令，也就不应产生日志");
    }

    [TestMethod]
    public void GetCurrentDnsAsync_ForNonexistentAdapter_ReturnsNullAndWarns()
    {
        var log = new RecordingLogService();
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", log);
        var missing = new AdapterInfo(-1, "ALN_Test_" + Guid.NewGuid().ToString("N"), "10.0.0.1");

        DnsPair? dns = service.GetCurrentDnsAsync(missing).GetAwaiter().GetResult();

        Assert.IsNull(dns, "netsh 找不到该网卡时应按读取失败返回 null，而不是抛异常");
        Assert.IsTrue(log.Contains("读取 DNS 失败", LogLevel.Warning), "读取失败应记 Warning 并带上网卡信息");
    }

    [TestMethod]
    public void ApplyAsync_WhenCurrentDnsCannotBeRead_RefusesToWrite()
    {
        var log = new RecordingLogService();
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", log);
        // Index<=0 会让 PowerShell 兜底路径直接放弃，因此这里只依赖 netsh 对不存在网卡的失败
        var missing = new AdapterInfo(-1, "ALN_Test_" + Guid.NewGuid().ToString("N"), "10.0.0.1");

        bool ok = service.ApplyAsync(missing, new DnsPair("223.5.5.5", "223.6.6.6")).GetAwaiter().GetResult();

        // 读不到写入前的配置就无法保证回滚，而「先清空旧静态配置」不可逆，因此必须拒绝写入
        Assert.IsFalse(ok, "读不到写入前的 DNS 时应拒绝写入");
        Assert.IsTrue(log.Contains("已取消本次写入", LogLevel.Error), "应记 Error 说明为什么没有写入");
        Assert.IsFalse(log.Contains("netsh 设置首选 DNS 失败", LogLevel.Warning), "拒绝写入时不应继续执行 set 命令");
    }

    [TestMethod]
    public void ResetToAutomaticAsync_ForNonexistentAdapter_ReturnsFalseAndLogsError()
    {
        var log = new RecordingLogService();
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", log);
        var missing = new AdapterInfo(-1, "ALN_Test_" + Guid.NewGuid().ToString("N"), "10.0.0.1");

        bool ok = service.ResetToAutomaticAsync(missing).GetAwaiter().GetResult();

        Assert.IsFalse(ok, "改回自动获取失败时应返回 false");
        Assert.IsTrue(log.Contains("改为自动获取失败", LogLevel.Error), "失败应记 Error 供界面提示");
    }
}

/// <summary>测试用网卡解析器：记录调用参数，返回预置网卡。</summary>
internal sealed class StubAdapterResolver : INetworkAdapterResolver
{
    private readonly AdapterInfo? _adapter;

    public StubAdapterResolver(AdapterInfo? adapter) => _adapter = adapter;

    public string? LastTarget { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public Task<AdapterInfo?> ResolveAsync(string? target = null, CancellationToken cancellationToken = default)
    {
        LastTarget = target;
        LastToken = cancellationToken;
        return Task.FromResult(_adapter);
    }

    public IReadOnlyList<AdapterInfo> ListAdapters()
        => _adapter is null ? Array.Empty<AdapterInfo>() : new[] { _adapter.Value };
}

/// <summary>
/// <see cref="WindowsDnsService"/> 的回滚与回读测试：通过注入的命令执行器驱动，
/// 覆盖「写入失败恢复原 DNS 配置」与「复位后回读确认」两条修复路径，不依赖真实网卡。
/// </summary>
[TestClass]
public sealed class WindowsDnsServiceRollbackTests
{
    private static AdapterInfo Adapter => new(7, "以太网", "10.22.0.5");

    /// <summary>
    /// 写入链路的两类失败（两条命令路径都失败 / 命令成功但回读未生效）都必须恢复写入前的静态 DNS：
    /// 原主备逐个写回、恢复成功记 Warning、失败原因按类型记 Error。
    /// </summary>
    [TestMethod]
    [DataRow("command-fails", "设置 DNS 失败")]
    [DataRow("readback-mismatch", "DNS 设置未生效")]
    public async Task ApplyAsync_WhenWriteFails_RestoresPreviousStaticDns(string fault, string expectedError)
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115");
        if (fault == "command-fails")
        {
            // 只让「写入新首选」失败；回滚写回原值必须成功，否则测不到「恢复成功」分支
            fake.StaticSetFails = address => address == "223.5.5.5";
        }
        else
        {
            // netsh 退出码 0 但设置没生效（组策略/驱动拒绝写入）：只能靠回读发现，并恢复原配置
            fake.StaticSetIgnored = address => address == "223.5.5.5";
        }

        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", "223.6.6.6"));

        Assert.IsFalse(ok);
        Assert.IsTrue(log.Contains(expectedError, LogLevel.Error), "失败原因必须具体：命令失败与回读未生效要能区分");
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
        Assert.AreEqual("114.114.114.114", fake.StaticPrimary, "写入前的首选 DNS 必须写回");
        Assert.AreEqual("114.114.115.115", fake.StaticBackup, "写入前的备选 DNS 也必须写回");
        Assert.IsTrue(
            fake.Commands.Any(command => command.Contains("address=114.114.114.114", StringComparison.Ordinal)),
            "应重新写回原首选 DNS");
    }

    [TestMethod]
    public async Task ApplyAsync_WhileAnotherWriteIsInFlight_IsRejectedInsteadOfInterleaving()
    {
        // 写闸回归：自动登录路径与界面开关是两个入口，改的是同一张网卡。
        // 交错时一路的 source=dhcp 会落在另一路的 set static 与回读校验之间，
        // 而回滚用的还是竞态前的探测值，网卡会停在半改状态且无法复原。
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");

        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        fake.BlockOnStaticSet = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };

        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        // 放到后台线程：闸门内的阻塞若落在测试线程上，entered 就永远等不到
        Task<bool> inFlight = Task.Run(() => service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", string.Empty)));
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "第一次写入应已进入 set static");

        bool second = await service.ResetToAutomaticAsync(Adapter);
        Assert.IsFalse(second, "写闸被占用时第二次写入必须直接失败，不能排队或交错");

        release.Set();
        Assert.IsTrue(await inFlight, "第一次写入应正常完成");
    }

    /// <summary>
    /// 写入失败时若原本没有静态 DNS（DHCP 下发或未配置），恢复动作必须是改回自动获取，
    /// 而不是写回某个静态地址。
    /// </summary>
    [TestMethod]
    [DataRow("dhcp")]
    [DataRow("no-config")]
    public async Task ApplyAsync_WhenPreviousWasAutomatic_RestoresDhcpOnFailure(string previous)
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner();
        if (previous == "dhcp")
        {
            fake.WithDhcp("10.16.1.3");
        }

        fake.StaticSetFails = _ => true;
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", string.Empty));

        Assert.IsFalse(ok);
        Assert.IsTrue(
            fake.Commands.Any(command => command.Contains("source=dhcp", StringComparison.Ordinal)),
            "原为自动获取 / 未配置时，写入失败必须改回 DHCP");
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
        Assert.IsTrue(log.Contains("自动获取", LogLevel.Warning), "恢复动作的说明应写明改回自动获取");
        Assert.IsNull(fake.StaticPrimary, "恢复后不应留下静态配置");
    }

    [TestMethod]
    public async Task ResetToAutomaticAsync_WhenCommandSucceedsButStaticRemains_ReturnsFalseAndLogsError()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");
        // netsh 退出码 0，但静态配置没被清掉：只信退出码会向用户报告假成功
        fake.DhcpResetIgnored = true;
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ResetToAutomaticAsync(Adapter);

        Assert.IsFalse(ok, "回读仍看到静态 DNS 时不能报告成功");
        Assert.IsTrue(fake.HasStaticDns);
        Assert.IsTrue(log.Contains("改为自动获取未生效", LogLevel.Error));
    }

    [TestMethod]
    public async Task ResetToAutomaticAsync_WhenStaticDnsCleared_ReturnsTrue()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ResetToAutomaticAsync(Adapter);

        Assert.IsTrue(ok);
        Assert.IsFalse(fake.HasStaticDns, "回读确认静态 DNS 已清空才返回 true");
        Assert.IsTrue(log.Contains("改为自动获取", LogLevel.Info));
    }

    /// <summary>
    /// 设置新 DNS 前必须先 source=dhcp 清空旧静态列表：只写首选会留下旧备选，
    /// 从「主+备」切到「仅主」时旧备选仍会生效。
    /// </summary>
    [TestMethod]
    [DataRow("223.6.6.6", false)]
    [DataRow("", true)]
    public async Task ApplyAsync_ClearsStaleStaticDnsBeforeSettingNewPrimary(string newBackup, bool expectNoBackup)
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115");
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", newBackup));

        Assert.IsTrue(ok, "命令成功且回读一致时应返回 true");
        int clearIndex = fake.Commands.FindIndex(
            command => command.Contains("source=dhcp", StringComparison.Ordinal));
        int setPrimaryIndex = fake.Commands.FindIndex(
            command => command.Contains("address=223.5.5.5", StringComparison.Ordinal));
        Assert.IsTrue(clearIndex >= 0, "设置主 DNS 前必须先 source=dhcp 清空旧静态列表");
        Assert.IsTrue(setPrimaryIndex > clearIndex, "清空旧列表必须发生在设置新主 DNS 之前");
        Assert.AreEqual("223.5.5.5", fake.StaticPrimary);
        if (expectNoBackup)
        {
            Assert.IsNull(fake.StaticBackup, "从「主+备」切到「仅主」时必须清掉旧备选");
        }
        else
        {
            Assert.AreEqual(newBackup, fake.StaticBackup, "旧备选必须被清掉，只留下新备选");
        }
    }

    /// <summary>
    /// 回读发现旧备选残留（添加备选被忽略 / 清空旧列表被忽略）都必须判定失败，
    /// 并把写入前的主备配置恢复回去。
    /// </summary>
    [TestMethod]
    [DataRow("add-backup-ignored")]
    [DataRow("clear-list-ignored")]
    public async Task ApplyAsync_WhenStaleBackupSurvivesReadBack_RestoresAndFails(string fault)
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115");
        if (fault == "add-backup-ignored")
        {
            // 所有命令退出码都是 0，但回读时旧备选仍在（模拟驱动/组策略回填旧值）：只比对首选会误判成功
            fake.AddBackupIgnored = address => address == "223.6.6.6";
            fake.StaleBackupOnIgnoredAdd = "114.114.115.115";
        }
        else
        {
            // 清空旧列表被拒绝（退出码 0 但配置未变），随后写首选也只替换首项，旧备选仍会生效
            fake.DhcpResetIgnored = true;
            fake.StaticSetKeepsBackup = true;
        }

        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(
            Adapter,
            fault == "add-backup-ignored"
                ? new DnsPair("223.5.5.5", "223.6.6.6")
                : new DnsPair("223.5.5.5", string.Empty));

        Assert.IsFalse(ok, "回读发现残留备选时必须判定失败");
        Assert.IsTrue(log.Contains("DNS 设置未生效", LogLevel.Error));
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
        Assert.AreEqual("114.114.114.114", fake.StaticPrimary, "应恢复原首选");
        Assert.AreEqual("114.114.115.115", fake.StaticBackup, "应恢复原备选");
    }

    [TestMethod]
    public async Task ApplyAsync_RejectsNonIpAddress()
    {
        // 地址会拼进 PowerShell 命令行，非 IP 字面量必须在执行前拦掉
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("1.1.1.1');calc;('", string.Empty));

        Assert.IsFalse(ok, "非 IP 的 DNS 地址必须被拒绝");
        Assert.AreEqual(0, fake.Commands.Count, "非法地址不得触发任何外部命令");
        Assert.IsTrue(log.Contains("拒绝写入非 IP 的 DNS 地址", LogLevel.Error));
    }

    [TestMethod]
    public async Task ApplyAsync_WhenCanceledDuringWrite_RestoresPreviousDns()
    {
        // 取消通常落在「已 source=dhcp 清空、尚未写入新地址」之间：必须把原配置写回去
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115");
        // 只取消「写入新地址」，恢复写回原值必须成功，否则测不到恢复分支
        fake.CancelOnStaticSet = address => address == "223.5.5.5";
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", "223.6.6.6")));

        Assert.AreEqual("114.114.114.114", fake.StaticPrimary, "取消后必须恢复原首选");
        Assert.AreEqual("114.114.115.115", fake.StaticBackup, "取消后必须恢复原备选");
    }

    [TestMethod]
    public async Task ApplyAsync_PowerShellFallback_PassesAddressesThroughEnvironment()
    {
        // 兜底路径是「固定脚本 + 环境变量传参」：脚本正文里不出现地址与索引，机制上不存在命令拼接
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");
        // 只让「写入新地址」失败：回滚写回原值必须走 netsh 成功，否则会多出一次 PowerShell 调用
        fake.StaticSetFails = address => address == "223.5.5.5";
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", "223.6.6.6"));

        Assert.IsFalse(ok, "PowerShell 没有输出时兜底路径按失败处理");
        Assert.AreEqual(1, fake.PowerShellScripts.Count, "netsh 写首选失败后应执行一次 PowerShell 脚本");
        string script = fake.PowerShellScripts[0];
        Assert.IsFalse(script.Contains("223.5.5.5", StringComparison.Ordinal), "首选地址不得拼进脚本正文");
        Assert.IsFalse(script.Contains("223.6.6.6", StringComparison.Ordinal), "备选地址不得拼进脚本正文");

        IReadOnlyDictionary<string, string> environment = fake.PowerShellEnvironments[0];
        Assert.AreEqual("223.5.5.5", environment["ALN_DNS_PRIMARY"], "首选地址应经环境变量传入");
        Assert.AreEqual("223.6.6.6", environment["ALN_DNS_BACKUP"], "备选地址应经环境变量传入");
        Assert.AreEqual("7", environment["ALN_IF_INDEX"], "接口索引同样走环境变量（脚本内 [int]$env:ALN_IF_INDEX）");
    }

    [TestMethod]
    public async Task ApplyAsync_WhenThreeStaticDnsConfigured_RestoresAllOnFailure()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115", "114.114.116.116");
        // 只让「写入新首选」失败，回滚写回原列表必须成功
        fake.StaticSetFails = address => address == "223.5.5.5";
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", "223.6.6.6"));

        Assert.IsFalse(ok);
        Assert.IsTrue(
            fake.Commands.Any(command => command.Contains("address=114.114.116.116", StringComparison.Ordinal)
                && command.Contains("index=3", StringComparison.Ordinal)),
            "写入前会清空全部静态 DNS，第 3 条必须按 index=3 逐条写回，否则永久丢失");
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
    }

    [TestMethod]
    public async Task ApplyAsync_WhenStaleThirdDnsAddressSurvivesReadBack_RestoresFullListAndFails()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115", "114.114.116.116");
        // 清空旧列表被忽略（退出码 0 但配置未变）：新主备之后仍残留旧的第 3 条地址
        fake.DhcpResetIgnored = true;
        fake.StaticSetKeepsBackup = true;
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", "223.6.6.6"));

        Assert.IsFalse(ok, "回读地址数量与期望不一致（多出旧的第 3 条）时必须判定失败");
        Assert.IsTrue(log.Contains("DNS 设置未生效", LogLevel.Error));
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
        Assert.IsTrue(
            fake.Commands.Any(command => command.Contains("address=114.114.116.116", StringComparison.Ordinal)
                && command.Contains("index=3", StringComparison.Ordinal)),
            "按原完整列表回滚时必须写回第 3 条 DNS");
    }

    [TestMethod]
    public async Task ResetToAutomaticAsync_WhenReadBackCommandFails_ReturnsFalseAndLogsError()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");
        // 复位命令本身成功清掉静态配置，但随后回读命令失败：读取失败不能当作自动获取成功
        fake.ShowFails = true;
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ResetToAutomaticAsync(Adapter);

        Assert.IsFalse(ok, "复位后回读命令失败时必须返回 false");
        Assert.IsFalse(fake.HasStaticDns, "前置条件：复位命令应已清掉静态配置");
        Assert.IsTrue(log.Contains("改为自动获取后读取 DNS 失败", LogLevel.Error), "回读失败应记 Error 说明未确认生效");
        Assert.IsTrue(log.Contains("无法确认是否已生效", LogLevel.Error));
    }

}

/// <summary>
/// 假 DNS 命令执行器：在内存里维护「静态 DNS / DHCP DNS」状态，按真实 netsh 的本地化输出格式渲染 show 结果，
/// 并解析 set/add dnsservers 命令（绝不启动真实进程）。可配置「命令失败」或「假成功」。
/// </summary>
internal sealed class FakeDnsCommandRunner
{
    private readonly List<string> _staticExtras = new();
    private string? _staticBackup;
    private string? _dhcpPrimary;
    private string? _dhcpBackup;

    public List<string> Commands { get; } = new();

    /// <summary>返回 true 表示这次写入静态 DNS（source=static）以非 0 退出码失败。</summary>
    public Func<string, bool>? StaticSetFails { get; set; }

    /// <summary>返回 true 表示这次写入静态 DNS 退出码为 0 但配置不变（模拟组策略/驱动拒绝写入）。</summary>
    public Func<string, bool>? StaticSetIgnored { get; set; }

    /// <summary>true 表示「改回自动获取」退出码为 0 但静态配置没被清掉。</summary>
    public bool DhcpResetIgnored { get; set; }

    /// <summary>返回 true 表示这次添加备选 DNS（index=2）退出码为 0 但配置不变（模拟驱动/组策略拒绝写入）。</summary>
    public Func<string, bool>? AddBackupIgnored { get; set; }

    /// <summary>添加备选被忽略时回读仍看到的旧备选地址；null 表示备选确实没写上。</summary>
    public string? StaleBackupOnIgnoredAdd { get; set; }

    /// <summary>true 表示写入静态 DNS 时保留旧备选（真实 netsh 只替换首项，不清 index=2 及以后）。</summary>
    public bool StaticSetKeepsBackup { get; set; }

    /// <summary>PowerShell 兜底路径的输出；null 表示执行失败（默认即失败）。</summary>
    public string? PowerShellOutput { get; set; }

    /// <summary>兜底路径收到的脚本正文（不应含任何地址）。</summary>
    public List<string> PowerShellScripts { get; } = new();

    /// <summary>兜底路径收到的环境变量（地址与索引都走这里）。</summary>
    public List<IReadOnlyDictionary<string, string>> PowerShellEnvironments { get; } = new();

    /// <summary>true 表示 show dnsservers 返回失败（模拟网卡不存在或命令被拦截）。</summary>
    public bool ShowFails { get; set; }

    /// <summary>返回 true 表示这次写入静态 DNS 时抛出取消异常（模拟写入过程中被取消）。</summary>
    public Func<string, bool>? CancelOnStaticSet { get; set; }

    /// <summary>写入静态 DNS 时阻塞到测试显式放行，用来构造「另一次写入正在飞行」的窗口。</summary>
    public Action? BlockOnStaticSet { get; set; }

    public string? StaticPrimary { get; private set; }

    public string? StaticBackup => _staticBackup;

    public bool HasStaticDns => StaticPrimary is not null;

    public FakeDnsCommandRunner WithStatic(string primary, string? backup = null, params string[] extra)
    {
        StaticPrimary = primary;
        _staticBackup = backup;
        _staticExtras.Clear();
        _staticExtras.AddRange(extra);
        return this;
    }

    public FakeDnsCommandRunner WithDhcp(string primary, string? backup = null)
    {
        _dhcpPrimary = primary;
        _dhcpBackup = backup;
        return this;
    }

    public Task<ProcessOutcome> RunNetshAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        Assert.AreEqual("netsh.exe", fileName, "被测服务只应执行 netsh.exe");
        string[] args = arguments.ToArray();
        Commands.Add(string.Join(" ", args));

        // interface ipv4 show dnsservers <网卡名>
        if (args.Length == 5 && args[2] == "show" && args[3] == "dnsservers")
        {
            if (ShowFails)
            {
                return Task.FromResult(new ProcessOutcome(1, string.Empty, "系统找不到指定的文件。"));
            }

            return Task.FromResult(new ProcessOutcome(0, RenderShow(), string.Empty));
        }

        // interface ipv4 set dnsservers <网卡名> source=static address=<地址> register=PRIMARY validate=no
        if (args.Length == 9 && args[2] == "set" && args[5] == "source=static")
        {
            string address = args[6]["address=".Length..];
            BlockOnStaticSet?.Invoke();
            if (CancelOnStaticSet?.Invoke(address) == true)
            {
                throw new OperationCanceledException("写入过程中被取消");
            }
            if (StaticSetFails?.Invoke(address) == true)
            {
                return Task.FromResult(new ProcessOutcome(1, string.Empty, "拒绝访问。"));
            }

            if (StaticSetIgnored?.Invoke(address) == true)
            {
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            StaticPrimary = address;
            if (!StaticSetKeepsBackup)
            {
                _staticBackup = null;
                _staticExtras.Clear();
            }
            return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
        }

        // interface ipv4 add dnsservers <网卡名> address=<地址> index=2 validate=no
        if (args.Length == 8 && args[2] == "add" && args[3] == "dnsservers")
        {
            string address = args[5]["address=".Length..];
            if (AddBackupIgnored?.Invoke(address) == true)
            {
                // 退出码 0 但配置没变；可保留一个残留旧备选，模拟驱动/组策略回填旧值
                _staticBackup = StaleBackupOnIgnoredAdd;
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            // index=2 是备选地址，其余是第 3 条及以后（Windows 允许两条以上静态 DNS）
            if (args[6] == "index=2")
            {
                _staticBackup = address;
            }
            else
            {
                _staticExtras.Add(address);
            }

            return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
        }

        // interface ipv4 set dnsservers <网卡名> source=dhcp
        if (args.Length == 6 && args[2] == "set" && args[5] == "source=dhcp")
        {
            if (DhcpResetIgnored)
            {
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            StaticPrimary = null;
            _staticBackup = null;
            _staticExtras.Clear();
            return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
        }

        return Task.FromResult(new ProcessOutcome(87, string.Empty, "参数错误。"));
    }

    public Task<string?> RunPowerShellAsync(
        string script,
        IReadOnlyDictionary<string, string> environment,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        PowerShellScripts.Add(script);
        PowerShellEnvironments.Add(environment);
        return Task.FromResult(PowerShellOutput);
    }

    /// <summary>按真实 netsh 的本地化输出格式渲染：静态小节优先，没有静态时给出 DHCP 小节。</summary>
    private string RenderShow()
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine("接口 \"以太网\" 的配置");
        if (HasStaticDns)
        {
            builder.AppendLine($"    静态配置的 DNS 服务器:    {StaticPrimary}");
            if (!string.IsNullOrEmpty(_staticBackup))
            {
                builder.AppendLine($"                              {_staticBackup}");
            }

            foreach (string extra in _staticExtras)
            {
                builder.AppendLine($"                              {extra}");
            }
        }
        else
        {
            builder.AppendLine("    静态配置的 DNS 服务器:    None");
        }

        if (!string.IsNullOrEmpty(_dhcpPrimary))
        {
            builder.AppendLine($"    通过 DHCP 配置的 DNS 服务器:  {_dhcpPrimary}");
            if (!string.IsNullOrEmpty(_dhcpBackup))
            {
                builder.AppendLine($"                                  {_dhcpBackup}");
            }
        }

        builder.AppendLine("    用哪个后缀注册:           仅主后缀");
        return builder.ToString();
    }
}
