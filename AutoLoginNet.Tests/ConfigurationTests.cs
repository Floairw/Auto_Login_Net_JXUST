using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;
using AutoLoginNet.Updates;
using System.Collections.Concurrent;

namespace AutoLoginNet.Tests;

/// <summary>
/// 默认值与 Normalize 的静默修正（越界夹取、空值回退）。
/// 体检层「只报告不修改」由 ConfigValidatorTests 覆盖，两层互补而非重复。
/// </summary>
[TestClass]
public sealed class AppOptionsTests
{
    [TestMethod]
    public void Defaults_MatchJxustEnvironment()
    {
        var options = new AppOptions();

        Assert.AreEqual("10.17.8.18", options.Auth.Host);
        Assert.AreEqual(801, options.Auth.Port);
        Assert.AreEqual(3, options.Auth.HttpTimeoutSeconds, "HTTP 默认超时 3 秒");
        Assert.AreEqual("/eportal/portal/login", options.Auth.LoginPath);
        Assert.AreEqual("dr1003", options.Auth.LoginCallback);
        Assert.AreEqual("baidu.com", options.Probes.ExternalProbeHost);
        Assert.IsTrue(options.Hosts.Enabled, "默认启用校内域名解析");
        Assert.IsTrue(options.SniFix.Enabled, "默认启用 SNI 修复");
        Assert.IsFalse(options.SniFix.IsGroupEnabled(SniFixGroup.QoderCn), "Qoder CN 分组默认关闭");
        Assert.AreEqual(5, options.Dns.Providers.Count, "默认 5 个公共 DNS 提供商");
        Assert.AreEqual(UpdateChannel.Stable, options.Update.Channel, "更新通道默认稳定版");
    }

    [TestMethod]
    public void BuildLoginUri_IncludesHostPortAndPath()
    {
        var options = new AppOptions();
        Uri uri = options.BuildLoginUri();

        Assert.AreEqual("http", uri.Scheme);
        Assert.AreEqual("10.17.8.18", uri.Host);
        Assert.AreEqual(801, uri.Port);
        Assert.AreEqual("/eportal/portal/login", uri.AbsolutePath);
    }

    [TestMethod]
    public void BuildLoginUri_AddsLeadingSlashWhenMissing()
    {
        var options = new AppOptions();
        options.Auth.LoginPath = "eportal/portal/login";

        Assert.AreEqual("/eportal/portal/login", options.BuildLoginUri().AbsolutePath);
    }

    [TestMethod]
    public void Normalize_ClampsOutOfRangeValues()
    {
        var options = new AppOptions();
        options.Auth.Port = 99999;
        options.Auth.HttpTimeoutSeconds = 0;
        options.Logging.MaxFileSizeMb = -5;
        options.Startup.NetworkReadyMaxRetries = 0;
        options.Probes.ExternalProbeTimeoutMs = 5;

        options.Normalize();

        Assert.AreEqual(65535, options.Auth.Port, "端口被夹到上限 65535");
        Assert.AreEqual(1, options.Auth.HttpTimeoutSeconds, "HTTP 超时被夹到下限 1 秒");
        Assert.AreEqual(1, options.Logging.MaxFileSizeMb, "日志文件上限被夹到下限 1 MB");
        Assert.AreEqual(1, options.Startup.NetworkReadyMaxRetries, "网络就绪重试被夹到下限 1 次");
        Assert.AreEqual(200, options.Probes.ExternalProbeTimeoutMs, "探测超时被夹到下限 200 毫秒");
    }

    [TestMethod]
    public void Normalize_FillsBlankRequiredFields()
    {
        var options = new AppOptions();
        options.Auth.Host = "   ";
        options.Probes.ExternalProbeHost = "";
        options.Auth.LoginPath = "";

        options.Normalize();

        Assert.AreEqual("10.17.8.18", options.Auth.Host, "空白服务器地址回退内置地址");
        Assert.AreEqual("baidu.com", options.Probes.ExternalProbeHost, "空白外网探测主机回退内置值");
        Assert.AreEqual("/eportal/portal/login", options.Auth.LoginPath, "空白登录路径回退默认路径");
        Assert.AreEqual("http://10.17.8.18/", options.Probes.CampusProbeUrl, "空白校园网探测地址按认证服务器地址拼出");
    }

    [TestMethod]
    public void Normalize_DeduplicatesAndTrimsPingTargets()
    {
        var options = new AppOptions();
        options.Tools.PingTargets = new List<string> { " baidu.com ", "baidu.com", "", "  ", "1.1.1.1" };

        options.Normalize();

        CollectionAssert.AreEqual(new[] { "baidu.com", "1.1.1.1" }, options.Tools.PingTargets.ToArray());
    }

    [TestMethod]
    public void Normalize_EmptyPingTargets_FallsBackToDefault()
    {
        var options = new AppOptions();
        options.Tools.PingTargets = new List<string>();

        options.Normalize();

        CollectionAssert.AreEqual(
            new[] { "10.17.8.18", "baidu.com", "223.5.5.5", "www.jxust.edu.cn" },
            options.Tools.PingTargets.ToArray(),
            "空列表应回退内置探测目标");
    }

    [TestMethod]
    public void Normalize_EmptyDnsProviders_FallsBackToDefault()
    {
        var options = new AppOptions();
        options.Dns.Providers = new List<DnsProvider>();

        options.Normalize();

        Assert.AreEqual(5, options.Dns.Providers.Count, "空列表应回退 5 个内置提供商");
        CollectionAssert.AreEquivalent(
            new[] { "114.114.114.114", "223.5.5.5", "119.29.29.29", "8.8.8.8", "1.1.1.1" },
            options.Dns.Providers.Select(p => p.Primary).ToArray());
    }

    [TestMethod]
    public void Normalize_DnsProviders_TrimAndSkipBlankPrimary()
    {
        var options = new AppOptions();
        options.Dns.Providers = new List<DnsProvider>
        {
            new(" A ", " 1.1.1.1 ", " 1.0.0.1 "),
            new("重复", "1.1.1.1", "1.0.0.1"),
            new("坏条目", "  ", ""),
            null!,
        };

        options.Normalize();

        Assert.AreEqual(1, options.Dns.Providers.Count);
        Assert.AreEqual("1.1.1.1", options.Dns.Providers[0].Primary);
        Assert.AreEqual("1.0.0.1", options.Dns.Providers[0].Backup);
    }

