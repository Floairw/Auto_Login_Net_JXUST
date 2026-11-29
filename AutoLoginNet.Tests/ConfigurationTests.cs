using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;
using AutoLoginNet.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AutoLoginNet.Tests;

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
        Assert.AreEqual(5, options.Dns.Providers.Count, "默认 5 个公共 DNS 提供商");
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

        Assert.IsTrue(options.Auth.Port is >= 1 and <= 65535);
        Assert.IsTrue(options.Auth.HttpTimeoutSeconds >= 1);
        Assert.IsTrue(options.Logging.MaxFileSizeMb >= 1);
        Assert.IsTrue(options.Startup.NetworkReadyMaxRetries >= 1);
        Assert.IsTrue(options.Probes.ExternalProbeTimeoutMs >= 200);
    }

    [TestMethod]
    public void Normalize_FillsBlankRequiredFields()
    {
        var options = new AppOptions();
        options.Auth.Host = "   ";
        options.Probes.ExternalProbeHost = "";
        options.Auth.LoginPath = "";

        options.Normalize();

        Assert.IsFalse(string.IsNullOrWhiteSpace(options.Auth.Host));
        Assert.IsFalse(string.IsNullOrWhiteSpace(options.Probes.ExternalProbeHost));
        Assert.IsFalse(string.IsNullOrWhiteSpace(options.Auth.LoginPath));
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

        Assert.IsTrue(options.Tools.PingTargets.Count > 0);
    }

    [TestMethod]
    public void Normalize_EmptyDnsProviders_FallsBackToDefault()
    {
        var options = new AppOptions();
        options.Dns.Providers = new List<DnsProvider>();

        options.Normalize();

        Assert.IsTrue(options.Dns.Providers.Count > 0);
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
    public void Normalize_DropsInvalidHostsEntries()
    {
        var options = new AppOptions();
        options.Hosts.Entries = new List<HostsEntry>
        {
            new("10.16.10.4", "info.jxust.edu.cn", "资源列表"),
            new("not-an-ip", "broken.jxust.edu.cn", ""),
            new("10.16.10.4", "   ", ""),
        };

        options.Normalize();

        Assert.IsTrue(options.Hosts.Entries.Any(e => e.HostName == "info.jxust.edu.cn"));
        Assert.IsFalse(options.Hosts.Entries.Any(e => e.HostName == "broken.jxust.edu.cn"));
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
        Assert.IsTrue(options.SniFix.GetDomains(SniFixGroup.UuRemote).Count > 0, "缺失分组补内置域名");
        Assert.IsTrue(options.SniFix.GetDomains(SniFixGroup.TencentHttpDns).Count >= 5, "已配置分组补缺的内置域名");
        Assert.IsTrue(
            options.SniFix.GetDomains(SniFixGroup.UuAccelerator).Any(d => d.Host == "baike.uu.163.com"),
            "版本升级后新增的内置域名应补进已有配置");
    }
}

[TestClass]
public sealed class YamlSettingsServiceTests
{
    private static YamlSettingsService Create(string directory, RecordingLogService? log = null)
        => new(directory, log ?? new RecordingLogService());

    [TestMethod]
    public void Load_MissingFiles_ReturnsDefaults()
    {
        using var dir = new TempDirectory();
        var service = Create(dir.Path);

        AppOptions options = service.Load();

        Assert.AreEqual("10.17.8.18", options.Auth.Host);
        Assert.AreEqual(801, options.Auth.Port);
        Assert.AreEqual(0, Directory.GetFiles(dir.Path).Length, "全新安装不主动生成配置文件");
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
        Assert.IsTrue(reloaded.Logging.DeveloperLog, "开发者日志开关应随 app.yaml 持久化");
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

        Assert.AreEqual("10.1.1.1", options.Auth.Host);
        Assert.IsNotNull(options.Probes);
        Assert.IsNotNull(options.Logging);
        Assert.IsNotNull(options.Startup);
        Assert.IsNotNull(options.Tools);
        Assert.IsNotNull(options.Hosts);
        Assert.IsNotNull(options.SniFix);
        Assert.AreEqual(801, options.Auth.Port, "未覆盖的字段应保持默认");
    }

    [TestMethod]
    public void Load_CorruptYaml_FallsBackToDefaultsAndLogs()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("auth.yaml"), "auth: [ 未闭合");

        var log = new RecordingLogService();
        AppOptions options = Create(dir.Path, log).Load();

        Assert.AreEqual("10.17.8.18", options.Auth.Host);
        Assert.IsTrue(log.Entries.Count > 0, "损坏配置应留下日志");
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
