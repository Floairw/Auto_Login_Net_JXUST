using AutoLoginNet.Network;
using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.Input;

using AutoLoginNet.Presentation.Services;

// 项目基类与 CommunityToolkit 的 ObservableObject 同名：显式指向项目基类，避免二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;
// 全局忙碌条包装已抽到 Mvvm/UiOperationScope：用别名引入，避免整包导入 Mvvm 后与工具包同名类型冲突。
using UiOperationScope = AutoLoginNet.Presentation.Mvvm.UiOperationScope;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>上网网卡下拉项。<see cref="Name"/> 为 <c>null</c> 表示「自动选择」。</summary>
public sealed record AdapterChoice(string? Name, string Label);

/// <summary>
/// 网络工具页里的「上网网卡 + 系统首选网卡」分块视图模型。
/// <para>
/// 只负责网卡枚举、偏好切换、系统首选网卡（接口跃点与默认路由跃点）这三件事；
/// DNS 解析结果的展示、hosts 与 SNI 修复都不在这里，避免一次网卡刷新牵动整页。
/// </para>
/// <para>
/// 改系统网络设置的互斥语义由共享闸 NetworkWriteGate 提供：DNS、跃点、hosts 与 SNI
/// 共用同一把闸，两处同时改会互相覆盖，界面上还会留下互相矛盾的结论。
/// </para>
/// </summary>
public sealed partial class AdapterToolsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly INetworkToolsServices _network;
    private readonly IUiServices _ui;

    /// <summary>跨视图模型共享的网络写入闸：与 DNS、hosts、SNI 分块视图模型共用同一实例。</summary>
    private readonly NetworkWriteGate _gate;

    /// <summary>上网网卡偏好：托盘菜单与这里共用同一份设置。</summary>
    private readonly AdapterSwitcher _adapterSwitcher;

    /// <summary>切换上网网卡（保存偏好 + 同步系统跃点）：与托盘右键菜单走同一个服务。</summary>
    private readonly AdapterSwitchService _switchService;

    /// <summary>系统首选网卡按钮的入口；下拉框切换网卡走 AdapterSwitchService。</summary>
    private readonly AdapterPriorityLauncher _priorityLauncher;

    /// <summary>当前解析到的上网网卡；null 表示未解析到（指定网卡不在线时也不回退到其他网卡）。</summary>
    private AdapterInfo? _adapter;

    private string _adapterText = "正在解析活动网卡…";
    private string _adapterPriorityStatus = "尚未设置系统首选网卡：系统按默认跃点自动选路。";

    public AdapterToolsViewModel(INetworkToolsServices network, ICoreServices core, IUiServices ui, NetworkWriteGate gate)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));

        _adapterSwitcher = new AdapterSwitcher(core, network, ui);
        _switchService = new AdapterSwitchService(core, network, ui, gate);
        _priorityLauncher = new AdapterPriorityLauncher(network, core);

        // 命令改由 [RelayCommand] 源生成器生成，不再在构造函数里手工实例化。
        // 「设为系统首选网卡」「恢复系统自动跃点」执行的是带确认对话框的流程，
        // 而生成器要求命令名与执行方法同名，会与现有不带确认的公共方法冲突，
        // 因此这两个命令保留手工实例化：执行期自锁与异常记日志仍按原样保证。
        SetSystemPreferredCommand = new AsyncRelayCommand(
            () => ExecuteLoggedAsync(SetSystemPreferredWithConfirmAsync, LogCommandError("设置系统首选网卡")),
            () => _adapter.HasValue);

        RestoreAdapterPriorityCommand = new AsyncRelayCommand(
            () => ExecuteLoggedAsync(RestoreAdapterPriorityWithConfirmAsync, LogCommandError("恢复系统自动跃点")),
            () => _priorityLauncher.HasSnapshot);
    }

    /// <summary>把当前网卡设为系统首选（含确认）。</summary>
    public IAsyncRelayCommand SetSystemPreferredCommand { get; }

    /// <summary>恢复系统自动跃点（含确认）。</summary>
    public IAsyncRelayCommand RestoreAdapterPriorityCommand { get; }

    /// <summary>可选的上网网卡（首项固定为「自动选择」）。</summary>
    public ObservableCollection<AdapterChoice> AdapterOptions { get; } = new();

    /// <summary>当前偏好的网卡名称，空字符串表示自动选择。</summary>
    public string PreferredAdapterName => _adapterSwitcher.PreferredName;

    /// <summary>「当前网卡」的展示文案（解析失败时写明原因）。</summary>
    public string AdapterText
    {
        get => _adapterText;
        private set => SetProperty(ref _adapterText, value);
    }

    /// <summary>系统首选网卡操作的状态说明（与 DNS 的状态分开，避免两块功能互相覆盖提示）。</summary>
    public string AdapterPriorityStatus
    {
        get => _adapterPriorityStatus;
        private set => SetProperty(ref _adapterPriorityStatus, value);
    }

    /// <summary>
    /// 是否存在可恢复的跃点快照（「恢复」按钮可用性）。
    /// <para>
    /// 刻意直接在 getter 里读服务：快照是磁盘文件，界面缓存可能与实际状态不一致，
    /// 每次读取文件系统再判断最便宜也最不会骗人。
    /// </para>
    /// </summary>
    public bool CanRestoreAdapterPriority => _network.AdapterPriority.HasSnapshot;

    /// <summary>
    /// 当前解析到的上网网卡。null 表示未解析到，此时不允许改任何系统网络设置。
    /// <para>
    /// 对外只读：DNS 分块视图模型通过它判断「能否测量 / 能否改为自动获取」，
    /// 不再各自持有另一份网卡缓存。
    /// </para>
    /// </summary>
    public AdapterInfo? CurrentAdapter => _adapter;

    /// <summary>
    /// 本块命令可用性或其他分块依赖的状态发生了变化。
    /// <para>
    /// 网卡解析结果同时决定 DNS 分块的按钮状态（例如「测试全部」「改为自动获取」），
    /// 但本块不引用 DNS 分块：只发这一个事件，由根组合器转发出去，保持两块互不依赖。
    /// </para>
    /// </summary>
    public event EventHandler? NetworkCommandsCanExecuteChanged;

    /// <summary>
    /// 初始化：枚举上网网卡、按偏好解析当前网卡。
    /// <para>只做网卡这一块；hosts 与 SNI 的读取由各自分块视图模型负责，不在这里连带查询。</para>
    /// </summary>
    public async Task InitializeAsync()
    {
        try
        {
            RefreshAdapterOptions();
            await RefreshAdapterAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"初始化网络工具页失败：{ex.Message}", "网络工具");
            AdapterText = "网卡解析失败";
        }
    }

    /// <summary>重新枚举网卡并刷新下拉项；偏好网卡不在线时也保留它，避免界面莫名跳回「自动」。</summary>
    public void RefreshAdapterOptions()
    {
        AdapterOptions.Clear();
        AdapterOptions.Add(new AdapterChoice(null, "自动选择（按默认路由）"));

        IReadOnlyList<AdapterInfo> adapters = _adapterSwitcher.ListAdapters();
        foreach (AdapterInfo adapter in adapters)
        {
            AdapterOptions.Add(new AdapterChoice(adapter.Name, adapter.Display));
        }

        string preferred = _adapterSwitcher.PreferredName;
        bool preferredPresent = adapters.Any(a => string.Equals(a.Name, preferred, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(preferred) && !preferredPresent)
        {
            AdapterOptions.Add(new AdapterChoice(preferred, $"{preferred}（未连接）"));
        }

        OnPropertyChanged(nameof(PreferredAdapterName));
    }

    /// <summary>
    /// 切换上网网卡：与托盘右键菜单走同一个服务——保存偏好后同步系统跃点
    /// （指定网卡时设为系统首选、选「自动选择」时恢复跃点快照），再按新网卡刷新当前网卡。
    /// </summary>
    public async Task SelectAdapterAsync(string? name)
    {
        AdapterSwitchResult result = await _switchService.SwitchAsync(name);

        // 成功与失败都写到「系统首选网卡」状态里，与托盘弹窗用的是同一句结论
        AdapterPriorityStatus = result.Message;
        OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
        RaiseNetworkCommandsCanExecute();

        if (!result.Busy)
        {
            await RefreshAdapterAsync();
        }
    }

    /// <summary>
    /// 按当前偏好解析网卡并刷新「当前网卡」。
    /// <para>
    /// 只更新本块的 AdapterText 与 CurrentAdapter，不再连带读 DNS；
    /// DNS 文案与「能否测量」由 DNS 分块视图模型自己在根协调时刷新。
    /// </para>
    /// </summary>
    public async Task RefreshAdapterAsync()
    {
        _adapter = await _adapterSwitcher.ResolveAsync();
        if (_adapter is null)
        {
            // 指定网卡不在线时不回退：宁可提示不可用，也不把 DNS 改到别的网卡上
            AdapterText = AdapterUnavailableText();
        }
        else
        {
            AdapterText = _adapter.Value.Display;
        }

        OnPropertiesChanged(nameof(CurrentAdapter));

        // 按钮绑定的是 Command 而不是 IsEnabled：只发属性变更不会让 WinUI 重估 CanExecute，
        // 必须显式通知，否则解析到网卡后按钮仍停在首次绑定时的「不可用」。
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>
    /// 取这次操作该用的网卡：只认「上网网卡」里选中的那张。
    /// <para>
    /// 缓存里的网卡可能已经拔掉/改名，这时重新解析一次；仍拿不到就返回 null，
    /// 由调用方提示不可用——绝不换成另一张网卡继续操作。
    /// </para>
    /// </summary>
    public async Task<AdapterInfo?> EnsureAdapterAsync()
    {
        if (_adapter is { } cached && IsAdapterOnline(cached))
        {
            return cached;
        }

        await RefreshAdapterAsync();
        return _adapter;
    }

    /// <summary>网卡是否仍然在线可用（判断按名称，索引会随插拔变化）。</summary>
    private bool IsAdapterOnline(AdapterInfo adapter)
        => _adapterSwitcher.ListAdapters()
            .Any(item => string.Equals(item.Name, adapter.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 指定网卡不可用时给用户看的说明。
    /// <para>
    /// 对 DNS 分块视图模型开放：DNS 的「测试全部 / 应用推荐 / 改为自动获取」拿不到网卡时
    /// 要显示同一句话，避免两处各写一份、措辞逐渐分叉。
    /// </para>
    /// </summary>
    public string AdapterUnavailableText()
    {
        string preferred = _adapterSwitcher.PreferredName;
        return preferred.Length > 0
            ? $"指定的上网网卡「{preferred}」不存在或未连接，请在上方「上网网卡」里重新选择；DNS 测试与修改都不会改用其他网卡。"
            : "未解析到上网网卡，无法测试或修改 DNS。";
    }

    /// <summary>
    /// 把当前上网网卡设为系统首选：该网卡 IPv4 接口跃点改为 10、默认路由跃点改为 0，
    /// 其余网卡的接口跃点与其默认路由跃点都改为 9000。
    /// <para>
    /// 只改接口跃点是不够的：这台机器的默认路由带着显式跃点（WLAN 0、以太网 2 25），
    /// 路由选择按路由自身跃点走，所以必须连默认路由一起改，选路才会真的翻到首选网卡。
    /// </para>
    /// <para>
    /// 应用清单为 requireAdministrator，进程始终以管理员身份运行，直接修改即可。
    /// </para>
    /// </summary>
    /// <remarks>不带确认对话框的程序化入口：命令 <see cref="SetSystemPreferredCommand"/> 在确认后才调用这里。</remarks>
    public Task SetSystemPreferredAsync()
        => _gate.RunAsync(SetSystemPreferredCoreAsync, message => AdapterPriorityStatus = message);

    private async Task SetSystemPreferredCoreAsync()
    {
        // 以界面展示的「当前网卡」为准：偏好网卡可能未连接，解析不出就不能改
        if (!_adapter.HasValue)
        {
            AdapterPriorityStatus = "尚未解析到正在使用的网卡，无法设为系统首选。";
            return;
        }

        AdapterInfo adapter = _adapter.Value;

        AdapterPriorityStatus = "正在设置系统首选网卡…";

        AdapterPriorityRunResult result = await _priorityLauncher.ApplyAsync(adapter.Name, adapter.Display);
        AdapterPriorityStatus = result.Message;
        OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>按应用前快照恢复原跃点；没有快照时说明原因而不是静默返回。</summary>
    /// <remarks>不带确认对话框的程序化入口：命令 <see cref="RestoreAdapterPriorityCommand"/> 在确认后才调用这里。</remarks>
    public Task RestoreAdapterPriorityAsync()
        => _gate.RunAsync(RestoreAdapterPriorityCoreAsync, message => AdapterPriorityStatus = message);

    private async Task RestoreAdapterPriorityCoreAsync()
    {
        if (!_priorityLauncher.HasSnapshot)
        {
            AdapterPriorityStatus = "没有可恢复的跃点记录（接口跃点与默认路由跃点），系统当前按默认跃点选路。";
            OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
            RaiseNetworkCommandsCanExecute();
            return;
        }

        AdapterPriorityStatus = "正在恢复系统自动跃点…";

        AdapterPriorityRunResult result = await _priorityLauncher.RestoreAsync();
        AdapterPriorityStatus = result.Message;
        OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>
    /// 命令可用性变了要主动通知：否则测完 DNS 或设置跃点后按钮仍不可点。
    /// <para>
    /// 这里只重估本块的两个命令，再通过 NetworkCommandsCanExecuteChanged 让根组合器
    /// 去通知 DNS 分块的「测试全部 / 应用推荐 / 连通性测试」按钮。
    /// </para>
    /// </summary>
    private void RaiseNetworkCommandsCanExecute()
    {
        SetSystemPreferredCommand.NotifyCanExecuteChanged();
        RestoreAdapterPriorityCommand.NotifyCanExecuteChanged();
        NetworkCommandsCanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    private Action<Exception> LogCommandError(string operation)
        => ex => _core.Log.Error($"{operation}时出错：{ex}", "网络");

    /// <summary>手工命令的执行包装：把异常记进日志，避免 async void 把异常抛到界面线程。</summary>
    private async Task ExecuteLoggedAsync(Func<Task> action, Action<Exception> onError)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            onError(ex);
        }
    }

    private async Task SetSystemPreferredWithConfirmAsync()
    {
        bool confirmed = await _ui.Dialog.ConfirmAsync(
            "设为系统首选网卡",
            "将修改系统 IPv4 接口跃点：选定的上网网卡改为 10，其余已连接网卡改为 9000，"
            + "让系统优先从这张网卡上网。\n\n"
            + "这会改变系统选路（可能影响其它网卡上的网络），但不会禁用任何网卡。\n"
            + "之后可随时点「恢复系统自动跃点」还原。",
            "确定");

        if (!confirmed)
        {
            return;
        }

        await UiOperationScope.RunWithBusyAsync(_ui.Busy, SetSystemPreferredAsync);
    }

    private async Task RestoreAdapterPriorityWithConfirmAsync()
    {
        bool confirmed = await _ui.Dialog.ConfirmAsync(
            "恢复系统自动跃点",
            "将按上次应用前保存的快照，把各网卡的 IPv4 接口跃点恢复成原值，系统重新按默认跃点自动选路。\n\n"
            + "是否继续？",
            "确定");

        if (!confirmed)
        {
            return;
        }

        await UiOperationScope.RunWithBusyAsync(_ui.Busy, RestoreAdapterPriorityAsync);
    }

}
