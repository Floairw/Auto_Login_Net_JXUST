using System.IO.Compression;
using System.Text;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;

namespace AutoLoginNet.Tests;

/// <summary>
/// 诊断包导出测试：全程使用临时目录与测试替身，不读写真实数据目录。
/// </summary>
[TestClass]
public sealed class DiagnosticsBundleTests
{
    [TestMethod]
    public async Task CreateAsync_WritesZipWithExpectedEntries()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml", "app.yaml", "dns.yaml", "hosts.yaml", "sni-fix.yaml", "tools.yaml");
        var log = new RecordingLogService();
        log.Log(LogLevel.Info, "第一条日志", "测试");

        var service = CreateService(dir, settings, new BundleDetector(), new BundleAdapterResolver(), log);
        DiagnosticsBundleResult result = await service.CreateAsync(dir.Path);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsNotNull(result.FilePath, "成功时应给出 zip 路径");
        Assert.IsTrue(File.Exists(result.FilePath!), "zip 文件应真实存在");
        StringAssert.StartsWith(Path.GetFileName(result.FilePath!), "AutoLoginNet-diagnostics-");

        string[] names = ListEntries(result.FilePath!);
        Assert.IsTrue(names.Contains("environment.txt", StringComparer.Ordinal), "缺少 environment.txt");
        Assert.IsTrue(names.Contains("logs.txt", StringComparer.Ordinal), "缺少 logs.txt");
        Assert.IsTrue(names.Contains("config/auth.yaml", StringComparer.Ordinal), "缺少 config/auth.yaml");
        Assert.IsTrue(names.Contains("network.txt", StringComparer.Ordinal), "缺少 network.txt");
        Assert.IsTrue(names.Contains("summary.txt", StringComparer.Ordinal), "缺少 summary.txt");

        string environment = ReadEntry(result.FilePath!, "environment.txt");
        StringAssert.Contains(environment, "生成时间", "每个条目都应带生成时间头");
        StringAssert.Contains(environment, "应用版本：1.2.3-test");
        StringAssert.Contains(environment, "进程架构");
        Assert.IsFalse(environment.Contains('\r'), "诊断包内文本应统一为 LF 行尾");

