namespace AutoLoginNet;

/// <summary>应用数据路径（全部位于当前用户的漫游 AppData 目录）。</summary>
public static class AppPaths
{
    private const string FolderName = "AutologinForDrcom";

    /// <summary>
    /// 覆盖数据目录的环境变量名。
    /// 打包验证脚本（<c>Setup\Verify-PrunedPublish.ps1</c>）用它把裁剪后的发布目录
    /// 指向一个临时目录，避免写坏真实的 %AppData% 数据；也可以用来做便携式部署。
    /// </summary>
    public const string DataDirectoryOverrideVariable = "AUTOLOGIN_DATA_DIR";

    /// <summary>应用数据目录：默认 %AppData%\AutologinForDrcom，可通过环境变量覆盖。</summary>
    public static string DataDirectory { get; } = ResolveDataDirectory();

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
    public static string LogFile { get; } = Path.Combine(DataDirectory, "autologin.log");

    /// <summary>确保数据目录存在。</summary>
    public static void EnsureDataDirectory() => Directory.CreateDirectory(DataDirectory);

    private static string ResolveDataDirectory()
    {
        string? overridden = Environment.GetEnvironmentVariable(DataDirectoryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            try
            {
                return Path.GetFullPath(overridden.Trim());
            }
            catch
            {
                // 覆盖值非法（含非法字符等）时回退默认目录：
                // 这里处于静态初始化，抛出去会让整个进程以 TypeInitializationException 启动失败。
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            FolderName);
    }
}
