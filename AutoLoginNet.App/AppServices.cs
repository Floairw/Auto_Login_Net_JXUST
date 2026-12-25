using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Credentials;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Services;
using AutoLoginNet.Updates;
using AutoLoginNet.Windows;

namespace AutoLoginNet.App;

/// <summary>
/// 组合根：集中构造并持有全部服务。
/// <para>
/// 项目刻意不引入 DI 容器：服务数量少、生命周期与进程一致，
/// 显式构造比容器更易读，也让依赖关系一眼可见。
/// </para>
/// </summary>
public sealed class AppServices : IAppServices, IDisposable
{
    /// <summary>HTTP 探测用的基线实现；<see cref="HttpClient"/> 重建时原地替换其 HttpClient。</summary>
    private NetworkProbe _probe;

    /// <summary>校园网环境守卫：不在校园网时暂停 hosts 注入与 SNI 修复。</summary>
    private readonly CampusEnvironmentGuard _campusGuard;

    /// <summary>更新检查专用 HttpClient；切换通道时随检查器一起重建。</summary>
    private HttpClient _updateHttp;

    /// <summary>「本次运行是否已经发起过启动时自动登录」的会话级标记。</summary>
    private int _autoLoginClaimed;

    /// <summary>进程级取消源：进程退出时取消，通知在飞的登录、注销与下载尽快结束。</summary>
    private readonly CancellationTokenSource _lifetimeCts = new();