        string logs = ReadEntry(result.FilePath!, "logs.txt");
        StringAssert.Contains(logs, "第一条日志");
    }

    [TestMethod]
    public async Task CreateAsync_RedactsPasswordInConfigFiles()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml");
        File.WriteAllText(
            settings.FilePaths[0],
            "auth:\n  host: 10.17.8.18\n  password: SuperSecret123\n  user_password: AnotherSecret\n");

        var service = CreateService(dir, settings, new BundleDetector(), new BundleAdapterResolver());
        DiagnosticsBundleResult result = await service.CreateAsync(dir.Path);

        Assert.IsTrue(result.Succeeded, result.Message);
        string content = ReadEntry(result.FilePath!, "config/auth.yaml");
        Assert.IsFalse(content.Contains("SuperSecret123", StringComparison.Ordinal), "配置里的密码不得进入诊断包");
        Assert.IsFalse(content.Contains("AnotherSecret", StringComparison.Ordinal), "user_password 同样应脱敏");
        StringAssert.Contains(content, "password: ***");
        StringAssert.Contains(content, "10.17.8.18", "非敏感配置应保留原文");
    }

    [TestMethod]
    public async Task CreateAsync_RedactsTextThatSkipsLogRedactor()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml");
        settings.LoadFailed = true;
        settings.LoadErrorDetail = "auth.yaml：user_password=LeakedOnDisk 解析失败";

        var service = CreateService(dir, settings, new BundleDetector(), new BundleAdapterResolver());
        DiagnosticsBundleResult result = await service.CreateAsync(dir.Path);

        Assert.IsTrue(result.Succeeded, result.Message);
        string summary = ReadEntry(result.FilePath!, "summary.txt");
        Assert.IsFalse(summary.Contains("LeakedOnDisk", StringComparison.Ordinal), "汇总文本同样要过脱敏");
        StringAssert.Contains(summary, "配置读取：失败");
    }

    [TestMethod]
    public async Task CreateAsync_DuplicateExport_DoesNotOverwrite()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml");
        var service = CreateService(dir, settings, new BundleDetector(), new BundleAdapterResolver());

        DiagnosticsBundleResult first = await service.CreateAsync(dir.Path);
        DiagnosticsBundleResult second = await service.CreateAsync(dir.Path);

        Assert.IsTrue(first.Succeeded, first.Message);
        Assert.IsTrue(second.Succeeded, second.Message);
        Assert.AreNotEqual(first.FilePath, second.FilePath, "同一秒内重复导出不得覆盖已有诊断包");
        Assert.IsTrue(File.Exists(first.FilePath!), "先导出的诊断包应保留");
        Assert.IsTrue(File.Exists(second.FilePath!), "后导出的诊断包应存在");
        // 两次导出内容一致，条目结构必须相同：数量或名字变化说明先导出的包被后续导出改坏
        CollectionAssert.AreEquivalent(
            ListEntries(second.FilePath!),
            ListEntries(first.FilePath!),
            "两次导出的条目结构应一致");
    }

    [TestMethod]
    public async Task CreateAsync_WhenNetworkProbeThrows_StillSucceedsWithExplanation()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml");
        var detector = new BundleDetector { Throw = true };
        var resolver = new BundleAdapterResolver { Throw = true };

        var service = CreateService(dir, settings, detector, resolver);
        DiagnosticsBundleResult result = await service.CreateAsync(dir.Path);

        Assert.IsTrue(result.Succeeded, "网络探测失败不应中断导出：" + result.Message);
        string network = ReadEntry(result.FilePath!, "network.txt");
        StringAssert.Contains(network, "网络探测失败");
        StringAssert.Contains(network, "网卡列表读取失败");
        StringAssert.Contains(network, "测试构造");
    }

    [TestMethod]
    public async Task CreateAsync_WhenSettingsLoadFailed_WritesReasonToSummary()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml", "app.yaml");
        settings.LoadFailed = true;
        settings.LoadErrorDetail = "auth.yaml：第 3 行格式错误";

        var service = CreateService(dir, settings, new BundleDetector(), new BundleAdapterResolver());
        DiagnosticsBundleResult result = await service.CreateAsync(dir.Path);

        Assert.IsTrue(result.Succeeded, result.Message);
        string summary = ReadEntry(result.FilePath!, "summary.txt");
        StringAssert.Contains(summary, "配置读取：失败");
        StringAssert.Contains(summary, "auth.yaml：第 3 行格式错误");
        StringAssert.Contains(summary, "app.yaml：缺失");
    }

    [TestMethod]
    public async Task CreateAsync_EmptyOutputDirectory_ReturnsFailure()
    {
        using var dir = new TempDirectory();
        BundleSettings settings = NewSettings(dir, "auth.yaml");
        var service = CreateService(dir, settings, new BundleDetector(), new BundleAdapterResolver());

        DiagnosticsBundleResult result = await service.CreateAsync("  ");

        Assert.IsFalse(result.Succeeded);
        Assert.IsNull(result.FilePath);
        StringAssert.Contains(result.Message, "导出目录不能为空");
    }

    private static DiagnosticsBundleService CreateService(
        TempDirectory dir,
        ISettingsService settings,
        INetworkDetector detector,
        INetworkAdapterResolver resolver,
        ILogService? log = null)
        => new(
            log ?? new RecordingLogService(),
            settings,
            detector,
            resolver,
            "1.2.3-test",
            dir.File("Appdata"),
            dir.File("Log"));

    /// <summary>在临时目录里建配置目录并生成指定文件的路径集合。</summary>
    private static BundleSettings NewSettings(TempDirectory dir, params string[] fileNames)
    {
        string configDirectory = dir.File("Appdata");
        Directory.CreateDirectory(configDirectory);
        return new BundleSettings(configDirectory, fileNames);
    }

    private static string[] ListEntries(string zipPath)
    {
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        return archive.Entries.Select(entry => entry.FullName).ToArray();
    }

    private static string ReadEntry(string zipPath, string entryName)
    {
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? entry = archive.GetEntry(entryName);
        Assert.IsNotNull(entry, $"诊断包中缺少条目 {entryName}");
        using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>测试用配置服务：只提供路径与读取状态，不做真实读写。</summary>
    private sealed class BundleSettings : ISettingsService
    {
        public BundleSettings(string directoryPath, IEnumerable<string> fileNames)
        {
            DirectoryPath = directoryPath;
            FilePaths = fileNames.Select(name => Path.Combine(directoryPath, name)).ToList();
        }

        public string DirectoryPath { get; }

        public IReadOnlyList<string> FilePaths { get; }

        public bool LoadFailed { get; set; }

        public string? LoadErrorDetail { get; set; }

        public ConfigCheckReport? LastLoadReport { get; set; }

        public AppOptions Load() => new();

        public SettingsSaveResult Save(AppOptions options) => SettingsSaveResult.Success;

        public SettingsSaveResult ResetToDefaults(AppOptions options) => SettingsSaveResult.Success;
    }

    /// <summary>测试用网络探测：可切换为抛异常。</summary>
    private sealed class BundleDetector : INetworkDetector
    {
        public bool Throw { get; set; }

        public Task<bool> WaitForReadyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<NetworkSnapshot> DetectAsync(CancellationToken cancellationToken = default)
        {
            if (Throw)
            {
                throw new InvalidOperationException("网络探测失败（测试构造）");
            }

            return Task.FromResult(new NetworkSnapshot(
                new ProbeResult("10.17.8.18", true, TimeSpan.FromMilliseconds(12), "HTTP 200", "HTTP"),
                new ProbeResult("baidu.com", false, TimeSpan.FromSeconds(1), "超时", "ICMP"),
                AuthRequirement.Required,
                DateTimeOffset.Now));
        }
    }

    /// <summary>测试用网卡解析：可切换为抛异常。</summary>
    private sealed class BundleAdapterResolver : INetworkAdapterResolver
    {
        private static readonly AdapterInfo Adapter = new(7, "以太网", "10.22.0.5");

        public bool Throw { get; set; }

        public Task<AdapterInfo?> ResolveAsync(string? target = null, CancellationToken cancellationToken = default)
            => Task.FromResult<AdapterInfo?>(Adapter);

        public IReadOnlyList<AdapterInfo> ListAdapters()
        {
            if (Throw)
            {
                throw new InvalidOperationException("网卡枚举失败（测试构造）");
            }

            return new[] { Adapter };
        }
    }
}
