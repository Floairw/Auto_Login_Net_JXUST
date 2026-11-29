using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;
using AutoLoginNet.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using System.Text.RegularExpressions;

namespace AutoLoginNet.Tests;

/// <summary>
/// DNS 结果文件的「文件协议」测试：提权子进程写、主进程读，双方只靠这个文件和
/// 命令行参数 --dns-result 约定，因此字段名、时间与路径规则都属于兼容性契约。
/// 与 <c>DnsOperationResultTests</c>（ServiceTests.cs）互补，不重复其已有用例。
/// </summary>
[TestClass]
public sealed class DnsResultFileProtocolTests
{
    [TestMethod]
    public void WriteToThenReadFrom_PreservesCompletedAtOffset()
    {
        using var dir = new TempDirectory();
        string path = dir.File("dns-result.json");
        DateTimeOffset completedAt = new DateTimeOffset(2026, 10, 17, 21, 43, 48, TimeSpan.FromHours(8));

        DnsOperationResult.WriteTo(
            path,
            new DnsOperationResult(false, "automatic", "以太网", "改为自动获取失败", completedAt));

        DnsOperationResult? loaded = DnsOperationResult.ReadFrom(path);

        Assert.IsNotNull(loaded);
        Assert.IsFalse(loaded!.Success);
        Assert.AreEqual("automatic", loaded.Action);
        Assert.AreEqual(completedAt, loaded.CompletedAt, "完成时间应原样往返");
        Assert.AreEqual(completedAt.Offset, loaded.CompletedAt.Offset, "时区偏移也是协议的一部分，不能被归一化成 UTC");
        Assert.AreEqual(0, Directory.GetFiles(dir.Path, "*.tmp").Length, "原子写入的临时文件应已被移动");
    }

    [TestMethod]
    public void WriteTo_ProducesCamelCaseFieldsReadableByMainProcess()
    {
        using var dir = new TempDirectory();
        string path = dir.File("dns-result.json");

        DnsOperationResult.WriteTo(
            path,
            new DnsOperationResult(true, "apply", "以太网", "已应用", DateTimeOffset.Now));

        string json = File.ReadAllText(path);

        // 主进程用源生成的同一上下文读取，字段名必须保持 camelCase，否则升级前后会读成 null
        foreach (string field in new[] { "\"success\"", "\"action\"", "\"adapterDisplay\"", "\"message\"", "\"completedAt\"" })
        {
            Assert.IsTrue(json.Contains(field, StringComparison.Ordinal), $"结果文件应包含字段 {field}");
        }
    }

    [TestMethod]
    public void ResultPathArgument_IsTheDocumentedSwitch()
        => Assert.AreEqual("--dns-result", DnsResultFile.ResultPathArgument);

    [TestMethod]
    public void CreatePath_LivesInDataDirectoryAndMatchesNamingConvention()
    {
        string path = DnsResultFile.CreatePath();

        Assert.AreEqual(AppPaths.DataDirectory, Path.GetDirectoryName(path), "结果文件应放在应用数据目录");
        Assert.IsTrue(
            Regex.IsMatch(Path.GetFileName(path), "^dns-result-[0-9a-f]{32}\\.json$"),
            $"结果文件名应为 dns-result-{{32 位十六进制}}.json，实际为 {Path.GetFileName(path)}");
        Assert.AreNotEqual(path, DnsResultFile.CreatePath(), "并发操作需要互不覆盖的结果文件");
    }

    [TestMethod]
    public void WriteTo_CreatesMissingParentDirectories()
    {
        using var dir = new TempDirectory();
        string path = dir.File(Path.Combine("nested", "deeper", "dns-result.json"));

        DnsOperationResult.WriteTo(path, new DnsOperationResult(true, "apply", "x", "y", DateTimeOffset.Now));

        Assert.IsTrue(File.Exists(path), "结果文件应被原子写入，父目录需自动创建");
        Assert.IsNotNull(DnsOperationResult.ReadFrom(path));
    }

    [TestMethod]
    public void WriteTo_OverwritesPreviousResult()
    {
        using var dir = new TempDirectory();
        string path = dir.File("dns-result.json");

        DnsOperationResult.WriteTo(path, new DnsOperationResult(true, "apply", "x", "旧结果", DateTimeOffset.Now));
        DnsOperationResult.WriteTo(path, new DnsOperationResult(false, "automatic", "x", "新结果", DateTimeOffset.Now));

        DnsOperationResult? loaded = DnsOperationResult.ReadFrom(path);
        Assert.IsNotNull(loaded);
        Assert.IsFalse(loaded!.Success, "同一路径再次写入应覆盖旧结果");
        Assert.AreEqual("新结果", loaded.Message);
        Assert.AreEqual("automatic", loaded.Action);
    }

