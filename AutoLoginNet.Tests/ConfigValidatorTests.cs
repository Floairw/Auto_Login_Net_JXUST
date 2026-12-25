using AutoLoginNet.Configuration;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Tests;

/// <summary>
/// 配置体检：只报告问题、不修改配置。数值范围与 AppOptions.Normalize 保持一致，
/// 但这里验证「报告」，ConfigurationTests 验证「静默夹取」，属于不同层。
/// </summary>
[TestClass]
public sealed class ConfigValidatorTests
{
    [TestMethod]
    public void Validate_DefaultOptions_ReportsNoIssues()
    {
        ConfigCheckReport report = ConfigValidator.Validate(new AppOptions());

        Assert.AreEqual(0, report.Issues.Count, FormatIssues(report));
        Assert.IsFalse(report.HasIssues);
        Assert.AreEqual(0, report.ErrorCount);
        StringAssert.Contains(report.Summary, "通过");
    }

    [TestMethod]
    public void Validate_ValidCustomOptions_ReportsNoIssues()
    {
        var options = new AppOptions();
        options.Auth.Host = "auth.example.edu.cn";
        options.Auth.Port = 8080;
        options.Auth.LoginPath = "/portal/login";
        options.Auth.HttpTimeoutSeconds = 10;
        options.Probes.CampusProbeUrl = "https://portal.example.edu.cn/check";
        options.Probes.ExternalProbeHost = "1.1.1.1";
        options.Dns.Providers = new List<DnsProvider>
        {
            new("本地 DNS", "192.168.1.1", "192.168.1.2"),
            new("公网 DNS", "223.5.5.5", string.Empty),
        };
        options.Hosts.Entries = new List<HostsEntry>
        {
            new("127.0.0.1", "local.example.cn"),
            new("::1", "v6.example.cn", "IPv6"),
        };
        options.SniFix.Groups = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase)
        {
            [SniFixTargets.ToKey(SniFixGroup.TencentHttpDns)] = new()
            {
                Enabled = true,
                Domains = new List<SniFixDomain> { new("dns.qq.com", "119.29.29.29") },
            },
        };
        options.Tools.CampusSpeedTestUrl = "https://speed.example.cn";
        options.Tools.InternetSpeedTestUrl = "http://speed2.example.cn";
        options.Tools.PingTargets = new List<string> { "1.1.1.1", "example.com" };
        options.Logging.MaxFileSizeMb = 10;
        options.Logging.RetainedFileCount = 3;
        options.Logging.InMemoryCapacity = 500;

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.AreEqual(0, report.Issues.Count, FormatIssues(report));
    }

    [TestMethod]
    public void Validate_AuthHostNeitherIpNorHostName_ReportsError()
    {
        var options = new AppOptions();
        options.Auth.Host = "auth server";

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(HasIssue(report, "auth.yaml", "auth.host", ConfigIssueSeverity.Error), FormatIssues(report));

        // 简写的 IPv4（10.17.8）会被 IPAddress.TryParse 解析成 10.0.17.8，配置里不应接受
        options.Auth.Host = "10.17.8";
        Assert.IsTrue(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "auth.host", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_AuthPortOutOfRange_ReportsError()
    {
        var options = new AppOptions();
        options.Auth.Port = 70000;
        ConfigCheckReport above = ConfigValidator.Validate(options);
        Assert.IsTrue(HasIssue(above, "auth.yaml", "auth.port", ConfigIssueSeverity.Error));
        string aboveMessage = above.Issues.Single(issue => issue.Field == "auth.port").Message;
        StringAssert.Contains(aboveMessage, "1-65535");
        StringAssert.Contains(aboveMessage, "70000");

        options.Auth.Port = 0;
        ConfigCheckReport below = ConfigValidator.Validate(options);
        Assert.IsTrue(HasIssue(below, "auth.yaml", "auth.port", ConfigIssueSeverity.Error));
        StringAssert.Contains(below.Issues.Single(issue => issue.Field == "auth.port").Message, "当前为 0");
    }

    [TestMethod]
    public void Validate_AuthLoginPathWithoutLeadingSlash_ReportsWarning()
    {
        var options = new AppOptions();
        options.Auth.LoginPath = "eportal/portal/login";

        // 运行时 BuildLoginUri 会自动补 /：这是写法提示，不是会失效的配置错误
        Assert.IsTrue(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "auth.loginPath", ConfigIssueSeverity.Warning));

        options.Auth.LoginPath = "/eportal/portal/login";
        Assert.IsFalse(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "auth.loginPath"));
    }

    [TestMethod]
    public void Validate_AuthTimeoutOutOfRange_ReportsError()
    {
        var options = new AppOptions();
        options.Auth.HttpTimeoutSeconds = 0;
        Assert.IsTrue(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "auth.httpTimeoutSeconds", ConfigIssueSeverity.Error));

        options.Auth.HttpTimeoutSeconds = 500;
        Assert.IsTrue(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "auth.httpTimeoutSeconds", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_ProbeUrlNotHttp_ReportsError()
    {
        var options = new AppOptions();
        options.Probes.CampusProbeUrl = "portal.example.edu.cn";
        Assert.IsTrue(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "probes.campusProbeUrl", ConfigIssueSeverity.Error));

        options.Probes.CampusProbeUrl = "ftp://probe.example.cn";
        Assert.IsTrue(HasIssue(ConfigValidator.Validate(options), "auth.yaml", "probes.campusProbeUrl", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_ProbeTargetsInvalid_ReportErrors()
    {
        var options = new AppOptions();
        options.Probes.ExternalProbeHost = "baidu..com";
        options.Probes.ExternalFallbackTcpPort = 70000;

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(HasIssue(report, "auth.yaml", "probes.externalProbeHost", ConfigIssueSeverity.Error), FormatIssues(report));
        Assert.IsTrue(HasIssue(report, "auth.yaml", "probes.externalFallbackTcpPort", ConfigIssueSeverity.Error), FormatIssues(report));
    }

    [TestMethod]
    public void Validate_EmptyDnsProviders_ReportsWarningOnly()
    {
        var options = new AppOptions();
        options.Dns.Providers = new List<DnsProvider>();

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.AreEqual(0, report.ErrorCount, "空 DNS 列表只应是警告");
        Assert.IsTrue(HasIssue(report, "dns.yaml", "dns.providers", ConfigIssueSeverity.Warning), FormatIssues(report));
    }

    [TestMethod]
    public void Validate_DnsProviderAddressNotIp_ReportsError()
    {
        var options = new AppOptions();
        options.Dns.Providers = new List<DnsProvider> { new("坏 DNS", "dns.example.com", string.Empty) };
        Assert.IsTrue(
            HasIssue(ConfigValidator.Validate(options), "dns.yaml", "dns.providers.primary", ConfigIssueSeverity.Error));

        options.Dns.Providers = new List<DnsProvider> { new("好 DNS", "223.5.5.5", "backup.example.com") };
        Assert.IsTrue(
            HasIssue(ConfigValidator.Validate(options), "dns.yaml", "dns.providers.backup", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_DuplicateDnsPrimary_ReportsWarning()
    {
        var options = new AppOptions();
        options.Dns.Providers = new List<DnsProvider>
        {
            new("甲", "1.1.1.1", string.Empty),
            new("乙", "1.1.1.1", string.Empty),
        };

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.AreEqual(0, report.ErrorCount, "重复地址只应是警告");
        Assert.IsTrue(HasIssue(report, "dns.yaml", "dns.providers.primary", ConfigIssueSeverity.Warning), FormatIssues(report));
    }

    [TestMethod]
    public void Validate_HostsEntryInvalid_ReportsErrors()
    {
        var options = new AppOptions();
        options.Hosts.Entries = new List<HostsEntry> { new("not-an-ip", "info.jxust.edu.cn") };
        Assert.IsTrue(
            HasIssue(ConfigValidator.Validate(options), "hosts.yaml", "hosts.entries.ipAddress", ConfigIssueSeverity.Error));

        options.Hosts.Entries = new List<HostsEntry> { new("10.16.10.4", "bad_host.jxust.edu.cn") };
        Assert.IsTrue(
            HasIssue(ConfigValidator.Validate(options), "hosts.yaml", "hosts.entries.hostName", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_DuplicateHostsHostName_ReportsWarning()
    {
        var options = new AppOptions();
        options.Hosts.Entries = new List<HostsEntry>
        {
            new("10.16.10.4", "info.jxust.edu.cn"),
            new("10.16.10.5", "info.jxust.edu.cn"),
        };

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.AreEqual(0, report.ErrorCount, "重复域名只应是警告");
        Assert.IsTrue(HasIssue(report, "hosts.yaml", "hosts.entries.hostName", ConfigIssueSeverity.Warning), FormatIssues(report));
    }

    [TestMethod]
    public void Validate_SniFixDomainInvalid_ReportsError()
    {
        var options = new AppOptions();
        string key = SniFixTargets.ToKey(SniFixGroup.UuRemote);
        options.SniFix.Groups = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase)
        {
            [key] = new()
            {
                Domains = new List<SniFixDomain> { new("bad host", "112.13.123.98") },
            },
        };

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(
            HasIssue(report, "sni-fix.yaml", $"sni-fix.groups.{key}.domains", ConfigIssueSeverity.Error),
            FormatIssues(report));
    }

    [TestMethod]
    public void Validate_SniFixFallbackNotIp_ReportsError()
    {
        var options = new AppOptions();
        string key = SniFixTargets.ToKey(SniFixGroup.UuRemote);
        options.SniFix.Groups = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase)
        {
            [key] = new()
            {
                Domains = new List<SniFixDomain>
                {
                    new("api.nrd.nie.163.com", "not-an-ip"),
                    new("gateway.qoder.com.cn", string.Empty, PreferFallbackIp: true),
                },
            },
        };

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(
            HasIssue(report, "sni-fix.yaml", $"sni-fix.groups.{key}.fallbackIp", ConfigIssueSeverity.Error),
            "非法兜底 IP 应报错");
        Assert.IsTrue(
            HasIssue(report, "sni-fix.yaml", $"sni-fix.groups.{key}.preferFallbackIp", ConfigIssueSeverity.Error),
            FormatIssues(report));
    }

    [TestMethod]
    public void Validate_UnknownSniGroupKey_ReportsWarning()
    {
        var options = new AppOptions();
        options.SniFix.Groups = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase)
        {
            ["unknown-group"] = new(),
        };

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.AreEqual(0, report.ErrorCount, "未知分组键名只应是警告");
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.groups", ConfigIssueSeverity.Warning), FormatIssues(report));
    }

    [TestMethod]
    public void Validate_SniFixTuningOutOfRange_ReportsErrors()
    {
        var options = new AppOptions();
        options.SniFix.Uu.TcpChunkSize = 5000;
        options.SniFix.Uu.TcpChunkDelayMs = -1;
        options.SniFix.Uu.UdpProbePort = 70000;
        options.SniFix.Uu.TcpPorts = new List<int> { 0, 443 };
        options.SniFix.Uu.HostIps = new List<string> { "host.example.com" };
        options.SniFix.UdpDns.Servers = new List<string> { "dns.example.com" };
        options.SniFix.UdpDns.TimeoutMs = 5;
        options.SniFix.UdpDns.CacheSeconds = -1;

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.uu.tcpChunkSize", ConfigIssueSeverity.Error), FormatIssues(report));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.uu.tcpChunkDelayMs", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.uu.udpProbePort", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.uu.tcpPorts", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.uu.hostIps", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.udpDns.servers", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.udpDns.timeoutMs", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "sni-fix.yaml", "sni-fix.udpDns.cacheSeconds", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_ToolsUrlNotAbsoluteHttp_ReportsError()
    {
        var options = new AppOptions();
        options.Tools.CampusSpeedTestUrl = "speedtest.jxust.edu.cn";
        options.Tools.InternetSpeedTestUrl = "ftp://speed.example.cn";
        options.Tools.PingTargets = new List<string> { "bad target" };

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(HasIssue(report, "tools.yaml", "tools.campusSpeedTestUrl", ConfigIssueSeverity.Error), FormatIssues(report));
        Assert.IsTrue(HasIssue(report, "tools.yaml", "tools.internetSpeedTestUrl", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "tools.yaml", "tools.pingTargets", ConfigIssueSeverity.Error));

        options.Tools.CampusSpeedTestUrl = "https://speedtest.jxust.edu.cn";
        options.Tools.InternetSpeedTestUrl = "http://wangsuceshi.bmcx.com";
        options.Tools.PingTargets = new List<string> { "10.17.8.18", "baidu.com" };
        Assert.IsFalse(ConfigValidator.Validate(options).HasIssues, "合法的外链与目标不应报错");
    }

    [TestMethod]
    public void Validate_LoggingValuesOutOfRange_ReportsErrors()
    {
        var options = new AppOptions();
        options.Logging.MaxFileSizeMb = 0;
        options.Logging.RetainedFileCount = 100;
        options.Logging.InMemoryCapacity = 10;

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(HasIssue(report, "app.yaml", "logging.maxFileSizeMb", ConfigIssueSeverity.Error), FormatIssues(report));
        Assert.IsTrue(HasIssue(report, "app.yaml", "logging.retainedFileCount", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "app.yaml", "logging.inMemoryCapacity", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_StartupValuesOutOfRange_ReportsErrors()
    {
        var options = new AppOptions();
        options.Startup.NetworkReadyMaxRetries = 0;
        options.Startup.NetworkReadyRetryDelayMs = 10;
        options.Startup.HealthCheckIntervalMinutes = 500;
        options.Startup.LoginRetryCount = 20;
        options.Startup.LoginRetryDelaySeconds = 0;

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(HasIssue(report, "app.yaml", "startup.networkReadyMaxRetries", ConfigIssueSeverity.Error), FormatIssues(report));
        Assert.IsTrue(HasIssue(report, "app.yaml", "startup.networkReadyRetryDelayMs", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "app.yaml", "startup.healthCheckIntervalMinutes", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "app.yaml", "startup.loginRetryCount", ConfigIssueSeverity.Error));
        Assert.IsTrue(HasIssue(report, "app.yaml", "startup.loginRetryDelaySeconds", ConfigIssueSeverity.Error));
    }

    [TestMethod]
    public void Validate_SummaryAndCounts_ReflectIssues()
    {
        var options = new AppOptions();
        options.Auth.Port = 0;
        options.Dns.Providers = new List<DnsProvider>();

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.AreEqual(1, report.ErrorCount, FormatIssues(report));
        Assert.AreEqual(1, report.WarningCount, FormatIssues(report));
        StringAssert.Contains(report.Summary, "1 个错误");
        StringAssert.Contains(report.Summary, "1 个警告");
    }

    [TestMethod]
    public void Validate_DoesNotNormalizeOrMutateOptions()
    {
        var options = new AppOptions();
        options.Auth.Host = "auth server";
        options.Auth.Port = 70000;
        options.Dns.Providers = new List<DnsProvider>();

        ConfigCheckReport report = ConfigValidator.Validate(options);

        Assert.IsTrue(report.HasIssues, FormatIssues(report));
        Assert.AreEqual("auth server", options.Auth.Host, "体检只读：不能顺手修正主机名");
        Assert.AreEqual(70000, options.Auth.Port, "体检只读：不能顺手夹取端口");
        Assert.AreEqual(0, options.Dns.Providers.Count, "体检只读：不能替换空 DNS 列表");
    }

    private static bool HasIssue(
        ConfigCheckReport report,
        string fileName,
        string field,
        ConfigIssueSeverity? severity = null)
        => report.Issues.Any(issue =>
            issue.FileName == fileName
            && issue.Field == field
            && (severity is null || issue.Severity == severity));

    private static string FormatIssues(ConfigCheckReport report)
        => string.Join(" | ", report.Issues.Select(issue => $"{issue.Severity} {issue.FileName} {issue.Field}: {issue.Message}"));
}