    [TestMethod]
    public void Normalize_SniGroups_FillsMissingBuiltInDomains()
    {
        var options = new AppOptions();
        options.SniFix.Groups = new Dictionary<string, SniFixGroupOptions>
        {
            [SniFixTargets.ToKey(SniFixGroup.TencentHttpDns)] = new()
            {
                Enabled = true,
                Domains = new List<SniFixDomain> { new("dns.qq.com", "119.29.29.229") },
            },
        };

        options.Normalize();

        Assert.IsTrue(options.SniFix.IsGroupEnabled(SniFixGroup.TencentHttpDns));
        Assert.IsFalse(options.SniFix.IsGroupEnabled(SniFixGroup.UuRemote));
        CollectionAssert.AreEqual(
            new[]
            {
                "api.nrd.nie.163.com", "api-dcdn.nrd.nie.163.com", "api-event.nrd.nie.163.com",
                "api-ipv4.nrd.nie.163.com", "relay-mg-3303-d.nrd.nie.163.com", "uu.163.com",
            },
            options.SniFix.GetDomains(SniFixGroup.UuRemote).Select(d => d.Host).ToArray(),
            "缺失分组补内置域名");
        Assert.IsTrue(options.SniFix.GetDomains(SniFixGroup.TencentHttpDns).Count >= 5, "已配置分组补缺的内置域名");
        Assert.IsTrue(
            options.SniFix.GetDomains(SniFixGroup.UuAccelerator).Any(d => d.Host == "baike.uu.163.com"),
            "版本升级后新增的内置域名应补进已有配置");
        SniFixDomain qoderGateway = options.SniFix.GetDomains(SniFixGroup.QoderCn).Single(d => d.Host == "gateway.qoder.com.cn");
        Assert.IsTrue(qoderGateway.PreferFallbackIp, "升级补入的 Qoder CN 域名应固定使用可达入口");
    }

    [TestMethod]
    public void Normalize_ConcurrentWithHostsEnumeration_DoesNotThrow()
    {
        var options = new AppOptions();
        options.Hosts.Entries = CreateCustomHostsEntries();

        var errors = new ConcurrentQueue<Exception>();
        using var stop = new CancellationTokenSource();
        var reader = new Thread(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    foreach (HostsEntry entry in options.Hosts.Entries)
                    {
                        _ = entry.HostName;
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        });

        reader.Start();

        for (int i = 0; i < 200; i++)
        {
            // 每轮都换成「缺少内置规则」的列表，逼 Normalize 走补齐内置规则的分支
            options.Hosts.Entries = CreateCustomHostsEntries();
            options.Normalize();
        }

        stop.Cancel();
        reader.Join();

        Assert.AreEqual(
            0,
            errors.Count,
            $"后台枚举 hosts 列表时 Normalize 抛异常：{errors.FirstOrDefault()?.GetType().Name}");
    }

    /// <summary>不含内置规则的 hosts 列表（触发 Normalize 的补齐逻辑）。</summary>
    private static List<HostsEntry> CreateCustomHostsEntries()
        => Enumerable.Range(0, 256)
            .Select(i => new HostsEntry("10.0.0.1", $"h{i}.jxust.edu.cn", string.Empty))
            .ToList();

    [TestMethod]
    public void SniFix_UuAndUdpDns_DefaultsMatchLegacyHardcodedValues()
    {
        var options = new AppOptions();

        // 配置化之前写死在 UuProtocolDisguiser / UdpAddressResolver 里的实测值必须原样保留
        Assert.AreEqual(10, options.SniFix.Uu.TcpChunkSize);
        Assert.AreEqual(15, options.SniFix.Uu.TcpChunkDelayMs);
        Assert.AreEqual(9999, options.SniFix.Uu.UdpProbePort);
        CollectionAssert.AreEquivalent(new[] { 8764, 8080 }, options.SniFix.Uu.TcpPorts.ToArray());
        Assert.AreEqual(6, options.SniFix.Uu.HostIps.Count, "默认 6 个 UU 服务器 IP");

        CollectionAssert.AreEqual(
            new[] { "223.5.5.5", "114.114.114.114" },
            options.SniFix.UdpDns.Servers.ToArray());
        Assert.AreEqual(2000, options.SniFix.UdpDns.TimeoutMs);
        Assert.AreEqual(300, options.SniFix.UdpDns.CacheSeconds);

        // 配置缺省必须与运行时缺省共用同一组值，避免两边走偏
        var disguiseDefaults = new UuDisguiseOptions();
        Assert.AreEqual(disguiseDefaults.TcpChunkSize, options.SniFix.Uu.TcpChunkSize);
        Assert.AreEqual(disguiseDefaults.TcpChunkDelayMs, options.SniFix.Uu.TcpChunkDelayMs);
        Assert.AreEqual(disguiseDefaults.UdpProbePort, options.SniFix.Uu.UdpProbePort);
        CollectionAssert.AreEqual(disguiseDefaults.TcpPorts.ToArray(), options.SniFix.Uu.TcpPorts.ToArray());
        CollectionAssert.AreEqual(disguiseDefaults.HostIps.ToArray(), options.SniFix.Uu.HostIps.ToArray());
    }

    [TestMethod]
    public void SniFixUuOptions_ToDisguiseOptions_CarriesConfiguredValues()
    {
        var uu = new SniFixUuOptions
        {
            TcpChunkSize = 12,
            TcpChunkDelayMs = 20,
            UdpProbePort = 8888,
            TcpPorts = new List<int> { 1234, 5678 },
            HostIps = new List<string> { "42.186.111.140" },
        };

        UuDisguiseOptions mapped = uu.ToDisguiseOptions();

        Assert.AreEqual(12, mapped.TcpChunkSize);
        Assert.AreEqual(20, mapped.TcpChunkDelayMs);
        Assert.AreEqual(8888, mapped.UdpProbePort);
        CollectionAssert.AreEqual(new[] { 1234, 5678 }, mapped.TcpPorts.ToArray());
        CollectionAssert.AreEqual(new[] { "42.186.111.140" }, mapped.HostIps.ToArray());
    }