    [TestMethod]
    public void ReadFrom_EmptyOrNonObjectJson_ReturnsNull()
    {
        using var dir = new TempDirectory();

        Assert.IsNull(DnsOperationResult.ReadFrom(dir.File("missing.json")), "文件不存在应读成 null");

        string empty = dir.File("empty.json");
        File.WriteAllText(empty, string.Empty);
        Assert.IsNull(DnsOperationResult.ReadFrom(empty), "空文件应按损坏处理");

        string jsonNull = dir.File("null.json");
        File.WriteAllText(jsonNull, "null");
        Assert.IsNull(DnsOperationResult.ReadFrom(jsonNull), "JSON null 应读成 null");

        string array = dir.File("array.json");
        File.WriteAllText(array, "[]");
        Assert.IsNull(DnsOperationResult.ReadFrom(array), "非对象 JSON 应按损坏处理");
    }
}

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
    public void ApplyAsync_WhenBothCommandPathsFail_ReturnsFalseAndLogsError()
    {
        var log = new RecordingLogService();
        var service = new WindowsDnsService(new StubAdapterResolver(null), "1.1.1.1", log);
        // Index<=0 会让 PowerShell 兜底路径直接放弃，因此这里只依赖 netsh 对不存在网卡的失败
        var missing = new AdapterInfo(-1, "ALN_Test_" + Guid.NewGuid().ToString("N"), "10.0.0.1");

        bool ok = service.ApplyAsync(missing, new DnsPair("223.5.5.5", "223.6.6.6")).GetAwaiter().GetResult();

        Assert.IsFalse(ok, "两条命令路径都失败时应返回 false");
        Assert.IsTrue(log.Contains("netsh 设置首选 DNS 失败", LogLevel.Warning), "netsh 失败应记 Warn 说明将改用 PowerShell");
        Assert.IsTrue(log.Contains("设置 DNS 失败", LogLevel.Error), "两条路径均失败时应记 Error，供界面提示用户");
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

    [TestMethod]
    public async Task ApplyAsync_WhenBothCommandPathsFail_RestoresPreviousStaticDns()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114", "114.114.115.115");
        // 只让「写入新首选」失败；回滚写回原值必须成功，否则测不到「恢复成功」分支
        fake.StaticSetFails = address => address == "223.5.5.5";
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", "223.6.6.6"));

        Assert.IsFalse(ok);
        Assert.IsTrue(fake.HasStaticDns, "两条命令路径都失败后，必须恢复写入前的静态 DNS，不能留在半改状态");
        Assert.AreEqual("114.114.114.114", fake.StaticPrimary);
        Assert.IsTrue(
            fake.Commands.Any(command => command.Contains("address=114.114.114.114", StringComparison.Ordinal)),
            "应重新写回原首选 DNS");
        Assert.IsTrue(log.Contains("设置 DNS 失败", LogLevel.Error));
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
    }

    [TestMethod]
    public async Task ApplyAsync_WhenReadBackDoesNotMatch_RestoresPreviousDns()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithStatic("114.114.114.114");
        // netsh 退出码 0 但设置没生效（组策略/驱动拒绝写入）：只能靠回读发现，并恢复原配置
        fake.StaticSetIgnored = address => address == "223.5.5.5";
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", string.Empty));

        Assert.IsFalse(ok);
        Assert.AreEqual("114.114.114.114", fake.StaticPrimary, "回读未生效时要恢复原 DNS，而不是停在错误状态");
        Assert.IsTrue(log.Contains("DNS 设置未生效", LogLevel.Error));
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
    }

    [TestMethod]
    public async Task ApplyAsync_WhenPreviousWasAutomatic_RestoresDhcpOnFailure()
    {
        var log = new RecordingLogService();
        var fake = new FakeDnsCommandRunner().WithDhcp("10.16.1.3");
        fake.StaticSetFails = _ => true;
        var service = new WindowsDnsService(
            new StubAdapterResolver(null), "1.1.1.1", log, fake.RunNetshAsync, fake.RunPowerShellAsync);

        bool ok = await service.ApplyAsync(Adapter, new DnsPair("223.5.5.5", string.Empty));

        Assert.IsFalse(ok);
        Assert.IsTrue(
            fake.Commands.Any(command => command.Contains("source=dhcp", StringComparison.Ordinal)),
            "原为自动获取时，写入失败必须改回 DHCP，而不是写回某个静态地址");
        Assert.IsTrue(log.Contains("已恢复原 DNS 配置", LogLevel.Warning));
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
}

/// <summary>
/// 假 DNS 命令执行器：在内存里维护「静态 DNS / DHCP DNS」状态，按真实 netsh 的本地化输出格式渲染 show 结果，
/// 并解析 set/add dnsservers 命令（绝不启动真实进程）。可配置「命令失败」或「假成功」。
/// </summary>
internal sealed class FakeDnsCommandRunner
{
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

    /// <summary>PowerShell 兜底路径的输出；null 表示执行失败（默认即失败）。</summary>
    public string? PowerShellOutput { get; set; }

    public string? StaticPrimary { get; private set; }

    public string? StaticBackup => _staticBackup;

    public bool HasStaticDns => StaticPrimary is not null;

    public FakeDnsCommandRunner WithStatic(string primary, string? backup = null)
    {
        StaticPrimary = primary;
        _staticBackup = backup;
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
            return Task.FromResult(new ProcessOutcome(0, RenderShow(), string.Empty));
        }

        // interface ipv4 set dnsservers <网卡名> source=static address=<地址> register=PRIMARY validate=no
        if (args.Length == 9 && args[2] == "set" && args[5] == "source=static")
        {
            string address = args[6]["address=".Length..];
            if (StaticSetFails?.Invoke(address) == true)
            {
                return Task.FromResult(new ProcessOutcome(1, string.Empty, "拒绝访问。"));
            }

            if (StaticSetIgnored?.Invoke(address) == true)
            {
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            StaticPrimary = address;
            _staticBackup = null;
            return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
        }

        // interface ipv4 add dnsservers <网卡名> address=<地址> index=2 validate=no
        if (args.Length == 8 && args[2] == "add" && args[3] == "dnsservers")
        {
            _staticBackup = args[5]["address=".Length..];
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
            return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
        }

        return Task.FromResult(new ProcessOutcome(87, string.Empty, "参数错误。"));
    }

    public Task<string?> RunPowerShellAsync(string command, int timeoutMs, CancellationToken cancellationToken)
        => Task.FromResult(PowerShellOutput);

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