    /// <summary>构造应用服务集合：准备目录、迁移旧数据、加载配置，并初始化日志与各业务服务。</summary>
    /// <param name="enableHotReload">
    /// 命令行模式传 false：一次性的命令不需要监听配置变化，
    /// 也能避免与正在运行的图形实例重复监听同一批文件。
    /// </param>
    /// <param name="logFileName">
    /// 日志文件名。命令行模式用独立文件，避免与图形实例争用同一个日志（同时写会互相丢日志）。
    /// </param>
    public AppServices(bool enableHotReload = true, string logFileName = "autologin.log")
    {
        _dispatcher = new DispatcherQueueUiAdapter(() => App.MainWindow?.DispatcherQueue);

        // 数据/日志/备份都放在与安装位置一致的目录下：先建目录，再把旧版 %AppData% 数据搬过来
        AppPaths.EnsureDirectories();
        LegacyMigrationReport legacyMigration = LegacyDataMigration.MigrateIfNeeded();
        // 上一版把备份类文件（hosts 备份、跃点快照、.bak）平铺在 Appdata，这里搬到 Backup
        int movedBackups = LegacyDataMigration.MigratePreviousLayoutFiles(AppPaths.RootDirectory);

        // 日志要先就绪，后续所有服务与配置读取才能留下线索
        var bootstrapOptions = new AppOptions();
        bootstrapOptions.Normalize();

        Log = new FileLogService(
            Path.Combine(AppPaths.LogDirectory, logFileName),
            bootstrapOptions.Logging.MaxFileSizeMb,
            bootstrapOptions.Logging.RetainedFileCount,
            bootstrapOptions.Logging.InMemoryCapacity);

        // 界面桥接：日志就绪后再建（对话框失败要记日志），窗口仍然延迟取
        Dialog = new ContentDialogService(() => App.MainWindow?.Content?.XamlRoot, Log);
        Theme = new ThemeApplier(() => App.MainWindow?.Theme);
        Busy = new BusyIndicator(busy => App.MainWindow?.SetBusy(busy));

        if (legacyMigration.HasChanges || movedBackups > 0)
        {
            string message = $"旧数据迁移完成：迁移 {legacyMigration.Migrated} 个文件、清理 {legacyMigration.Removed} 个旧文件";
            if (movedBackups > 0)
            {
                message += $"，搬移 {movedBackups} 个备份文件到 Backup";
            }

            if (legacyMigration.Failed > 0)
            {
                message += $"，{legacyMigration.Failed} 个文件暂未处理（下次启动重试）";
            }

            Log.Info(message, "应用");
        }

        // 业务配置已按功能拆分到数据目录下的六个 YAML 文件（旧 appsettings.json 首次启动自动迁移）
        Settings = new YamlSettingsService(AppPaths.DataDirectory, Log, AppPaths.BackupDirectory);
        Options = Settings.Load();

        // 日志服务在配置读取前先用默认值启动，读到真实配置后立即更新滚动大小、份数与内存容量
        ApplyLogOptions();

        // 开发者日志开关来自 app.yaml；配置读取完成后立即生效，之后的启动过程才会记录 Debug 细节
        Log.SetVerbose(Options.Logging.DeveloperLog);
        if (Options.Logging.DeveloperLog)
        {
            Log.Debug($"开发者日志已开启（配置目录 {AppPaths.DataDirectory}）", "应用");
        }

        HttpClient = CreateHttpClient(Options);
        _probe = new NetworkProbe(HttpClient, Log);

        CredentialStore = new JsonCredentialStore(
            AppPaths.CredentialsFile,
            new Windows.DpapiCredentialProtector(),
            Log);

        Authenticator = new DrComAuthenticator(Options, HttpClient, Log);
        NetworkDetector = new NetworkDetector(Options, _probe, Log);
        LoginService = new LoginService(Authenticator, NetworkDetector, CredentialStore, Log);
        LogoutService = new DrComLogoutService(Options, HttpClient, Log);
        PingService = new PingService(_probe);

        // 更新检查用独立 HttpClient：GitHub 首次握手可能较慢，不跟随认证超时（默认 3 秒）
        _updateHttp = CreateUpdateHttpClient();
        UpdateChecker = new GitHubUpdateChecker(_updateHttp, Log, AppVersion.Value, Options.Update.Channel);
        UpdateDownloader = new UpdateDownloader(CreateDownloadHttpClient(), Log);
        DnsLatencyProbe = new UdpDnsLatencyProbe();

        AdapterResolver = new WindowsNetworkAdapterResolver(Log);

        // DNS 优选候选列表来自 dns.yaml，不再硬编码在服务里
        DnsService = new WindowsDnsService(
            Log,
            Options.Dns.Providers);

        // 跃点快照是「修改系统跃点前的备份」，落盘到 Backup 目录：重启后仍要能一键恢复原值
        AdapterPriority = new WindowsAdapterPriorityService(
            Log,
            new AdapterPrioritySnapshotStore(Path.Combine(AppPaths.BackupDirectory, AdapterPrioritySnapshotStore.FileName)));

        AutoStart = new ScheduledTaskAutoStartService(
            Log,
            Path.Combine(AppPaths.DataDirectory, "autostart.json"));

        HostsFile = new WindowsHostsFileService(Options, Log);

        UiSettings = new UiSettingsStore(AppPaths.UiSettingsFile, Log);
        UiSettings.Load();

        // SNI 修复的分组开关与域名表都在 sni-fix.yaml 里，不再存放在界面设置中
        SniFix = new SniFixService(Options, Log);

        // 通知用托盘气泡：延迟取托盘实例，组合根构造时主窗口还不存在
        Notification = new TrayNotificationService(() => App.MainWindow?.Tray, Log);

        // 一键诊断包：把环境、日志、脱敏后的配置与网络快照打成 zip
        Diagnostics = new DiagnosticsBundleService(
            Log,
            Settings,
            NetworkDetector,
            AdapterResolver,
            AppVersion.Value,
            AppPaths.DataDirectory,
            AppPaths.LogDirectory);

        // 配置体检：读取时的报告在校正（Normalize）之前生成，能反映用户真正写错的值
        ConfigCheck = Settings.LastLoadReport ?? ConfigValidator.Validate(Options);
        LogConfigIssues(ConfigCheck);

        // 配置热重载：外部修改 YAML 时只提示，由用户点「重新加载配置」应用，
        // 避免读到一半的半套配置被自动应用；命令行模式不启动监听
        ConfigWatcher = new ConfigHotReloadService(Settings, Log);
        if (enableHotReload)
        {
            ConfigWatcher.Reloaded += OnConfigReloaded;
            ConfigWatcher.Start();
        }

        // 全局网络连接状态：外壳侧栏与首页必须共享同一个实例，否则两处状态会互相矛盾。
        // 放在组合根上而不是某个页面里，页面重建（以及自启/正常两条启动路径）都不会产生第二份。
        Connectivity = new ConnectivityViewModel(NetworkDetector);

        // 不在校园网（外网可达、认证服务器不可达）时暂停两个 hosts 功能，回到校园网后恢复
        _campusGuard = new CampusEnvironmentGuard(Connectivity, NetworkDetector, HostsFile, SniFix, UiSettings, Log, NetworkWriteGate.Shared);

        // 视图模型工厂放在组合根末尾：此时服务与共享的 Connectivity 都已就绪，
        // 页面构造时直接取用，不再重复传参
        ViewModels = new ViewModelFactory(this, Connectivity);

        Log.Info(
            $"应用启动 v{AppVersion.Value}，认证服务器 {Options.Auth.Host}:{Options.Auth.Port}",
            "应用");
    }

