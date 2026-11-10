using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Hosts;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.App.ViewModels;

/// <summary>
/// 网络工具页的「游戏平台 SNI 修复」部分：三个分组开关、hosts 接管状态与分片代理状态。
/// <para>
/// 拆成独立文件而不是继续堆在主视图模型里：DNS、测速、诊断、hosts 已经各占一段，
/// 这块功能自带服务（SniFixService）与提权子命令，单独放更好读也更好改。
/// </para>
/// </summary>
public sealed partial class NetworkToolsViewModel
{
    private string _sniFixStatus = "正在读取 SNI 修复状态…";
    private HostsState _sniFixHostsState = HostsState.Unknown;

    /// <summary>配置是否允许使用该功能（关闭时整块卡片隐藏）。</summary>
    public bool SniFixFeatureEnabled => _services.SniFix.FeatureEnabled;

    /// <summary>本机监听地址（界面展示）。</summary>
    public string SniFixListenText => $"{SniFixTargets.ListenAddress}:{SniFixTargets.ListenPort}";

    /// <summary>UU（加速器 + 远程）开关状态：两组在界面上是一个开关。</summary>
    public bool SniFixUu
        => _services.SniFix.Settings.UuRemote || _services.SniFix.Settings.UuAccelerator;

    /// <summary>腾讯 HTTPDNS 分组的开关状态。</summary>
    public bool SniFixTencentHttpDns => _services.SniFix.Settings.TencentHttpDns;

    /// <summary>当前启用的分组要接管的域名（界面预览）。</summary>
    public IReadOnlyList<HostsEntry> SniFixEntries => _services.SniFix.BuildEntries(_services.SniFix.EnabledGroups);

    /// <summary>规则条数说明。</summary>
    public string SniFixEntryCountText => $"共 {SniFixEntries.Count} 条规则";

    /// <summary>hosts 是否已接管（开关的初始位置参考）。</summary>
    public bool SniFixIsOn => _sniFixHostsState == HostsState.Applied && _services.SniFix.EnabledGroups.Count > 0;

    /// <summary>hosts 接管状态说明。</summary>
    public string SniFixStateText
    {
        get
        {
            if (_services.SniFix.EnabledGroups.Count == 0)
            {
                return "未接管";
            }

            return _sniFixHostsState switch
            {
                HostsState.Applied => "已接管域名",
                HostsState.Outdated => "规则已变更，需要重新接管",
                HostsState.Unknown => "无法读取 hosts 文件",
                _ => "待接管",
            };
        }
    }

    /// <summary>状态说明文本。</summary>
    public string SniFixStatus
    {
        get => _sniFixStatus;
        private set => SetProperty(ref _sniFixStatus, value);
    }

    /// <summary>读取 hosts 托管块与代理状态。</summary>
    public async Task RefreshSniFixAsync()
    {
        if (!SniFixFeatureEnabled)
        {
            return;
        }

        IReadOnlyList<HostsEntry> entries = SniFixEntries;
        HostsStatusInfo info = await _services.HostsFile.GetBlockStatusInfoAsync(HostsBlocks.SniFix, entries);

        _sniFixHostsState = info.State;

        OnPropertiesChanged(
            nameof(SniFixIsOn),
            nameof(SniFixStateText),
            nameof(SniFixEntries),
            nameof(SniFixEntryCountText));

        SniFixStatus = BuildSniFixStatus(info, entries.Count);
    }

    /// <summary>
    /// 开关某个分组：先改设置，再按新分组让代理重启，最后重写 hosts 托管块。
    /// <para>
    /// 顺序不能反：hosts 指向本机后，域名只会连到代理；代理没起来时接管反而是断网。
    /// 因此代理启动失败时不再写 hosts，并把失败原因显示在界面上。
    /// </para>
    /// </summary>
    public async Task SetSniFixGroupAsync(SniFixGroup group, bool enabled)
    {
        if (!SniFixFeatureEnabled)
        {
            return;
        }

        SniFixSettings settings = _services.SniFix.Settings;
        switch (group)
        {
            // UU 加速器与 UU 远程共用界面上同一个开关，改哪个都同时改两个标志
            case SniFixGroup.UuRemote:
            case SniFixGroup.UuAccelerator:
                settings.UuRemote = enabled;
                settings.UuAccelerator = enabled;
                break;
            case SniFixGroup.TencentHttpDns:
                settings.TencentHttpDns = enabled;
                break;
            default:
                return;
        }

        await CommitSniFixSettingsAsync();
    }

    /// <summary>UU 合并开关（加速器 + 远程一起开关）。</summary>
    public async Task SetSniFixUuAsync(bool enabled)
    {
        if (!SniFixFeatureEnabled)
        {
            return;
        }

        SniFixSettings settings = _services.SniFix.Settings;
        settings.UuRemote = enabled;
        settings.UuAccelerator = enabled;
        await CommitSniFixSettingsAsync();
    }