    [TestMethod]
    public void Normalize_SniFixTuning_ClampsOutOfRangeValues()
    {
        var options = new AppOptions();
        options.SniFix.Uu.TcpChunkSize = 5000;
        options.SniFix.Uu.TcpChunkDelayMs = -10;
        options.SniFix.Uu.UdpProbePort = 70000;
        options.SniFix.Uu.TcpPorts = new List<int> { 0, 70000, 443, 443 };
        options.SniFix.Uu.HostIps = new List<string> { " ", "42.186.111.140", "42.186.111.140" };
        options.SniFix.UdpDns.TimeoutMs = 5;
        options.SniFix.UdpDns.CacheSeconds = -1;
        options.SniFix.UdpDns.Servers = new List<string> { " 9.9.9.9 ", "9.9.9.9", " ", "8.8.8.8" };

        options.Normalize();

        Assert.AreEqual(1460, options.SniFix.Uu.TcpChunkSize);
        Assert.AreEqual(0, options.SniFix.Uu.TcpChunkDelayMs);
        Assert.AreEqual(65535, options.SniFix.Uu.UdpProbePort);
        CollectionAssert.AreEqual(new[] { 443 }, options.SniFix.Uu.TcpPorts.ToArray());
        CollectionAssert.AreEqual(new[] { "42.186.111.140" }, options.SniFix.Uu.HostIps.ToArray());
        Assert.AreEqual(100, options.SniFix.UdpDns.TimeoutMs);
        Assert.AreEqual(0, options.SniFix.UdpDns.CacheSeconds);
        CollectionAssert.AreEqual(new[] { "9.9.9.9", "8.8.8.8" }, options.SniFix.UdpDns.Servers.ToArray());

        options.SniFix.Uu.TcpChunkSize = 0;
        options.SniFix.Uu.TcpChunkDelayMs = 99999;
        options.SniFix.UdpDns.TimeoutMs = 99999;
        options.SniFix.UdpDns.CacheSeconds = 99999;

        options.Normalize();

        Assert.AreEqual(1, options.SniFix.Uu.TcpChunkSize);
        Assert.AreEqual(1000, options.SniFix.Uu.TcpChunkDelayMs);
        Assert.AreEqual(10000, options.SniFix.UdpDns.TimeoutMs);
        Assert.AreEqual(3600, options.SniFix.UdpDns.CacheSeconds);
    }

    [TestMethod]
    public void Normalize_SniFixTuning_EmptyListsFallBackToDefaults()
    {
        var options = new AppOptions();
        options.SniFix.Uu.TcpPorts = new List<int>();
        options.SniFix.Uu.HostIps = new List<string>();
        options.SniFix.UdpDns.Servers = new List<string>();

        options.Normalize();

        CollectionAssert.AreEquivalent(new[] { 8764, 8080 }, options.SniFix.Uu.TcpPorts.ToArray());
        Assert.AreEqual(6, options.SniFix.Uu.HostIps.Count);
        CollectionAssert.AreEqual(
            new[] { "223.5.5.5", "114.114.114.114" },
            options.SniFix.UdpDns.Servers.ToArray());
    }

    [TestMethod]
    public void CloneAndCopyFrom_KeepMutableStateIndependentAndSharedInstancesAlive()
    {
        // 保存前在副本上编辑：副本与原配置的嵌套集合互不共享；同步回原实例时保留对象引用
        var original = new AppOptions();
        original.Normalize();

        AppOptions clone = original.Clone();
        clone.Auth.Host = "10.0.0.9";
        clone.Tools.PingTargets.Clear();
        clone.Hosts.Entries.Clear();
        clone.SniFix.Groups.Clear();
        clone.SniFix.Uu.TcpPorts.Clear();

        Assert.AreEqual("10.17.8.18", original.Auth.Host, "修改副本不得影响原配置");
        Assert.IsTrue(original.Tools.PingTargets.Count > 0, "修改副本的列表不得影响原配置");
        Assert.IsTrue(original.Hosts.Entries.Count > 0, "修改副本的 hosts 列表不得影响原配置");
        Assert.IsTrue(original.SniFix.Groups.Count > 0, "修改副本的 SNI 分组不得影响原配置");
        Assert.IsTrue(original.SniFix.Uu.TcpPorts.Count > 0, "修改副本的 UU 端口列表不得影响原配置");

        AuthOptions auth = original.Auth;
        SniFixOptions sniFix = original.SniFix;
        original.CopyFrom(clone);

        Assert.AreSame(auth, original.Auth, "同步应保留嵌套配置对象的引用");
        Assert.AreSame(sniFix, original.SniFix, "同步应保留嵌套配置对象的引用");
        Assert.AreEqual("10.0.0.9", original.Auth.Host);
        Assert.AreEqual(0, original.Tools.PingTargets.Count);
        Assert.AreEqual(0, original.SniFix.Groups.Count);
        Assert.AreNotSame(clone.SniFix.Groups, original.SniFix.Groups, "同步后的集合不得与来源共享");
        Assert.AreNotSame(clone.Tools.PingTargets, original.Tools.PingTargets, "同步后的集合不得与来源共享");
    }
}

[TestClass]
public sealed class YamlSettingsServiceTests
{
    private static YamlSettingsService Create(string directory, RecordingLogService? log = null)
        => new(directory, log ?? new RecordingLogService());

    [TestMethod]
    public void Load_MissingFiles_ReturnsDefaultsWithoutLoadFailure()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        AppOptions options = service.Load();

