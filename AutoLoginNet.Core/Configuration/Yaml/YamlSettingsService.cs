using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Configuration.Yaml;

/// <summary>配置读写（YAML）。任何异常都被降级处理，保证应用始终能启动。</summary>
public interface ISettingsService
{
    /// <summary>配置文件所在目录。</summary>
    string DirectoryPath { get; }

    /// <summary>全部配置文件的完整路径（界面展示用）。</summary>
    IReadOnlyList<string> FilePaths { get; }

    /// <summary>上一次读取是否因文件损坏或不可读而回退默认值（文件缺失不算）。</summary>
    bool LoadFailed { get; }

    /// <summary>上一次读取失败的文件与原因；没有失败时为 null。</summary>
    string? LoadErrorDetail { get; }

    /// <summary>
    /// 上一次读取时的配置体检结果。
    /// <para>
    /// 必须在校正之前检查：<c>Normalize</c> 会静默修正非法数值、丢弃非法条目，
    /// 之后再检查就只能看到「已经被修好」的配置，用户写错什么永远得不到提示。
    /// </para>
    /// </summary>
    ConfigCheckReport? LastLoadReport { get; }

    /// <summary>读取配置；文件缺失或损坏时返回默认配置。</summary>
    AppOptions Load();

    /// <summary>写回配置（六个文件一起写）；返回写入结果，单个文件失败不影响其他文件。</summary>
    SettingsSaveResult Save(AppOptions options);

    /// <summary>用户主动恢复默认配置：只在这里允许覆盖上次读取失败的文件。</summary>
    SettingsSaveResult ResetToDefaults(AppOptions options);
}

/// <summary>配置保存结果。部分文件写入失败时，其余已写入的文件仍然保留。</summary>
public sealed class SettingsSaveResult
{
    private SettingsSaveResult(bool succeeded, IReadOnlyList<string> failedFileNames, string? errorMessage)
    {
        Succeeded = succeeded;
        FailedFileNames = failedFileNames;
        ErrorMessage = errorMessage;
    }

    /// <summary>全部文件都写入成功。</summary>
    public static SettingsSaveResult Success { get; } = new(true, Array.Empty<string>(), null);

    /// <summary>是否全部写入成功。</summary>
    public bool Succeeded { get; }

    /// <summary>写入失败的文件名（不含目录）；全部成功时为空。</summary>
    public IReadOnlyList<string> FailedFileNames { get; }

    /// <summary>失败时给界面展示的中文说明；成功时为 null。</summary>
    public string? ErrorMessage { get; }

    /// <summary>构造一个失败结果。</summary>
    public static SettingsSaveResult Fail(IReadOnlyList<string> failedFileNames, string errorMessage)
        => new(false, failedFileNames, errorMessage);
}

