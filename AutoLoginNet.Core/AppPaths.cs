namespace AutoLoginNet;

/// <summary>
/// 应用文件路径。数据、日志、备份都放在与程序安装位置一致的目录下：
/// 安装目录\Appdata 存配置、凭据、界面偏好、快照等数据文件；
/// 安装目录\Log 存日志文件（含滚动文件 autologin.log.N）；
/// 安装目录\Backup 存 hosts 备份与旧配置备份。
/// 环境变量 <see cref="RootDirectoryOverrideVariable"/> 可覆盖根目录：打包验证脚本用它隔离真实数据，
/// 便携部署时也可以把数据放到别处。
/// </summary>
public static class AppPaths
{
    /// <summary>
    /// 覆盖数据根目录的环境变量名（Appdata / Log / Backup 三个子目录都建在它下面）。
    /// 打包验证脚本（<c>Setup\Verify-PrunedPublish.ps1</c>）用它把裁剪后的发布目录指向临时目录，
    /// 避免写坏真实数据。
    /// </summary>
    public const string RootDirectoryOverrideVariable = "AUTOLOGIN_DATA_DIR";

    /// <summary>历史变量名，与 <see cref="RootDirectoryOverrideVariable"/> 等价。</summary>
    public const string DataDirectoryOverrideVariable = RootDirectoryOverrideVariable;

    /// <summary>程序所在目录（安装目录）；从发布目录直接运行时就是解压后的目录。</summary>
    public static string InstallDirectory { get; } = ResolveInstallDirectory();

    /// <summary>数据根目录：默认与安装目录一致，可用 <see cref="RootDirectoryOverrideVariable"/> 覆盖。</summary>
    public static string RootDirectory { get; } = ResolveRootDirectory();

    /// <summary>数据文件目录：<c>{根目录}\Appdata</c>。</summary>
    public static string DataDirectory { get; } = Path.Combine(RootDirectory, "Appdata");

    /// <summary>日志目录：<c>{根目录}\Log</c>。</summary>
    public static string LogDirectory { get; } = Path.Combine(RootDirectory, "Log");

    /// <summary>备份目录：<c>{根目录}\Backup</c>。</summary>
    public static string BackupDirectory { get; } = Path.Combine(RootDirectory, "Backup");

    /// <summary>旧版数据目录（%AppData%\AutologinForDrcom）；只用于首次启动时迁移，迁移后不再读写。</summary>
    public static string LegacyDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AutologinForDrcom");

    /// <summary>认证服务器与网络探测配置：auth.yaml。</summary>
    public static string AuthConfigFile { get; } = Path.Combine(DataDirectory, "auth.yaml");

    /// <summary>日志与启动策略配置：app.yaml。</summary>
    public static string AppConfigFile { get; } = Path.Combine(DataDirectory, "app.yaml");

    /// <summary>DNS 优选配置：dns.yaml。</summary>
    public static string DnsConfigFile { get; } = Path.Combine(DataDirectory, "dns.yaml");

    /// <summary>校内域名解析（hosts 注入）配置：hosts.yaml。</summary>
    public static string HostsConfigFile { get; } = Path.Combine(DataDirectory, "hosts.yaml");

    /// <summary>游戏平台 SNI 修复配置：sni-fix.yaml。</summary>
    public static string SniFixConfigFile { get; } = Path.Combine(DataDirectory, "sni-fix.yaml");

    /// <summary>工具页外链与诊断目标配置：tools.yaml。</summary>
    public static string ToolsConfigFile { get; } = Path.Combine(DataDirectory, "tools.yaml");

    /// <summary>旧版单一 JSON 配置；仅在首次启动时读取一次并迁移成 YAML。</summary>
    public static string LegacySettingsFile { get; } = Path.Combine(DataDirectory, "appsettings.json");

    /// <summary>界面偏好（主题等）：ui-settings.json，仍保留 JSON。</summary>
    public static string UiSettingsFile { get; } = Path.Combine(DataDirectory, "ui-settings.json");

    /// <summary>DPAPI 加密的登录凭据。</summary>
    public static string CredentialsFile { get; } = Path.Combine(DataDirectory, "credentials.json");

    /// <summary>日志文件。</summary>
    public static string LogFile { get; } = Path.Combine(LogDirectory, "autologin.log");

    /// <summary>确保数据、日志、备份三个目录存在。</summary>
    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(BackupDirectory);
    }

    private static string ResolveInstallDirectory()
    {
        string baseDirectory = AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory);
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
    }

    private static string ResolveRootDirectory()
    {
        string? overridden = Environment.GetEnvironmentVariable(RootDirectoryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            try
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(overridden.Trim()));
            }
            catch
            {
                // 覆盖值非法（含非法字符等）时回退安装目录：
                // 这里处于静态初始化，抛出去会让整个进程以 TypeInitializationException 启动失败。
            }
        }

        return InstallDirectory;
    }
}