        Assert.AreEqual("10.17.8.18", options.Auth.Host);
        Assert.AreEqual(801, options.Auth.Port);
        Assert.AreEqual(0, Directory.GetFiles(dir.Path).Length, "全新安装不主动生成配置文件");
        Assert.IsFalse(service.LoadFailed, "首次启动（文件缺失）不算加载失败");
        Assert.IsNull(service.LoadErrorDetail);
        Assert.IsTrue(service.Save(new AppOptions()).Succeeded, "没有加载失败时保存应正常");
    }

    [TestMethod]
    public void Save_CreatesSixYamlFiles()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        SettingsSaveResult result = service.Save(new AppOptions());

        Assert.IsTrue(result.Succeeded, "全部文件写入成功时应返回成功");
        foreach (string name in new[] { "auth.yaml", "app.yaml", "dns.yaml", "hosts.yaml", "sni-fix.yaml", "tools.yaml" })
        {
            Assert.IsTrue(File.Exists(dir.File(name)), $"缺少配置文件 {name}");
        }

        Assert.AreEqual(0, Directory.GetFiles(dir.Path, "*.tmp.*").Length, "原子写不应残留临时文件");
    }

    [TestMethod]
    public void Save_WhenFileCannotBeWritten_ReportsFailureAndKeepsOtherFiles()
    {
        using var dir = new TempDirectory();
        // 用同名目录占住 auth.yaml，模拟单个文件写入失败
        Directory.CreateDirectory(dir.File("auth.yaml"));

        var log = new RecordingLogService();
        SettingsSaveResult result = Create(dir.Path, log).Save(new AppOptions());

        Assert.IsFalse(result.Succeeded, "写入失败应上报给调用方，而不是被吞掉");
        Assert.IsTrue(result.FailedFileNames.Contains("auth.yaml"), "失败结果应包含写入失败的文件名");
        string message = result.ErrorMessage ?? string.Empty;
        Assert.IsTrue(message.Contains("auth.yaml", StringComparison.Ordinal), "错误说明应包含失败的文件名");
        Assert.IsTrue(log.Contains("auth.yaml"), "写入失败应留下日志");

        foreach (string name in new[] { "app.yaml", "dns.yaml", "hosts.yaml", "sni-fix.yaml", "tools.yaml" })
        {
            Assert.IsTrue(File.Exists(dir.File(name)), $"单个文件失败不应影响 {name} 写入");
        }
    }

    [TestMethod]
    public void Save_WhenReplaceFailsMidway_RollsBackAlreadyReplacedFiles()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        AppOptions first = service.Load();
        first.Auth.Host = "10.0.0.1";
        Assert.IsTrue(service.Save(first).Succeeded, "首次保存应成功");

        string authBefore = File.ReadAllText(dir.File("auth.yaml"));
        string toolsBefore = File.ReadAllText(dir.File("tools.yaml"));

        // 让 dns.yaml 在替换阶段失败：auth 排在它前面、tools 排在它后面，都已经换成新内容
        string dnsPath = dir.File("dns.yaml");
        File.Delete(dnsPath);
        Directory.CreateDirectory(dnsPath);

        AppOptions second = service.Load();
        second.Auth.Host = "10.0.0.2";
        second.Tools.CampusSpeedTestUrl = "http://rolled.example";
        SettingsSaveResult result = service.Save(second);

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.FailedFileNames.Contains("dns.yaml"), "失败结果应包含替换失败的 dns.yaml");
        Assert.AreEqual(authBefore, File.ReadAllText(dir.File("auth.yaml")), "已替换的 auth.yaml 应回滚到写入前的内容");
        Assert.AreEqual(toolsBefore, File.ReadAllText(dir.File("tools.yaml")), "已替换的 tools.yaml 同样应回滚");
    }

    [TestMethod]
    public void SaveThenLoad_RoundTripsValues()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        AppOptions options = service.Load();
        options.Auth.Host = "10.0.0.9";
        options.Auth.Port = 8080;
        options.Tools.CampusSpeedTestUrl = "http://speed.example.edu.cn";
        options.Dns.Providers = new List<DnsProvider> { new("测试 DNS", "9.9.9.9", "9.9.9.10") };
        options.Hosts.Enabled = false;
        options.Hosts.Entries = new List<HostsEntry> { new("10.16.10.4", "info.jxust.edu.cn", "资源列表") };
        options.SniFix.SetGroupEnabled(SniFixGroup.UuRemote, true);
        options.SniFix.SetGroupEnabled(SniFixGroup.TencentHttpDns, false);
        options.SniFix.SetGroupEnabled(SniFixGroup.QoderCn, true);
        options.Logging.DeveloperLog = true;
        service.Save(options);

        AppOptions reloaded = service.Load();

        Assert.AreEqual("10.0.0.9", reloaded.Auth.Host);
        Assert.AreEqual(8080, reloaded.Auth.Port);
        Assert.AreEqual("http://speed.example.edu.cn", reloaded.Tools.CampusSpeedTestUrl);
        Assert.AreEqual(1, reloaded.Dns.Providers.Count);
        Assert.AreEqual("9.9.9.9", reloaded.Dns.Providers[0].Primary);
        Assert.IsFalse(reloaded.Hosts.Enabled);
        Assert.IsTrue(reloaded.Hosts.Entries.Any(e => e.HostName == "info.jxust.edu.cn"));
        Assert.IsTrue(reloaded.SniFix.IsGroupEnabled(SniFixGroup.UuRemote));
        Assert.IsFalse(reloaded.SniFix.IsGroupEnabled(SniFixGroup.TencentHttpDns));
        Assert.IsTrue(reloaded.SniFix.IsGroupEnabled(SniFixGroup.QoderCn));
        SniFixDomain reloadedGateway = reloaded.SniFix.GetDomains(SniFixGroup.QoderCn).Single(d => d.Host == "gateway.qoder.com.cn");
        Assert.AreEqual("120.24.46.217", reloadedGateway.FallbackIp, "Qoder CN 固定上游应随配置保存");
        Assert.IsTrue(reloadedGateway.PreferFallbackIp, "固定上游标记应随配置读回");
        Assert.IsTrue(reloaded.Logging.DeveloperLog, "开发者日志开关应随 app.yaml 持久化");
    }

    [TestMethod]
    public void SaveThenLoad_UpdateChannel_RoundTrips()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        AppOptions options = service.Load();
        options.Update.Channel = UpdateChannel.Beta;
        service.Save(options);

        StringAssert.Contains(File.ReadAllText(dir.File("app.yaml")), "channel: beta");
        Assert.AreEqual(UpdateChannel.Beta, service.Load().Update.Channel);
    }

    [TestMethod]
    public void Load_InvalidUpdateChannel_FallsBackToStable()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("app.yaml"), "update:\n  channel: nightly\n");

        AppOptions options = Create(dir.Path).Load();

        Assert.AreEqual(UpdateChannel.Stable, options.Update.Channel, "非法通道值应回退 stable");
    }

    [TestMethod]
    public void Load_LegacyAppYamlWithoutUpdate_DefaultsToStable()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("app.yaml"), "logging:\n  maxFileSizeMb: 3\n");

        AppOptions options = Create(dir.Path).Load();

        Assert.AreEqual(UpdateChannel.Stable, options.Update.Channel, "旧配置没有 update 段时默认 stable");
        Assert.AreEqual(3, options.Logging.MaxFileSizeMb, "旧配置的其他字段应照常读取");
    }

    [TestMethod]
    public void SaveThenLoad_SniFixTuning_RoundTripsValues()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        AppOptions options = service.Load();
        options.SniFix.Uu = new SniFixUuOptions
        {
            TcpChunkSize = 20,
            TcpChunkDelayMs = 25,
            UdpProbePort = 8888,
            TcpPorts = new List<int> { 9000, 9001 },
            HostIps = new List<string> { "42.186.111.140", "59.111.44.23" },
        };
        options.SniFix.UdpDns = new SniFixUdpDnsOptions
        {
            Servers = new List<string> { "9.9.9.9", "8.8.8.8" },
            TimeoutMs = 1500,
            CacheSeconds = 60,
        };

        service.Save(options);

        string yaml = File.ReadAllText(dir.File("sni-fix.yaml"));
        StringAssert.Contains(yaml, "uu:", "sni-fix.yaml 应写入 uu 节点");
        StringAssert.Contains(yaml, "tcpChunkSize: 20");
        StringAssert.Contains(yaml, "udpDns:", "sni-fix.yaml 应写入 udpDns 节点");
        StringAssert.Contains(yaml, "timeoutMs: 1500");
        StringAssert.Contains(yaml, "groups:", "分组域名表仍应照常写入");

        AppOptions reloaded = service.Load();

        Assert.AreEqual(20, reloaded.SniFix.Uu.TcpChunkSize);
        Assert.AreEqual(25, reloaded.SniFix.Uu.TcpChunkDelayMs);
        Assert.AreEqual(8888, reloaded.SniFix.Uu.UdpProbePort);
        CollectionAssert.AreEqual(new[] { 9000, 9001 }, reloaded.SniFix.Uu.TcpPorts.ToArray());
        CollectionAssert.AreEqual(
            new[] { "42.186.111.140", "59.111.44.23" },
            reloaded.SniFix.Uu.HostIps.ToArray());
        CollectionAssert.AreEqual(new[] { "9.9.9.9", "8.8.8.8" }, reloaded.SniFix.UdpDns.Servers.ToArray());
        Assert.AreEqual(1500, reloaded.SniFix.UdpDns.TimeoutMs);
        Assert.AreEqual(60, reloaded.SniFix.UdpDns.CacheSeconds);
    }

    [TestMethod]
    public void Load_LegacySniFixYamlWithoutTuning_KeepsDefaultTuning()
    {
        using var dir = new TempDirectory();

        // 升级前的 sni-fix.yaml 只有总开关和分组，没有 uu / udpDns 节点
        File.WriteAllText(dir.File("sni-fix.yaml"), """
            enabled: true
            groups:
              uu-remote:
                enabled: true
                domains:
                  - host: api.nrd.nie.163.com
                    fallbackIp: 112.13.123.98
            """);

        AppOptions options = Create(dir.Path).Load();

        Assert.IsTrue(options.SniFix.IsGroupEnabled(SniFixGroup.UuRemote));
        Assert.AreEqual(10, options.SniFix.Uu.TcpChunkSize, "旧配置升级后伪装参数应保持原默认值");
        Assert.AreEqual(15, options.SniFix.Uu.TcpChunkDelayMs);
        Assert.AreEqual(9999, options.SniFix.Uu.UdpProbePort);
        CollectionAssert.AreEquivalent(new[] { 8764, 8080 }, options.SniFix.Uu.TcpPorts.ToArray());
        CollectionAssert.AreEqual(
            new[] { "223.5.5.5", "114.114.114.114" },
            options.SniFix.UdpDns.Servers.ToArray());
        Assert.AreEqual(2000, options.SniFix.UdpDns.TimeoutMs);
        Assert.AreEqual(300, options.SniFix.UdpDns.CacheSeconds);
    }

    [TestMethod]
    public void Load_PartialSniFixTuning_KeepsUnspecifiedFieldsDefault()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("sni-fix.yaml"), """
            enabled: true
            uu:
              tcpChunkSize: 20
            udpDns:
              timeoutMs: 1500
            """);

        AppOptions options = Create(dir.Path).Load();

        Assert.AreEqual(20, options.SniFix.Uu.TcpChunkSize);
        Assert.AreEqual(15, options.SniFix.Uu.TcpChunkDelayMs, "文件里没写的字段应保持默认值");
        Assert.AreEqual(9999, options.SniFix.Uu.UdpProbePort);
        Assert.AreEqual(1500, options.SniFix.UdpDns.TimeoutMs);
        Assert.AreEqual(300, options.SniFix.UdpDns.CacheSeconds, "文件里没写的字段应保持默认值");
        CollectionAssert.AreEqual(
            new[] { "223.5.5.5", "114.114.114.114" },
            options.SniFix.UdpDns.Servers.ToArray());
    }

    [TestMethod]
    public void Save_WritesCamelCaseYaml()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);
        var options = new AppOptions();
        options.Auth.Host = "10.1.2.3";
        service.Save(options);

        string auth = File.ReadAllText(dir.File("auth.yaml"));
        Assert.IsTrue(auth.Contains("host: 10.1.2.3", StringComparison.Ordinal), "应使用 camelCase 键名");
    }

    [TestMethod]
    public void Load_PartialFiles_FillsMissingGroupsWithDefaults()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");

        AppOptions options = Create(dir.Path).Load();

        Assert.AreEqual("10.1.1.1", options.Auth.Host, "文件里写了的字段应生效");
        Assert.AreEqual(801, options.Auth.Port, "未覆盖的字段应保持默认");
        Assert.AreEqual("baidu.com", options.Probes.ExternalProbeHost, "缺失的探测配置应回退默认");
        Assert.AreEqual(5, options.Logging.MaxFileSizeMb, "缺失的日志配置应回退默认");
        Assert.AreEqual(12, options.Startup.NetworkReadyMaxRetries, "缺失的启动配置应回退默认");
        Assert.AreEqual("http://speedtest.jxust.edu.cn", options.Tools.CampusSpeedTestUrl, "缺失的工具配置应回退默认");
        Assert.IsTrue(options.Hosts.Enabled, "缺失的 hosts 配置应回退默认");
        Assert.IsTrue(options.SniFix.Enabled, "缺失的 SNI 修复配置应回退默认");
    }

    [TestMethod]
    public void Load_CorruptYaml_FallsBackToDefaultsAndFlagsFailure()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("auth.yaml"), "auth: [ 未闭合");

        var log = new RecordingLogService();
        var service = Create(dir.Path, log);
        AppOptions options = service.Load();

        Assert.AreEqual("10.17.8.18", options.Auth.Host, "损坏的文件应回退默认值");
        Assert.IsTrue(log.Contains("读取配置文件失败（auth.yaml）"), "损坏配置应留下具体日志");
        Assert.IsTrue(service.LoadFailed, "文件损坏时必须记录加载失败，供上层阻止覆盖");
        StringAssert.Contains(service.LoadErrorDetail ?? string.Empty, "auth.yaml");

        ConfigCheckReport report = service.LastLoadReport
            ?? throw new AssertFailedException("加载失败也必须生成体检报告");
        ConfigIssue? loadIssue = report.Issues.FirstOrDefault(issue =>
            issue.Severity == ConfigIssueSeverity.Error && issue.FileName == "auth.yaml");
        Assert.IsNotNull(loadIssue, "损坏 YAML 应作为错误级问题进入体检报告");
        StringAssert.Contains(loadIssue!.Message, "读取配置文件失败", "体检问题应带上具体失败说明");
    }

    [TestMethod]
    public void Load_NullCollections_KeepDefaultsWithoutLoadFailure()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("dns.yaml"), "providers: null\n");
        File.WriteAllText(dir.File("hosts.yaml"), "enabled: true\nentries: null\n");
        File.WriteAllText(dir.File("tools.yaml"), "pingTargets: null\n");
        File.WriteAllText(dir.File("sni-fix.yaml"), """
            enabled: true
            groups: null
            uu:
              tcpPorts: null
              hostIps: null
            udpDns:
              servers: null
            """);

        var log = new RecordingLogService();
        var service = Create(dir.Path, log);
        AppOptions options = service.Load();

        Assert.IsFalse(service.LoadFailed, "显式 null 集合应视为空值而非加载失败：" + service.LoadErrorDetail);
        Assert.IsFalse(log.Contains("读取配置文件失败"), "null 集合不应记录 YAML 读取失败");
        Assert.AreEqual(5, options.Dns.Providers.Count, "DNS 提供商为空时应回退内置默认值");
        Assert.IsTrue(options.Hosts.Enabled, "同一文件中其余字段仍应生效");
        Assert.IsTrue(options.Hosts.Entries.Count > 0, "hosts entries 为 null 时应回退内置默认值");
        Assert.IsTrue(options.Hosts.Entries.Any(e => e.HostName == "jw.jxust.edu.cn"));
        Assert.IsTrue(options.SniFix.Enabled, "同一文件中其余字段仍应生效");
        Assert.IsTrue(options.SniFix.GetDomains(SniFixGroup.UuRemote).Count > 0, "SNI 分组为 null 时应回退内置域名");
        Assert.IsTrue(options.SniFix.GetDomains(SniFixGroup.QoderCn).Any(d => d.Host == "gateway.qoder.com.cn"));
        Assert.AreEqual(6, options.SniFix.Uu.HostIps.Count, "UU hostIps 为 null 时应回退内置 IP");
        CollectionAssert.AreEqual(new[] { 8764, 8080 }, options.SniFix.Uu.TcpPorts.ToArray());
        CollectionAssert.AreEqual(new[] { "223.5.5.5", "114.114.114.114" }, options.SniFix.UdpDns.Servers.ToArray());
        Assert.IsTrue(options.Tools.PingTargets.Count > 0, "pingTargets 为 null 时应回退内置目标");
        Assert.IsTrue(service.Save(options).Succeeded, "空值回退后不应触发读取失败保护而拒绝保存");
    }

    [TestMethod]
    public void Load_NullListItemsAndBlankStrings_AreIgnoredWithoutLoadFailure()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("dns.yaml"), """
            providers:
              - null
              - name: null
                primary: null
                backup: null
              - name: " 测试DNS "
                primary: " 9.9.9.9 "
                backup: null
            """);
        File.WriteAllText(dir.File("hosts.yaml"), """
            enabled: true
            entries:
              - null
              - ipAddress: null
                hostName: jw.jxust.edu.cn
              - ipAddress: "10.16.17.37"
                hostName: " jw.jxust.edu.cn "
                comment: null
            """);
        File.WriteAllText(dir.File("sni-fix.yaml"), """
            groups:
              uu-remote:
                enabled: true
                domains:
                  - null
                  - host: null
                  - host: " api.nrd.nie.163.com "
                    fallbackIp: null
              uu-accelerator: null
              tencent-httpdns:
                enabled: true
                domains: null
            """);
        File.WriteAllText(dir.File("tools.yaml"), """
            pingTargets:
              - null
              - ""
              - " 223.5.5.5 "
            """);

        var log = new RecordingLogService();
        var service = Create(dir.Path, log);
        AppOptions options = service.Load();

        Assert.IsFalse(service.LoadFailed, "列表中的 null 项应被忽略而非触发加载失败：" + service.LoadErrorDetail);
        Assert.IsFalse(log.Contains("读取配置文件失败"), "null 列表项不应记录 YAML 读取失败");
        Assert.AreEqual(1, options.Dns.Providers.Count);
        Assert.AreEqual("9.9.9.9", options.Dns.Providers[0].Primary);
        Assert.AreEqual("测试DNS", options.Dns.Providers[0].Name);
        HostsEntry hostsEntry = options.Hosts.Entries.Single(e => e.HostName == "jw.jxust.edu.cn");
        Assert.AreEqual("10.16.17.37", hostsEntry.IpAddress);
        Assert.AreEqual(string.Empty, hostsEntry.Comment);
        Assert.IsTrue(options.SniFix.IsGroupEnabled(SniFixGroup.UuRemote));
        Assert.IsFalse(options.SniFix.IsGroupEnabled(SniFixGroup.UuAccelerator));
        Assert.IsTrue(options.SniFix.IsGroupEnabled(SniFixGroup.TencentHttpDns));
        SniFixDomain domain = options.SniFix.GetDomains(SniFixGroup.UuRemote).Single(d => d.Host == "api.nrd.nie.163.com");
        Assert.AreEqual(string.Empty, domain.FallbackIp, "空兜底地址应按空字符串处理");
        Assert.IsTrue(options.SniFix.GetDomains(SniFixGroup.TencentHttpDns).Count >= 5, "domains 为 null 的分组应回退内置域名");
        CollectionAssert.AreEqual(new[] { "223.5.5.5" }, options.Tools.PingTargets.ToArray());
        Assert.IsTrue(service.Save(options).Succeeded, "忽略 null 项后应可正常保存");
    }

    [TestMethod]
    public void Save_ConcurrentWithLoad_KeepsConfigConsistent()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var service = Create(dir.Path, log);

        var first = new AppOptions();
        first.Auth.Host = "10.1.1.1";
        first.Auth.LoginPath = "/eportal/first";
        service.Save(first);

        var second = new AppOptions();
        second.Auth.Host = "10.2.2.2";
        second.Auth.LoginPath = "/eportal/second";
        service.Save(second);

        var writer = new Thread(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                service.Save(i % 2 == 0 ? first : second);
            }
        });

        writer.Start();

        var errors = new List<string>();
        for (int i = 0; i < 100; i++)
        {
            AppOptions loaded = service.Load();
            bool consistent =
                (loaded.Auth.Host == "10.1.1.1" && loaded.Auth.LoginPath == "/eportal/first")
                || (loaded.Auth.Host == "10.2.2.2" && loaded.Auth.LoginPath == "/eportal/second");
            if (!consistent)
            {
                errors.Add($"{loaded.Auth.Host} / {loaded.Auth.LoginPath}");
            }
        }

        writer.Join();

        Assert.AreEqual(0, errors.Count, $"Load 读到了半写状态：{string.Join(" | ", errors)}");
        Assert.IsFalse(log.Contains("读取配置文件失败"), "并发保存时不应出现读取失败");
        Assert.IsFalse(log.Contains("写入配置文件失败"), "并发保存时不应出现写入失败");
    }

    [TestMethod]
    public void Load_UnreadableFile_SetsLoadFailed()
    {
        using var dir = new TempDirectory();
        string path = dir.File("auth.yaml");
        File.WriteAllText(path, "auth:\n  host: 10.1.1.1\n");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var service = Create(dir.Path);
            service.Load();

            Assert.IsTrue(service.LoadFailed, "文件被占用读不到时同样算加载失败");
        }
    }

    [TestMethod]
    public void Save_AfterFailedLoad_RefusesToOverwrite()
    {
        using var dir = new TempDirectory();
        const string corrupt = "auth: [ 未闭合";
        File.WriteAllText(dir.File("auth.yaml"), corrupt);

        var log = new RecordingLogService();
        var service = Create(dir.Path, log);
        service.Load();

        SettingsSaveResult result = service.Save(new AppOptions());

        Assert.IsFalse(result.Succeeded, "读取失败后不得用默认值覆盖用户配置");
        Assert.AreEqual(corrupt, File.ReadAllText(dir.File("auth.yaml")), "被保护的文件必须原样保留");
        Assert.IsTrue(result.FailedFileNames.Contains("auth.yaml"), "结果里应列出被保护的文件");
        Assert.IsFalse(File.Exists(dir.File("app.yaml")), "拒绝覆盖时不应写入任何文件");
        Assert.IsTrue(log.Contains("阻止"), "拒绝覆盖应留下日志");
    }

    [TestMethod]
    public void ResetToDefaults_AfterFailedLoad_OverwritesAndClearsFlag()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("auth.yaml"), "auth: [ 未闭合");

        var service = Create(dir.Path);
        service.Load();
        Assert.IsTrue(service.LoadFailed);

        SettingsSaveResult result = service.ResetToDefaults(new AppOptions());

        Assert.IsTrue(result.Succeeded, "用户主动恢复默认时应允许覆盖");
        Assert.IsFalse(service.LoadFailed, "恢复默认后应解除保护");
        Assert.IsTrue(File.Exists(dir.File("app.yaml")), "恢复默认应写出全部配置文件");
        Assert.AreEqual("10.17.8.18", service.Load().Auth.Host, "覆盖后应能正常读回默认值");
    }

    [TestMethod]
    public void Load_LegacyJson_MigratesToYamlAndRenames()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("appsettings.json"), """
            {
              "auth": { "host": "10.1.1.1", "port": 999 },
              "tools": {
                "campusSpeedTestUrl": "http://speed.example.edu.cn",
                "enableHostsFeature": false,
                "enableSniFixFeature": false,
                "hostsEntries": [
                  { "ipAddress": "10.16.10.4", "hostName": "info.jxust.edu.cn", "comment": "资源列表" }
                ]
              }
            }
            """);

        var log = new RecordingLogService();
        AppOptions options = Create(dir.Path, log).Load();

        Assert.AreEqual("10.1.1.1", options.Auth.Host);
        Assert.AreEqual(999, options.Auth.Port);
        Assert.IsFalse(options.Hosts.Enabled, "旧 tools.enableHostsFeature 应映射到 hosts.yaml");
        Assert.IsFalse(options.SniFix.Enabled, "旧 tools.enableSniFixFeature 应映射到 sni-fix.yaml");
        Assert.IsTrue(options.Hosts.Entries.Any(e => e.HostName == "info.jxust.edu.cn"));
        Assert.IsTrue(File.Exists(dir.File("auth.yaml")), "迁移后应生成 YAML");
        Assert.IsTrue(File.Exists(dir.File("sni-fix.yaml")));
        Assert.IsFalse(File.Exists(dir.File("appsettings.json")), "旧配置应改名");
        Assert.IsTrue(File.Exists(dir.File("appsettings.json.bak")), "旧配置应保留为 .bak");
        Assert.IsTrue(File.ReadAllText(dir.File("hosts.yaml")).Contains("enabled: false", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Load_LegacyJson_BackupGoesToBackupDirectory()
    {
        using var dir = new TempDirectory();
        using var backup = new TempDirectory();
        File.WriteAllText(dir.File("appsettings.json"), """
            { "auth": { "host": "10.2.2.2" } }
            """);

        AppOptions options = new YamlSettingsService(dir.Path, new RecordingLogService(), backup.Path).Load();

        Assert.AreEqual("10.2.2.2", options.Auth.Host);
        Assert.IsTrue(File.Exists(Path.Combine(backup.Path, "appsettings.json.bak")), "旧配置备份应放进 Backup 目录");
        Assert.IsFalse(File.Exists(dir.File("appsettings.json.bak")));
        Assert.IsFalse(File.Exists(dir.File("appsettings.json")));
    }

    [TestMethod]
    public void Load_LegacyUiSettings_MigratesSniSwitches()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("ui-settings.json"), """
            {
              "theme": "Dark",
              "sniFix": { "uuRemote": false, "uuAccelerator": true, "tencentHttpDns": false }
            }
            """);

        AppOptions options = Create(dir.Path).Load();

        Assert.IsTrue(options.SniFix.IsGroupEnabled(SniFixGroup.UuRemote), "UU 两组共用一个开关");
        Assert.IsTrue(options.SniFix.IsGroupEnabled(SniFixGroup.UuAccelerator));
        Assert.IsFalse(options.SniFix.IsGroupEnabled(SniFixGroup.TencentHttpDns));
        Assert.IsTrue(File.Exists(dir.File("sni-fix.yaml")));
    }

    [TestMethod]
    public void Load_PartialMigration_RetriesLegacyMigrationWithoutOverwritingYaml()
    {
        using var dir = new TempDirectory();

        // 模拟上次迁移只写出了一个文件（用户已改过它）、旧 JSON 尚未改名
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.9.9.9\n");
        File.WriteAllText(dir.File("appsettings.json"), """
            {
              "auth": { "host": "10.1.1.1" },
              "tools": { "campusSpeedTestUrl": "http://speed.example.edu.cn" }
            }
            """);

        AppOptions options = Create(dir.Path).Load();

        Assert.AreEqual("10.9.9.9", options.Auth.Host, "重试迁移时应以已有 YAML 为准");
        Assert.IsTrue(
            File.ReadAllText(dir.File("auth.yaml")).Contains("host: 10.9.9.9", StringComparison.Ordinal),
            "已存在的 YAML 不应被旧 JSON 覆盖");
        Assert.IsTrue(File.Exists(dir.File("appsettings.json.bak")), "重试成功后旧配置应改名");
        Assert.IsFalse(File.Exists(dir.File("appsettings.json")));
        Assert.IsTrue(File.Exists(dir.File("tools.yaml")), "重试应补齐其余配置文件");
        Assert.IsTrue(
            File.ReadAllText(dir.File("tools.yaml")).Contains("http://speed.example.edu.cn", StringComparison.Ordinal),
            "缺失文件应从旧 JSON 取默认值");
    }

    [TestMethod]
    public void Load_LegacyMigration_OnlyFillsMissingYamlFiles()
    {
        using var dir = new TempDirectory();
        string existingAuth = "auth:\n  host: 10.9.9.9\n";
        string existingTools = "campusSpeedTestUrl: \"http://user.example.cn\"\n";
        File.WriteAllText(dir.File("auth.yaml"), existingAuth);
        File.WriteAllText(dir.File("tools.yaml"), existingTools);
        File.WriteAllText(dir.File("appsettings.json"), """
            {
              "auth": { "host": "10.1.1.1" },
              "tools": { "campusSpeedTestUrl": "http://legacy.example.cn" }
            }
            """);

        AppOptions options = Create(dir.Path).Load();

        Assert.AreEqual("10.9.9.9", options.Auth.Host, "已有 auth.yaml 优先于旧 JSON");
        Assert.AreEqual("http://user.example.cn", options.Tools.CampusSpeedTestUrl, "已有 tools.yaml 优先于旧 JSON");
        Assert.AreEqual(existingAuth, File.ReadAllText(dir.File("auth.yaml")), "已有 YAML 内容不应被改写");
        Assert.AreEqual(existingTools, File.ReadAllText(dir.File("tools.yaml")), "已有 YAML 内容不应被改写");
        Assert.IsTrue(File.Exists(dir.File("app.yaml")), "缺失文件应从旧 JSON 补齐");
        Assert.IsTrue(File.Exists(dir.File("appsettings.json.bak")));
    }

    [TestMethod]
    public void Load_MigrationWriteFailure_KeepsLegacyJsonForRetry()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("appsettings.json"), """
            { "auth": { "host": "10.1.1.1" } }
            """);
        // 用同名目录占住 tools.yaml，模拟迁移时写该文件失败
        Directory.CreateDirectory(dir.File("tools.yaml"));

        var service = Create(dir.Path);
        AppOptions first = service.Load();

        Assert.AreEqual("10.1.1.1", first.Auth.Host);
        Assert.IsTrue(File.Exists(dir.File("appsettings.json")), "有文件没写成功时不应改名旧配置");
        Assert.IsFalse(File.Exists(dir.File("appsettings.json.bak")));

        Directory.Delete(dir.File("tools.yaml"));

        AppOptions second = service.Load();

        Assert.IsTrue(File.Exists(dir.File("appsettings.json.bak")), "下次启动重试成功后应改名");
        Assert.IsTrue(File.Exists(dir.File("tools.yaml")), "重试应补齐缺失的 tools.yaml");
        Assert.AreEqual("10.1.1.1", second.Auth.Host);
    }

    [TestMethod]
    public void Load_ExistingYaml_DoesNotMigrateLegacyAgain()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);
        service.Save(new AppOptions());
        string legacy = """
            { "auth": { "host": "1.2.3.4" } }
            """;
        File.WriteAllText(dir.File("appsettings.json"), legacy);

        AppOptions options = service.Load();

        Assert.AreEqual("10.17.8.18", options.Auth.Host, "已有 YAML 时不再读旧 JSON");
        Assert.IsTrue(File.Exists(dir.File("appsettings.json")), "不应改动旧文件");
        Assert.IsFalse(File.Exists(dir.File("appsettings.json.bak")));
    }
}