/// <summary>
/// 基于 YamlDotNet 的配置服务。
/// <para>
/// 业务配置按功能拆成六个 YAML 文件，分别对应认证服务器、日志启动、DNS 优选、
/// 校内域名解析、游戏平台 SNI 修复与工具外链，修改其中一项不会影响其余文件。
/// </para>
/// <para>
/// 首次启动时如果只找到旧版的 appsettings.json，会用它补齐缺失的 YAML 文件，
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

    /// <summary>保护六个配置文件的读写：否则 Load 可能读到 Save 只写了一部分的配置。</summary>
    private readonly object _sync = new();

    /// <summary>上一次 Load 是否因文件损坏/不可读而回退默认值。</summary>
    private volatile bool _loadFailed;

    /// <summary>上一次 Load 的失败说明（不含文件名）；成功时为 null。</summary>
    private volatile string? _loadError;

    /// <summary>上一次 Load 失败对应的文件名；整体加载失败时为 null。</summary>
    private volatile string? _loadErrorFile;

    /// <summary>校正前的配置体检结果；校正之后再看就看不到用户写错的值了。</summary>
    private volatile ConfigCheckReport? _lastLoadReport;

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

    public bool LoadFailed => _loadFailed;

    public string? LoadErrorDetail => _loadError is null
        ? null
        : _loadErrorFile is null ? _loadError : $"{_loadErrorFile}：{_loadError}";

    public ConfigCheckReport? LastLoadReport => _lastLoadReport;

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
        lock (_sync)
        {
            return LoadCore();
        }
    }

    /// <summary>读取六个文件并聚合；调用方需已持有锁。</summary>
    private AppOptions LoadCore()
    {
        _loadFailed = false;
        _loadError = null;
        _loadErrorFile = null;
        _lastLoadReport = null;

        try
        {
            Directory.CreateDirectory(DirectoryPath);

            // 一个 YAML 都没有：要么是全新安装，要么是老版本升级上来的
            if (!FilePaths.Any(File.Exists))
            {
                return CompleteMigratedLoad(MigrateFromLegacy());
            }

            // 上次迁移只写出了一部分文件（旧 JSON 还在、又没有 .bak）：
            // 重新迁移，否则旧配置会被静默忽略，用户只能看到一部分默认值。
            if (File.Exists(LegacySettingsPath)
                && !File.Exists(LegacyBackupPath)
                && !FilePaths.All(File.Exists))
            {
                _log.Warn("检测到上次配置迁移未完成，正在重新迁移旧 appsettings.json", "配置");
                return CompleteMigratedLoad(MigrateFromLegacy());
            }

            var options = new AppOptions();
            ReadInto(options);
            MigrateUiSniSwitchesIfMissing(options);

            // 必须在 Normalize 之前：后者会静默修正数值、丢弃非法条目，之后体检就看不到问题
            // 单个文件解析失败时 ReadYaml 已把 _loadFailed 置位，这里把失败原因并入报告，
            // 否则启动体检只看到「回退后的默认值没问题」，用户不知道配置其实没读出来。
            ConfigCheckReport validation = ConfigValidator.Validate(options);
            _lastLoadReport = _loadFailed
                ? ConfigLoadReport.Create(validation, _loadErrorFile, _loadError ?? "未知原因")
                : validation;
            options.Normalize();

            _log.Info($"读取配置文件成功（{FileNames.Length} 个 YAML 文件）", "配置");
            return options;
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            _loadError = ex.Message;
            _loadErrorFile = null;
            _lastLoadReport = ConfigLoadReport.Create(null, ex.Message);
            _log.Warn($"读取配置文件失败，已回退默认配置：{ex.Message}", "配置");
            var defaults = new AppOptions();
            defaults.Normalize();
            return defaults;
        }
    }

    /// <summary>旧配置迁移路径的收尾：迁移过程中读 YAML 失败时同样把原因写进体检报告。</summary>
    private AppOptions CompleteMigratedLoad(AppOptions options)
    {
        if (_loadFailed)
        {
            _lastLoadReport = ConfigLoadReport.Create(
                ConfigValidator.Validate(options),
                _loadErrorFile,
                _loadError ?? "未知原因");
        }

        return options;
    }

    public SettingsSaveResult Save(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_sync)
        {
            return SaveCore(options);
        }
    }

    /// <summary>用户主动恢复默认：解除「读取失败」保护后照常写盘。</summary>
    public SettingsSaveResult ResetToDefaults(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_sync)
        {
            _loadFailed = false;
            _loadError = null;
            _loadErrorFile = null;
            return SaveCore(options);
        }
    }

    /// <summary>写六个文件；调用方需已持有锁。</summary>
    private SettingsSaveResult SaveCore(AppOptions options)
    {
        // 上一次没读出用户配置就写盘，会把损坏/被占用的文件直接覆盖成默认值
        if (_loadFailed)
        {
            List<string> protectedFiles = FilePaths
                .Where(File.Exists)
                .Select(path => Path.GetFileName(path)!)
                .ToList();

            string refused = $"上次读取配置失败（{LoadErrorDetail ?? "未提供原因"}），已阻止用默认值覆盖原配置：{string.Join("、", protectedFiles)}";
            _log.Error($"保存配置被阻止：{refused}", "配置");
            return SettingsSaveResult.Fail(protectedFiles, refused);
        }

        try
        {
            options.Normalize();
            Directory.CreateDirectory(DirectoryPath);
        }
        catch (Exception ex)
        {
            string message = $"保存配置失败：{ex.Message}";
            _log.Error(message, "配置");
            return SettingsSaveResult.Fail(Array.Empty<string>(), message);
        }

        var failedFiles = new List<string>();
        WriteFilesAsGroup(options, failedFiles);

        if (failedFiles.Count == 0)
        {
            _log.Info($"配置已保存到 {DirectoryPath}", "配置");
            return SettingsSaveResult.Success;
        }

        string error = $"以下配置文件写入失败：{string.Join("、", failedFiles)}";
        _log.Error($"保存配置失败：{error}", "配置");
        return SettingsSaveResult.Fail(failedFiles, error);
    }

    /// <summary>
    /// 老版本升级：读旧 appsettings.json 与 ui-settings.json，补齐缺失的 YAML 文件
    /// （已存在的文件不覆盖），六个文件齐了才把旧配置改名为 appsettings.json.bak（保留可回滚，但不再读取）。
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

        // 旧 JSON 只作为缺失文件的默认值：已存在的 YAML 是用户改过的，一律不覆盖。
        var failedFiles = new List<string>();
        WriteFiles(options, FilePaths.Where(path => !File.Exists(path)), failedFiles);
        if (failedFiles.Count > 0)
        {
            _log.Warn($"旧配置迁移时有 {failedFiles.Count} 个 YAML 文件未写出，下次启动会重试", "配置");
        }

        // 只有六个文件都齐了才改名，避免写失败时把旧配置藏起来；没齐则下次启动重试。
        if (FilePaths.All(File.Exists))
        {
            if (hasLegacyConfig)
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

            // 以磁盘上的 YAML 为准返回：已有文件优先，旧 JSON 只补缺失项。
            var merged = new AppOptions();
            ReadInto(merged);
            merged.Normalize();
            return merged;
        }

        // 还有文件没写出来：已有文件以磁盘为准，缺失项沿用旧 JSON 的值，本次不改名。
        ReadInto(options);
        options.Normalize();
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
        if (app?.Update is { } update)
        {
            // 旧配置没有 update 段时保持默认（stable）；非法值由 Parse 回退 stable
            options.Update.Channel = UpdateChannelParser.Parse(update.Channel);
        }

        DnsFileModel? dns = ReadYaml<DnsFileModel>(DnsConfigPath);
        if (dns?.Providers is { Count: > 0 } providers)
        {
            List<DnsProvider> loaded = providers
                .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Primary))
                .Select(p => new DnsProvider(
                    p.Name?.Trim() ?? string.Empty,
                    p.Primary.Trim(),
                    p.Backup?.Trim() ?? string.Empty))
                .ToList();
            if (loaded.Count > 0)
            {
                options.Dns.Providers = loaded;
            }
        }

        HostsFileModel? hosts = ReadYaml<HostsFileModel>(HostsConfigPath);
        if (hosts is not null)
        {
            options.Hosts.Enabled = hosts.Enabled ?? options.Hosts.Enabled;
            if (hosts.Entries is { Count: > 0 } entries)
            {
                List<HostsEntry> loaded = entries
                    .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.IpAddress) && !string.IsNullOrWhiteSpace(e.HostName))
                    .Select(e => new HostsEntry(
                        e.IpAddress.Trim(),
                        e.HostName.Trim(),
                        e.Comment?.Trim() ?? string.Empty))
                    .ToList();
                if (loaded.Count > 0)
                {
                    options.Hosts.Entries = loaded;
                }
            }
        }

        SniFixFileModel? sniFix = ReadYaml<SniFixFileModel>(SniFixConfigPath);
        if (sniFix is not null)
        {
            options.SniFix.Enabled = sniFix.Enabled ?? options.SniFix.Enabled;
            ApplyUu(sniFix.Uu, options.SniFix.Uu);
            ApplyUdpDns(sniFix.UdpDns, options.SniFix.UdpDns);
            if (sniFix.Groups is { Count: > 0 } configuredGroups)
            {
                var groups = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase);
                foreach ((string key, SniFixGroupFileModel? group) in configuredGroups)
                {
                    if (string.IsNullOrWhiteSpace(key) || group is null)
                    {
                        continue;
                    }

                    List<SniFixDomain> domains = (group.Domains ?? new List<SniFixDomainFileModel>())
                        .Where(d => d is not null && !string.IsNullOrWhiteSpace(d.Host))
                        .Select(d => new SniFixDomain(
                            d.Host.Trim(),
                            d.FallbackIp?.Trim() ?? string.Empty,
                            d.PreferFallbackIp ?? false))
                        .ToList();
                    groups[key] = new SniFixGroupOptions
                    {
                        Enabled = group.Enabled,
                        Domains = domains,
                    };
                }

                if (groups.Count > 0)
                {
                    options.SniFix.Groups = groups;
                }
            }
        }

        ToolsFileModel? tools = ReadYaml<ToolsFileModel>(ToolsConfigPath);
        if (tools is not null)
        {
            options.Tools.CampusSpeedTestUrl = tools.CampusSpeedTestUrl ?? options.Tools.CampusSpeedTestUrl;
            options.Tools.InternetSpeedTestUrl = tools.InternetSpeedTestUrl ?? options.Tools.InternetSpeedTestUrl;
            if (tools.PingTargets is { Count: > 0 } pingTargets)
            {
                List<string> loaded = pingTargets
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(t => t.Trim())
                    .ToList();
                if (loaded.Count > 0)
                {
                    options.Tools.PingTargets = loaded;
                }
            }
        }
    }

    /// <summary>把 sni-fix.yaml 的 uu 节点并入现有配置；文件里没写的字段保持默认值。</summary>
    private static void ApplyUu(SniFixUuFileModel? model, SniFixUuOptions options)
    {
        if (model is null)
        {
            return;
        }

        options.TcpChunkSize = model.TcpChunkSize ?? options.TcpChunkSize;
        options.TcpChunkDelayMs = model.TcpChunkDelayMs ?? options.TcpChunkDelayMs;
        options.UdpProbePort = model.UdpProbePort ?? options.UdpProbePort;

        if (model.TcpPorts is { Count: > 0 } tcpPorts)
        {
            options.TcpPorts = tcpPorts;
        }

        if (model.HostIps is { Count: > 0 } hostIps)
        {
            List<string> loaded = hostIps
                .Where(ip => !string.IsNullOrWhiteSpace(ip))
                .Select(ip => ip.Trim())
                .ToList();
            if (loaded.Count > 0)
            {
                options.HostIps = loaded;
            }
        }
    }

    /// <summary>把 sni-fix.yaml 的 udpDns 节点并入现有配置；文件里没写的字段保持默认值。</summary>
    private static void ApplyUdpDns(SniFixUdpDnsFileModel? model, SniFixUdpDnsOptions options)
    {
        if (model is null)
        {
            return;
        }

        options.TimeoutMs = model.TimeoutMs ?? options.TimeoutMs;
        options.CacheSeconds = model.CacheSeconds ?? options.CacheSeconds;

        if (model.Servers is { Count: > 0 } servers)
        {
            List<string> loaded = servers
                .Where(server => !string.IsNullOrWhiteSpace(server))
                .Select(server => server.Trim())
                .ToList();
            if (loaded.Count > 0)
            {
                options.Servers = loaded;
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
            _loadFailed = true;
            _loadErrorFile = Path.GetFileName(path);
            _loadError = ex.Message;
            _log.Warn($"读取配置文件失败（{Path.GetFileName(path)}），该项使用默认值：{ex.Message}", "配置");
            return null;
        }
    }

    /// <summary>写出指定路径对应的 YAML；单个文件失败只记录，不影响其他文件。</summary>
    private void WriteFiles(AppOptions options, IEnumerable<string> paths, List<string> failedFiles)
    {
        foreach (string path in paths)
        {
            try
            {
                WriteAtomic(path, SerializeFor(options, path));
            }
            catch (Exception ex)
            {
                string fileName = Path.GetFileName(path);
                failedFiles.Add(fileName);
                _log.Warn($"写入配置文件失败（{fileName}）：{ex.Message}", "配置");
            }
        }
    }

    /// <summary>
    /// 六个文件当成一组写：先全部写成临时文件并读回校验，再逐个替换。
    /// 替换阶段失败时用写入前的备份回滚已替换的文件，避免留下「新 auth + 旧 sni-fix」的混合代际。
    /// </summary>
    private void WriteFilesAsGroup(AppOptions options, List<string> failedFiles)
    {
        var staged = new List<(string Path, string Temp)>(FilePaths.Count);
        var replaced = new List<(string Path, string? Backup)>(FilePaths.Count);
        // 回滚失败的备份是恢复旧配置的唯一依据，finally 里不能删
        var failedBackups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            // 暂存失败时一个文件都不替换：半套新配置比保留旧配置更难排查
            foreach (string path in FilePaths)
            {
                string temp = $"{path}.stage.{Guid.NewGuid():N}";
                try
                {
                    // 用 AtomicFile 写 stage：保留 Flush(true) 落盘保证，替换阶段才不会用到未落盘的内容
                    AtomicFile.WriteAllText(temp, SerializeFor(options, path));

                    // 读回校验：落到磁盘的文本必须能解析，坏 YAML 替换上去等于删掉用户配置
                    Deserializer.Deserialize<object>(File.ReadAllText(temp));
                    staged.Add((path, temp));
                }
                catch (Exception ex)
                {
                    TryDeleteFile(temp);
                    string fileName = Path.GetFileName(path);
                    failedFiles.Add(fileName);
                    _log.Warn($"写入配置文件失败（{fileName}）：{ex.Message}", "配置");
                }
            }

            if (failedFiles.Count > 0)
            {
                return;
            }

            foreach (var item in staged)
            {
                string? backup = null;
                try
                {
                    // 先备份旧内容：替换中途失败要把已经换掉的文件恢复回去
                    if (File.Exists(item.Path))
                    {
                        backup = $"{item.Path}.bak.{Guid.NewGuid():N}";
                        File.Copy(item.Path, backup, overwrite: true);
                    }

                    File.Move(item.Temp, item.Path, overwrite: true);
                    replaced.Add((item.Path, backup));
                }
                catch (Exception ex)
                {
                    TryDeleteFile(backup);
                    string fileName = Path.GetFileName(item.Path);
                    failedFiles.Add(fileName);
                    _log.Warn($"写入配置文件失败（{fileName}）：{ex.Message}", "配置");
                }
            }

            // 只要有一个文件没换成，就把换过的恢复原样；本次新建的文件保留，
            // 与既有「单个文件失败不影响其他文件」的保存语义保持一致
            if (failedFiles.Count > 0)
            {
                failedBackups = RollbackReplacedFiles(replaced);
            }
        }
        finally
        {
            foreach (var item in staged)
            {
                TryDeleteFile(item.Temp);
            }

            foreach (var item in replaced)
            {
                // 回滚成功的备份已经没用了；回滚失败的必须留在原地
                if (item.Backup is null || !failedBackups.Contains(item.Backup))
                {
                    TryDeleteFile(item.Backup);
                }
            }
        }
    }

    /// <summary>
    /// 把已替换的文件恢复成写入前的内容；本次新建的文件保留不动。
    /// 返回未能回滚的备份路径：这些备份必须留在磁盘上，删掉就再也回不到旧配置。
    /// </summary>
    private HashSet<string> RollbackReplacedFiles(List<(string Path, string? Backup)> replaced)
    {
        var failedBackups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = replaced.Count - 1; i >= 0; i--)
        {
            (string path, string? backup) = replaced[i];
            if (backup is null)
            {
                continue;
            }

            try
            {
                File.Move(backup, path, overwrite: true);
            }
            catch (Exception ex)
            {
                failedBackups.Add(backup);
                _log.Warn($"回滚配置文件失败（{Path.GetFileName(path)}），已保留备份 {backup}：{ex.Message}", "配置");
            }
        }

        return failedBackups;
    }

    /// <summary>删除临时或备份文件；删不掉不影响保存结果。</summary>
    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 残留文件不影响配置正确性，交给下次清理
        }
    }

    /// <summary>生成单个配置文件对应的 YAML 文本。</summary>
    private string SerializeFor(AppOptions options, string path)
    {
        if (path == AuthConfigPath)
        {
            return Serializer.Serialize(new AuthFileModel { Auth = options.Auth, Probes = options.Probes });
        }

        if (path == AppConfigPath)
        {
            return Serializer.Serialize(new AppFileModel
            {
                Logging = options.Logging,
                Startup = options.Startup,
                Update = new UpdateFileModel { Channel = UpdateChannelParser.ToValue(options.Update.Channel) },
            });
        }

        if (path == DnsConfigPath)
        {
            return Serializer.Serialize(ToFileModel(options.Dns));
        }

        if (path == HostsConfigPath)
        {
            return Serializer.Serialize(ToFileModel(options.Hosts));
        }

        if (path == SniFixConfigPath)
        {
            return Serializer.Serialize(ToFileModel(options.SniFix));
        }

        if (path == ToolsConfigPath)
        {
            return Serializer.Serialize(ToFileModel(options.Tools));
        }

        throw new ArgumentOutOfRangeException(nameof(path), path, "未知的配置文件路径");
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
        Uu = new SniFixUuFileModel
        {
            TcpChunkSize = options.Uu.TcpChunkSize,
            TcpChunkDelayMs = options.Uu.TcpChunkDelayMs,
            UdpProbePort = options.Uu.UdpProbePort,
            TcpPorts = options.Uu.TcpPorts.ToList(),
            HostIps = options.Uu.HostIps.ToList(),
        },
        UdpDns = new SniFixUdpDnsFileModel
        {
            Servers = options.UdpDns.Servers.ToList(),
            TimeoutMs = options.UdpDns.TimeoutMs,
            CacheSeconds = options.UdpDns.CacheSeconds,
        },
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
                        PreferFallbackIp = d.PreferFallbackIp ? true : null,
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