    public ISettingsService Settings { get; }

    public AppOptions Options { get; }

    public ILogService Log { get; }

    /// <summary>当前使用的 HttpClient（HTTP 超时变更后会被重建）。</summary>
    public HttpClient HttpClient { get; private set; }

    /// <summary>更新检查服务（使用独立 HttpClient，不受认证 HTTP 超时影响）。</summary>
    public IUpdateChecker UpdateChecker { get; private set; }

    /// <summary>
    /// 切换更新通道：重建检查器，让下一次「检查更新」立即按新通道请求。
    /// </summary>
    public void SetUpdateChannel(UpdateChannel channel)
    {
        Options.Update.Channel = channel;

        // 旧检查器持有自己的 HttpClient：一并替换并释放，避免每次切换都漏一个连接池
        HttpClient previous = _updateHttp;
        _updateHttp = CreateUpdateHttpClient();
        UpdateChecker = new GitHubUpdateChecker(_updateHttp, Log, AppVersion.Value, channel);
        // 检查可能仍在用旧检查器发请求：延迟释放旧连接池，避免切换通道瞬间打断在飞请求
        _ = DisposeHttpClientLaterAsync(previous, TimeSpan.FromSeconds(60));

        Log.Info($"更新通道已切换为 {UpdateChannelParser.ToValue(channel)}", "更新");
    }

    /// <summary>安装包下载服务（独立 HttpClient，超时 10 分钟）。</summary>
    public IUpdateDownloader UpdateDownloader { get; }

    public ICredentialStore CredentialStore { get; }

    public IAuthenticator Authenticator { get; private set; }

    public ILoginService LoginService { get; private set; }

    /// <summary>校园网注销（断开在线认证会话）。</summary>
    public ILogoutService LogoutService { get; private set; }

    public INetworkDetector NetworkDetector { get; private set; }

    public IPingService PingService { get; }

    /// <summary>DNS 延迟探测（真实 UDP 查询，而非 ICMP）。</summary>
    public IDnsLatencyProbe DnsLatencyProbe { get; }

    /// <summary>上网网卡解析（路由表优先，网关回退）。DNS 相关功能与托盘菜单共用。</summary>
    public INetworkAdapterResolver AdapterResolver { get; }

    public IDnsService DnsService { get; }

    /// <summary>把某张网卡设为系统首选（修改 IPv4 接口跃点）的服务。</summary>
    public IAdapterPriorityService AdapterPriority { get; }

    public IAutoStartService AutoStart { get; }

    /// <summary>hosts 文件读写（校园网域名静态解析）。</summary>
    public IHostsFileService HostsFile { get; }

    public UiSettingsStore UiSettings { get; }

    /// <summary>游戏平台 SNI 修复（按开关维护本机 TLS 分片代理）。</summary>
    public SniFixService SniFix { get; }

    /// <summary>后台结果通知（托盘气泡）。</summary>
    public INotificationService Notification { get; }

    /// <summary>一键诊断包导出。</summary>
    public DiagnosticsBundleService Diagnostics { get; }

    /// <summary>启动时的配置体检结果。</summary>
    public ConfigCheckReport ConfigCheck { get; private set; }

    /// <summary>监听配置文件外部变化的服务。</summary>
    public ConfigHotReloadService ConfigWatcher { get; }

    /// <summary>检测到配置文件被外部修改（参数里是变化的文件名）。</summary>
    public event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally;

    /// <summary>
    /// 本次运行的会话状态：账号（脱敏）、运营商、登录时间与在线时长。
    /// 纯内存，不查询 ePortal 服务端；界面用它渲染「会话状态」卡片。
    /// </summary>
    public SessionStatusTracker Session { get; } = new();

    /// <summary>
    /// 全局网络连接状态：外壳侧栏与首页共享同一个实例。
    /// <para>
    /// 放在与进程同生命周期的组合根上：首页在 <c>MainWindow</c> 构造期间创建，
    /// 此时 <see cref="App.MainWindow"/> 仍为 null，页面自己 new 一份会让侧栏订阅另一份实例。
    /// </para>
    /// </summary>
    public ConnectivityViewModel Connectivity { get; }