    /// <summary>设置改完之后：按新分组重启代理并重写 hosts 托管块。</summary>
    private async Task CommitSniFixSettingsAsync()
    {
        _services.UiSettings.Save();
        OnPropertiesChanged(
            nameof(SniFixUu),
            nameof(SniFixTencentHttpDns),
            nameof(SniFixEntries),
            nameof(SniFixEntryCountText));

        IReadOnlyList<SniFixGroup> groups = _services.SniFix.EnabledGroups;
        string? proxyError = null;

        try
        {
            if (groups.Count == 0)
            {
                await _services.SniFix.StopAsync();
            }
            else
            {
                await _services.SniFix.EnsureProxyAsync(groups);
            }
        }
        catch (Exception ex)
        {
            proxyError = $"分片代理启动失败：{ex.Message}";
            _services.Log.Error(proxyError, "SNI修复");
        }

        if (proxyError is not null)
        {
            await RefreshSniFixAsync();
            SniFixStatus = $"{proxyError}；为避免断网，hosts 未改动。";
            return;
        }

        HostsApplyResult result = await ApplySniFixHostsAsync(groups);
        await RefreshSniFixAsync();
        if (!result.Success)
        {
            SniFixStatus = result.Message;
        }
    }

    /// <summary>写入（或移除）SNI 修复托管块：已提权直接写，否则走提权子命令 + 结果文件。</summary>
    private async Task<HostsApplyResult> ApplySniFixHostsAsync(IReadOnlyList<SniFixGroup> groups)
    {
        IReadOnlyList<HostsEntry> entries = _services.SniFix.BuildEntries(groups);

        if (ShellHelper.IsElevated())
        {
            return groups.Count == 0
                ? await _services.HostsFile.RemoveBlockAsync(HostsBlocks.SniFix)
                : await _services.HostsFile.ApplyBlockAsync(HostsBlocks.SniFix, entries);
        }

        string resultPath = HostsResultFile.CreatePath();

        var arguments = new List<string>
        {
            ElevatedCommands.SniFixHostsAction,
            groups.Count == 0 ? "restore" : "apply",
        };

        // 空分组只做移除，不传 --sni-groups：空字符串参数在命令行往返中容易丢，没必要冒这个险
        if (groups.Count > 0)
        {
            arguments.Add(ElevatedCommands.SniFixGroupsOption);
            arguments.Add(SniFixTargets.FormatGroups(groups));
        }

        arguments.Add(HostsResultFile.ResultPathArgument);
        arguments.Add(resultPath);

        SniFixStatus = ElevationPendingText;

        HostsOperationResult? result = await RunElevatedAsync(
            arguments.ToArray(),
            resultPath,
            HostsOperationResult.ReadFrom);

        return result is null
            ? HostsApplyResult.Failure("提权被取消，或已授权但未收到执行结果；请点击「刷新状态」确认。")
            : new HostsApplyResult(
                result.Success,
                groups.Count == 0 ? HostsState.NotApplied : HostsState.Applied,
                result.Message,
                result.BackupPath);
    }

    private string BuildSniFixStatus(HostsStatusInfo info, int entryCount)
    {
        if (entryCount == 0)
        {
            // 分组全关时托管块本该被移除；还留着就是残留，不清掉会让这些域名一直指向本机
            return info.State == HostsState.Outdated
                ? "hosts 里还残留着上一轮的分组规则，会让相关域名继续指向本机代理；请点击下方「修改 hosts 文件」移除。"
                : "未接管任何域名。建议先启动目标客户端，再开启任一分组：开启后这些域名会被指向本机分片代理，接管期间才启动的客户端可能连不上服务器。";
        }

        bool running = _services.SniFix.IsRunning;
        string proxyText = running
            ? $"分片代理正在 {SniFixListenText} 监听"
            : "分片代理未运行，请关闭后再开启任一分组";

        return info.State switch
        {
            HostsState.Applied => BuildAppliedStatus(entryCount, proxyText),
            HostsState.Outdated => "hosts 托管块内容与当前规则不一致，请重新开关任一分组。",
            HostsState.Unknown => "无法读取 hosts 文件，请检查权限或文件是否存在。",
            _ => "hosts 中尚未写入托管块（这类加速工具常会互相覆盖 hosts，例如 Steamcommunity_302），请点击下方「修改 hosts 文件」重新写入。",
        };
    }

    /// <summary>
    /// 已接管时的状态说明：TLS 分片与协议伪装分开报数，便于判断卡在哪一层。
    /// 两层解决的是不同层面的封锁，任一层失效都会让客户端出现不同症状。
    /// </summary>
    private string BuildAppliedStatus(int entryCount, string proxyText)
    {
        string tls = $"TLS 层：接受 {_services.SniFix.AcceptedConnections} 次，分片 {_services.SniFix.FragmentedConnections} 次"
            + (_services.SniFix.FailedConnections > 0 ? $"，失败 {_services.SniFix.FailedConnections} 次" : string.Empty)
            + "。";

        string disguise;
        if (_services.SniFix.IsDisguiseRunning)
        {
            disguise = $"协议伪装层：拆分 {_services.SniFix.DisguisedTcpConnections} 个私有协议连接，"
                + $"UDP 探测 {_services.SniFix.DisguisedUdpProbes} 个、回包 {_services.SniFix.DisguisedUdpReplies} 个。";
        }
        else if (!string.IsNullOrEmpty(_services.SniFix.DisguiseError))
        {
            disguise = "协议伪装层不可用（登录仍可正常，云联机等依赖私有协议的功能会受限）："
                + _services.SniFix.DisguiseError;
        }
        else
        {
            disguise = "协议伪装层未运行。";
        }

        return $"已接管 {entryCount} 个域名，{proxyText}。{tls}{disguise}"
            + "正确顺序是先在客户端里启动、再开启接管：接管之后再启动的客户端，它启动阶段走的非 TLS 私有协议会被本机代理打断。";
    }
}
