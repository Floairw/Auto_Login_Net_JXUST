using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Configuration.Yaml;

/// <summary>配置读写（YAML）。任何异常都被降级处理，保证应用始终能启动。</summary>
public interface ISettingsService
{
    /// <summary>配置文件所在目录。</summary>
    string DirectoryPath { get; }

    /// <summary>全部配置文件的完整路径（界面展示用）。</summary>
    IReadOnlyList<string> FilePaths { get; }

    /// <summary>读取配置；文件缺失或损坏时返回默认配置。</summary>
    AppOptions Load();

    /// <summary>写回配置（六个文件一起写）。</summary>
    void Save(AppOptions options);
}

/// <summary>
/// 基于 YamlDotNet 的配置服务。
/// <para>
/// 业务配置按功能拆成六个 YAML 文件，分别对应认证服务器、日志启动、DNS 优选、
/// 校内域名解析、游戏平台 SNI 修复与工具外链，修改其中一项不会影响其余文件。
/// </para>
/// <para>
/// 首次启动时如果只找到旧版的 appsettings.json，会把它的内容拆成六个 YAML，
/// 然后把旧文件改名为 appsettings.json.bak，之后不再读写 JSON 配置。
/// </para>
/// </summary>
public sealed class YamlSettingsService : ISettingsService
{
    private static readonly string[] FileNames =
    {
        "auth.yaml",
        "app.yaml",
        "dns.yaml",
        "hosts.yaml",
        "sni-fix.yaml",
        "tools.yaml",
    };

    private static readonly YamlDotNet.Serialization.ISerializer Serializer = YamlSerializerFactory.CreateSerializer();
    private static readonly YamlDotNet.Serialization.IDeserializer Deserializer = YamlSerializerFactory.CreateDeserializer();

    private readonly ILogService _log;

    /// <summary>旧配置备份（appsettings.json.bak）所在目录；未指定时与数据目录相同。</summary>
    private readonly string _backupDirectory;

    public YamlSettingsService(string directoryPath, ILogService log, string? backupDirectoryPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        DirectoryPath = directoryPath;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _backupDirectory = string.IsNullOrWhiteSpace(backupDirectoryPath) ? directoryPath : backupDirectoryPath;
        FilePaths = FileNames.Select(name => Path.Combine(directoryPath, name)).ToList();
    }

    public string DirectoryPath { get; }

    public IReadOnlyList<string> FilePaths { get; }

    private string AuthConfigPath => FilePaths[0];

    private string AppConfigPath => FilePaths[1];

    private string DnsConfigPath => FilePaths[2];

    private string HostsConfigPath => FilePaths[3];

    private string SniFixConfigPath => FilePaths[4];

    private string ToolsConfigPath => FilePaths[5];

    private string LegacySettingsPath => Path.Combine(DirectoryPath, "appsettings.json");

    /// <summary>旧配置迁移后的备份文件路径（放在 Backup 目录）。</summary>
    private string LegacyBackupPath => Path.Combine(_backupDirectory, "appsettings.json.bak");

    private string UiSettingsPath => Path.Combine(DirectoryPath, "ui-settings.json");