    /// <summary>
    /// 视图模型工厂：页面通过它创建视图模型，不再各自 <c>new</c>，也不必逐个搬运服务。
    /// <para>
    /// 共享实例（例如 <see cref="Connectivity"/>）由工厂注入同一份，页面不会拿到副本。
    /// </para>
    /// </summary>
    public IViewModelFactory ViewModels { get; }

    /// <summary>
    /// 开机自启路径的静默登录结果：true 成功、false 失败、null 表示本进程没有走过静默登录。
    /// <para>
    /// 界面据此还原「已在线」状态——否则用户打开自启实例后，注销按钮会因为「还没检测过网络环境」而不可用。
    /// </para>
    /// </summary>
    public bool? StartupLoginSucceeded { get; private set; }

    /// <summary>
    /// 界面线程队列（包装主窗口的 DispatcherQueue）。视图模型用它把更新合并为一次界面刷新，
    /// 避免后台高频事件（例如日志写入）直接冲击 UI 线程。
    /// </summary>
    public IUiDispatcher Dispatcher => _dispatcher;

    /// <summary>进程退出时取消：在飞的登录/注销/下载应尽快结束。</summary>
    public CancellationToken LifetimeToken => _lifetimeCts.Token;

    /// <summary>当前可执行文件路径，供视图模型组装开机自启命令。</summary>
    public string ExecutablePath => ShellHelper.ExecutablePath;

    /// <summary>程序版本号（界面与诊断包展示用）。</summary>
    public string Version => AppVersion.Value;

    /// <summary>开机自启参数（计划任务把它传给本程序）。</summary>
    public string AutoStartArgument => StartupRouter.AutoStartArgument;

    /// <summary>确认与提示对话框（ContentDialog 实现）。</summary>
    public IDialogService Dialog { get; }

    /// <summary>打开目录、网址与文件。</summary>
    public IShellLauncher Shell { get; } = new ShellLauncher();

    /// <summary>主题应用（主窗口 ThemeService 的包装）。</summary>
    public IThemeApplier Theme { get; }

    /// <summary>全局忙碌指示条。</summary>
    public IBusyIndicator Busy { get; }

    /// <summary>
    /// 退出并启动已下载的安装程序：先完成退出清理，再启动安装器并结束进程。
    /// <para>
    /// 不能直接 <c>Close()</c>：开启「关闭到托盘」时那只是把窗口收进托盘，进程仍在，
    /// 安装向导升级时会撞文件占用。
    /// </para>
    /// </summary>
    /// <param name="installerPath">已下载的安装包路径。</param>
    public async Task ShutdownForUpdateAsync(string installerPath)
    {
        if (App.MainWindow is MainWindow window)
        {
            await window.ShutdownForUpdateAsync(installerPath);
            return;
        }

        Log.Warn("主窗口尚未创建，无法执行升级安装退出流程", "更新");
    }

    private readonly IUiDispatcher _dispatcher;

    /// <summary>
    /// 认领「本次运行的启动时自动登录」机会。
    /// <para>
    /// 每次返回首页都会新建 <see cref="ViewModels.DashboardViewModel"/>，
    /// 视图模型内部的标记会随之归零并再次自动登录（表现为凭据被重复保存、重复认证）。
    /// 因此把标记放在与进程同生命周期的组合根上，只有第一个调用者拿到 true。
    /// </para>
    /// </summary>
    /// <returns>本次调用是否为唯一的认领者。</returns>
    public bool TryClaimStartupAutoLogin()
        => Interlocked.CompareExchange(ref _autoLoginClaimed, 1, 0) == 0;

    /// <summary>
    /// 记录静默登录结果，并认领「启动时自动登录」机会。
    /// <para>
    /// 认领必须发生在界面创建之前：静默登录已经登录过一次，界面若再自动登录就会重复认证。
    /// </para>
    /// </summary>
    public void MarkStartupLoginCompleted(bool succeeded)
    {
        StartupLoginSucceeded = succeeded;
        TryClaimStartupAutoLogin();
    }

    /// <summary>
    /// 重建 HttpClient 并让依赖它的服务指向新实例。
    /// 仅用于「HTTP 超时」被修改的场景——该属性无法在实例创建后调整。
    /// </summary>
    public void RecreateHttpClient()
    {
        HttpClient old = HttpClient;
        HttpClient = CreateHttpClient(Options);

        // 只替换探测器里的 HttpClient，不重建 NetworkDetector：
        // Connectivity 与 Diagnostics 在组合根构造时就捕获了 detector，
        // 重建实例会让它们一直持有已释放的旧 HttpClient（改完超时后网络检测恒定失败）。
        _probe.UpdateHttpClient(HttpClient);

        // 在飞探测可能还握着旧实例：延迟释放，避免替换瞬间拿到已释放的 HttpClient
        _ = DisposeHttpClientLaterAsync(old);

        Authenticator = new DrComAuthenticator(Options, HttpClient, Log);
        LoginService = new LoginService(Authenticator, NetworkDetector, CredentialStore, Log);
        LogoutService = new DrComLogoutService(Options, HttpClient, Log);

        Log.Info($"HTTP 客户端已重建（超时 {Options.Auth.HttpTimeoutSeconds} 秒）", "配置");
    }

    /// <summary>外部改配置时只记日志并转发事件：真正应用由设置页的「重新加载配置」触发。</summary>
    private void OnConfigReloaded(object? sender, ConfigReloadedEventArgs e)
    {
        string files = e.ChangedFileNames.Count == 0 ? "配置文件" : string.Join("、", e.ChangedFileNames);
        Log.Info($"检测到配置文件变化（{files}），等待用户确认后重新加载", "配置");
        ConfigChangedExternally?.Invoke(this, e.ChangedFileNames);
    }

    /// <summary>把体检结果写进日志：错误逐条 Error、警告逐条 Warn，全部正常时只记 Debug。</summary>
    private void LogConfigIssues(ConfigCheckReport report)
    {
        if (!report.HasIssues)
        {
            Log.Debug("配置体检：未发现问题", "配置");
            return;
        }

        foreach (ConfigIssue issue in report.Issues)
        {
            string line = $"配置体检（{issue.FileName} {issue.Field}）：{issue.Message}";
            if (issue.Severity == ConfigIssueSeverity.Error)
            {
                Log.Error(line, "配置");
            }
            else
            {
                Log.Warn(line, "配置");
            }
        }
    }

    /// <summary>把当前 Options 的日志滚动参数应用到已创建的日志服务。</summary>
    private void ApplyLogOptions()
    {
        if (Log is FileLogService fileLog)
        {
            fileLog.ApplyLimits(
                Options.Logging.MaxFileSizeMb,
                Options.Logging.RetainedFileCount,
                Options.Logging.InMemoryCapacity);
        }
    }

    /// <summary>
    /// 重新加载配置文件并应用到现有服务。
    /// <para>
    /// 逐节复制到同一个 <see cref="Options"/> 实例上，持有它的服务（认证、探测、SNI）能读到新值；
    /// HTTP 超时变化时重建 HttpClient。SNI 代理与 hosts 托管块需要重新开关一次才按新域名表工作。
    /// 读取失败时不改动现有配置与相关服务，只更新体检结果并记录错误日志。
    /// </para>
    /// </summary>
    public ReloadOptionsResult ReloadOptions()
    {
        AppOptions loaded;
        try
        {
            loaded = Settings.Load();
        }
        catch (Exception ex)
        {
            // 真实实现不会向外抛异常；兜底其他实现，失败时保持当前配置不变
            string error = ex.Message;
            ConfigCheck = Settings.LastLoadReport ?? ConfigLoadReport.Create(null, error);
            Log.Error($"重新加载配置失败，已保留当前生效的配置：{error}", "配置");
            return ReloadOptionsResult.Fail(error);
        }

        if (Settings.LoadFailed)
        {
            string reason = Settings.LoadErrorDetail ?? "配置文件损坏或不可读";
            ConfigCheck = Settings.LastLoadReport ?? ConfigLoadReport.Create(null, reason);
            Log.Error($"重新加载配置失败，已保留当前生效的配置：{reason}", "配置");
            return ReloadOptionsResult.Fail(reason);
        }

        int previousTimeout = Options.Auth.HttpTimeoutSeconds;
        bool previousDeveloperLog = Options.Logging.DeveloperLog;
        UpdateChannel previousChannel = Options.Update.Channel;

        // 与保存共用同一套原地同步：持有 Options 引用的服务能立即读到新值
        Options.CopyFrom(loaded);
        ApplyLogOptions();
        if (DnsService is WindowsDnsService dnsService)
        {
            dnsService.UpdateProviders(Options.Dns.Providers);
        }

        if (previousTimeout != Options.Auth.HttpTimeoutSeconds)
        {
            RecreateHttpClient();
        }

        if (previousDeveloperLog != Options.Logging.DeveloperLog)
        {
            Log.SetVerbose(Options.Logging.DeveloperLog);
        }

        if (previousChannel != Options.Update.Channel)
        {
            SetUpdateChannel(Options.Update.Channel);
        }

        ConfigCheck = Settings.LastLoadReport ?? ConfigValidator.Validate(Options);
        LogConfigIssues(ConfigCheck);
        Log.Info("配置已重新加载", "配置");
        return ReloadOptionsResult.Success;
    }