    public AppOptions Load()
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);

            // 一个 YAML 都没有：要么是全新安装，要么是老版本升级上来的
            if (!FilePaths.Any(File.Exists))
            {
                return MigrateFromLegacy();
            }

            // 上次迁移只写出了一部分文件（旧 JSON 还在、又没有 .bak）：
            // 重新迁移，否则旧配置会被静默忽略，用户只能看到一部分默认值。
            if (File.Exists(LegacySettingsPath)
                && !File.Exists(LegacyBackupPath)
                && !FilePaths.All(File.Exists))
            {
                _log.Warn("检测到上次配置迁移未完成，正在重新迁移旧 appsettings.json", "配置");
                return MigrateFromLegacy();
            }

            var options = new AppOptions();
            ReadInto(options);
            MigrateUiSniSwitchesIfMissing(options);
            options.Normalize();

            _log.Info($"读取配置文件成功（{FileNames.Length} 个 YAML 文件）", "配置");
            return options;
        }
        catch (Exception ex)
        {
            _log.Warn($"读取配置文件失败，已回退默认配置：{ex.Message}", "配置");
            var defaults = new AppOptions();
            defaults.Normalize();
            return defaults;
        }
    }

    public void Save(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        try
        {
            options.Normalize();
            Directory.CreateDirectory(DirectoryPath);

            WriteAtomic(AuthConfigPath, Serializer.Serialize(
                new AuthFileModel { Auth = options.Auth, Probes = options.Probes }));
            WriteAtomic(AppConfigPath, Serializer.Serialize(
                new AppFileModel { Logging = options.Logging, Startup = options.Startup }));
            WriteAtomic(DnsConfigPath, Serializer.Serialize(ToFileModel(options.Dns)));
            WriteAtomic(HostsConfigPath, Serializer.Serialize(ToFileModel(options.Hosts)));
            WriteAtomic(SniFixConfigPath, Serializer.Serialize(ToFileModel(options.SniFix)));
            WriteAtomic(ToolsConfigPath, Serializer.Serialize(ToFileModel(options.Tools)));

            _log.Info($"配置已保存到 {DirectoryPath}", "配置");
        }
        catch (Exception ex)
        {
            _log.Error($"保存配置失败：{ex.Message}", "配置");
        }
    }

    /// <summary>
    /// 老版本升级：读旧 appsettings.json 与 ui-settings.json，拆成六个 YAML，
    /// 成功后把旧配置改名为 appsettings.json.bak（保留可回滚，但不再读取）。
    /// </summary>
    private AppOptions MigrateFromLegacy()
    {
        bool hasLegacyConfig = File.Exists(LegacySettingsPath);

        AppOptions? migrated = LegacyJsonConfigReader.ReadAppSettings(LegacySettingsPath, _log);
        AppOptions options = migrated ?? new AppOptions();
        ApplyLegacySniSwitches(options);
        options.Normalize();

        // 全新安装（既没有旧配置也没有旧界面设置）不生成文件：
        // 与旧版一致，等用户在设置页保存或迁移时再落盘。
        if (!hasLegacyConfig && !File.Exists(UiSettingsPath))
        {
            return options;
        }

        Save(options);

        // 只有六个文件都写出来了才改名，避免写失败时把旧配置藏起来
        if (FilePaths.All(File.Exists) && hasLegacyConfig)
        {
            try
            {
                Directory.CreateDirectory(_backupDirectory);
                File.Move(LegacySettingsPath, LegacyBackupPath, overwrite: true);
                _log.Info("旧 appsettings.json 已迁移为 YAML 并改名为 appsettings.json.bak", "配置");
            }
            catch (Exception ex)
            {
                _log.Warn($"旧配置文件改名失败（不影响新配置）：{ex.Message}", "配置");
            }
        }

        return options;
    }

    /// <summary>把旧 ui-settings.json 里的 SNI 分组开关搬进 sni-fix.yaml。</summary>
    private void MigrateUiSniSwitchesIfMissing(AppOptions options)
    {
        if (File.Exists(SniFixConfigPath))
        {
            return;
        }

        if (!ApplyLegacySniSwitches(options))
        {
            return;
        }

        try
        {
            WriteAtomic(SniFixConfigPath, Serializer.Serialize(ToFileModel(options.SniFix)));
            _log.Info("已将界面设置里的 SNI 修复开关迁移到 sni-fix.yaml", "配置");
        }
        catch (Exception ex)
        {
            _log.Warn($"迁移 SNI 修复开关失败：{ex.Message}", "配置");
        }
    }

    /// <summary>应用旧 ui-settings.json 的 SNI 开关；没有可迁移内容时返回 false。</summary>
    private bool ApplyLegacySniSwitches(AppOptions options)
    {
        LegacySniSwitches? legacy = LegacyJsonConfigReader.ReadUiSniSwitches(UiSettingsPath, _log);
        if (legacy is null)
        {
            return false;
        }

        // 界面上 UU 加速器与 UU 远程共用一个开关，任一为真就同时开启两组
        bool uu = legacy.UuRemote || legacy.UuAccelerator;
        options.SniFix.SetGroupEnabled(SniFixGroup.UuRemote, uu);
        options.SniFix.SetGroupEnabled(SniFixGroup.UuAccelerator, uu);
        options.SniFix.SetGroupEnabled(SniFixGroup.TencentHttpDns, legacy.TencentHttpDns);
        return true;
    }

    /// <summary>读取六个文件；缺失的文件保持该组的默认值。</summary>
    private void ReadInto(AppOptions options)
    {
        AuthFileModel? auth = ReadYaml<AuthFileModel>(AuthConfigPath);
        options.Auth = auth?.Auth ?? options.Auth;
        options.Probes = auth?.Probes ?? options.Probes;

        AppFileModel? app = ReadYaml<AppFileModel>(AppConfigPath);
        options.Logging = app?.Logging ?? options.Logging;
        options.Startup = app?.Startup ?? options.Startup;

        DnsFileModel? dns = ReadYaml<DnsFileModel>(DnsConfigPath);
        if (dns?.Providers is { Count: > 0 } providers)
        {
            options.Dns.Providers = providers
                .Where(p => !string.IsNullOrWhiteSpace(p.Primary))
                .Select(p => new DnsProvider(
                    p.Name?.Trim() ?? string.Empty,
                    p.Primary.Trim(),
                    p.Backup?.Trim() ?? string.Empty))
                .ToList();
        }

        HostsFileModel? hosts = ReadYaml<HostsFileModel>(HostsConfigPath);
        if (hosts is not null)
        {
            options.Hosts.Enabled = hosts.Enabled ?? options.Hosts.Enabled;
            if (hosts.Entries.Count > 0)
            {
                options.Hosts.Entries = hosts.Entries
                    .Where(e => !string.IsNullOrWhiteSpace(e.IpAddress) && !string.IsNullOrWhiteSpace(e.HostName))
                    .Select(e => new HostsEntry(
                        e.IpAddress.Trim(),
                        e.HostName.Trim(),
                        e.Comment?.Trim() ?? string.Empty))
                    .ToList();
            }
        }

        SniFixFileModel? sniFix = ReadYaml<SniFixFileModel>(SniFixConfigPath);
        if (sniFix is not null)
        {
            options.SniFix.Enabled = sniFix.Enabled ?? options.SniFix.Enabled;
            if (sniFix.Groups.Count > 0)
            {
                var groups = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase);
                foreach ((string key, SniFixGroupFileModel group) in sniFix.Groups)
                {
                    groups[key] = new SniFixGroupOptions
                    {
                        Enabled = group.Enabled,
                        Domains = group.Domains
                            .Where(d => !string.IsNullOrWhiteSpace(d.Host))
                            .Select(d => new SniFixDomain(
                                d.Host.Trim(),
                                d.FallbackIp?.Trim() ?? string.Empty))
                            .ToList(),
                    };
                }

                options.SniFix.Groups = groups;
            }
        }

        ToolsFileModel? tools = ReadYaml<ToolsFileModel>(ToolsConfigPath);
        if (tools is not null)
        {
            options.Tools.CampusSpeedTestUrl = tools.CampusSpeedTestUrl ?? options.Tools.CampusSpeedTestUrl;
            options.Tools.InternetSpeedTestUrl = tools.InternetSpeedTestUrl ?? options.Tools.InternetSpeedTestUrl;
            if (tools.PingTargets.Count > 0)
            {
                options.Tools.PingTargets = tools.PingTargets
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(t => t.Trim())
                    .ToList();
            }
        }
    }

    private T? ReadYaml<T>(string path)
        where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
            {
                _log.Debug($"配置文件 {Path.GetFileName(path)} 为空，使用默认值", "配置");
                return null;
            }

            T? model = Deserializer.Deserialize<T>(text);
            _log.Debug($"已读取配置文件 {Path.GetFileName(path)}（{text.Length} 字符）", "配置");
            return model;
        }
        catch (Exception ex)
        {
            _log.Warn($"读取配置文件失败（{Path.GetFileName(path)}），该项使用默认值：{ex.Message}", "配置");
            return null;
        }
    }

    private static void WriteAtomic(string path, string content) => AtomicFile.WriteAllText(path, content);

    private static DnsFileModel ToFileModel(DnsOptions options) => new()
    {
        Providers = options.Providers
            .Select(p => new DnsProviderFileModel
            {
                Name = p.Name,
                Primary = p.Primary,
                Backup = p.Backup,
            })
            .ToList(),
    };

    private static HostsFileModel ToFileModel(HostsOptions options) => new()
    {
        Enabled = options.Enabled,
        Entries = options.Entries
            .Select(e => new HostsEntryFileModel
            {
                IpAddress = e.IpAddress,
                HostName = e.HostName,
                Comment = e.Comment ?? string.Empty,
            })
            .ToList(),
    };

    private static SniFixFileModel ToFileModel(SniFixOptions options) => new()
    {
        Enabled = options.Enabled,
        Groups = options.Groups.ToDictionary(
            pair => pair.Key,
            pair => new SniFixGroupFileModel
            {
                Enabled = pair.Value.Enabled,
                Domains = pair.Value.Domains
                    .Select(d => new SniFixDomainFileModel
                    {
                        Host = d.Host,
                        FallbackIp = d.FallbackIp ?? string.Empty,
                    })
                    .ToList(),
            },
            StringComparer.OrdinalIgnoreCase),
    };

    private static ToolsFileModel ToFileModel(ToolsOptions options) => new()
    {
        CampusSpeedTestUrl = options.CampusSpeedTestUrl,
        InternetSpeedTestUrl = options.InternetSpeedTestUrl,
        PingTargets = options.PingTargets.ToList(),
    };
}