    /// <summary>
    /// 保存配置并告知热重载服务「这次写入来自程序自身」。
    /// <para>
    /// 不标记的话，每次在界面上点保存都会触发监听并提示「配置被外部修改」。
    /// </para>
    /// </summary>
    public SettingsSaveResult SaveSettings(AppOptions options)
    {
        SettingsSaveResult result = Settings.Save(options);
        ConfigWatcher.NotifySelfWrite();
        return result;
    }

    /// <summary>
    /// 退出清理前让会在后台改动系统状态的组件先停下。
    /// <para>
    /// 只停守卫、不动其余服务：此时 hosts 清理还没开始，守卫若还活着就可能与清理交错。
    /// </para>
    /// </summary>
    public Task QuiesceForExitAsync() => _campusGuard.QuiesceAsync();

    /// <summary>
    /// 释放后台监听与 HTTP 连接池。
    /// <para>
    /// 图形界面用 <c>Environment.Exit</c> 结束、不依赖它；命令行模式与测试需要显式释放。
    /// </para>
    /// </summary>
    public void Dispose()
    {
        // 先取消进程级标记：在飞的登录、注销与下载立刻收到通知，之后再开始清理服务
        CancelLifetimeToken();

        try
        {
            _campusGuard.Dispose();
        }
        catch
        {
            // 守卫释放异常不应阻止其他服务释放
        }

        try
        {
            ConfigWatcher.Dispose();
        }
        catch
        {
            // 释放失败不影响退出
        }

        try
        {
            // SNI 服务要先停代理再释放，停不下来也不能拖住退出
            Task.Run(() => SniFix.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 超时或异常都直接继续
        }

        SafeDispose(HttpClient);
        SafeDispose(_updateHttp);

        // 令牌源放到最后释放：清理期间其他服务仍可能读取 LifetimeToken
        SafeDispose(_lifetimeCts);
    }

    /// <summary>
    /// 取消进程级标记。
    /// <para>
    /// 同一实例被重复 Dispose 时令牌源已释放，此时取消会抛 <see cref="ObjectDisposedException"/>；
    /// 已注册的取消回调抛异常则被包装成 <see cref="AggregateException"/>。两种情况都不应阻止退出。
    /// </para>
    /// </summary>
    private void CancelLifetimeToken()
    {
        try
        {
            _lifetimeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 重复 Dispose：取消已经发生过了
        }
        catch (AggregateException)
        {
            // 某个取消回调抛了异常，取消本身已经生效
        }
    }

    /// <summary>延迟释放被替换的 HttpClient，给在飞请求留出收尾时间。</summary>
    private static async Task DisposeHttpClientLaterAsync(HttpClient client, TimeSpan? delay = null)
    {
        await Task.Delay(delay ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        client.Dispose();
    }

    private static void SafeDispose(IDisposable disposable)
    {
        try
        {
            disposable.Dispose();
        }
        catch
        {
            // 释放失败不影响退出
        }
    }

    /// <summary>
    /// 认证与探测专用 HttpClient：密码在查询串里，必须绕开系统代理，也不跟随重定向，
    /// 避免带密码的 URL 被代理或 302 转发到其他主机。
    /// </summary>
    private static HttpClient CreateHttpClient(AppOptions options)
        => new(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
        })
        {
            Timeout = TimeSpan.FromSeconds(options.Auth.HttpTimeoutSeconds),
        };

    /// <summary>更新检查专用的 HttpClient：超时固定 10 秒，与认证超时配置无关。</summary>
    private static HttpClient CreateUpdateHttpClient() => new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>下载安装包专用的 HttpClient：大文件可能下载几分钟，超时放宽到 10 分钟。</summary>
    private static HttpClient CreateDownloadHttpClient() => new() { Timeout = TimeSpan.FromMinutes(10) };
}
