using AutoLoginNet.Network;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 「当前上网网卡」的选择与解析，网络工具页与托盘右键菜单共用。
/// <para>
/// 只保存网卡<b>名称</b>（不保存索引）：网卡重新插拔或驱动重装后索引会变，名称通常不变。
/// </para>
/// <para>
/// 指定了网卡就<b>只认这张网卡</b>：它不存在或没连接时解析结果为 <c>null</c>，界面直接提示不可用，
/// 绝不悄悄换成路由表选出的另一张——否则「测 A 网卡的 DNS、改 A 网卡的 DNS」会落到 B 网卡上。
/// 只有用户明确选择「自动选择」时，才按默认路由解析。
/// </para>
/// </summary>
public sealed class AdapterSwitcher
{
    private readonly ICoreServices _core;
    private readonly INetworkToolsServices _network;
    private readonly IUiServices _ui;

    public AdapterSwitcher(ICoreServices core, INetworkToolsServices network, IUiServices ui)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
    }

    /// <summary>手动指定的网卡名称；空字符串表示自动（按路由表选择）。</summary>
    public string PreferredName => _ui.UiSettings.Current.NetworkAdapterName ?? string.Empty;

    /// <summary>当前可选的候选网卡（已连接、有 IPv4 地址）。</summary>
    public IReadOnlyList<AdapterInfo> ListAdapters() => _network.AdapterResolver.ListAdapters();

    /// <summary>保存选择；<paramref name="name"/> 为 null 或空表示改回自动选择。</summary>
    public void Select(string? name)
    {
        string normalized = (name ?? string.Empty).Trim();
        if (string.Equals(normalized, PreferredName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ui.UiSettings.Current.NetworkAdapterName = normalized;
        _ui.UiSettings.Save();
        _core.Log.Info(
            normalized.Length == 0 ? "上网网卡改为自动选择" : $"上网网卡改为「{normalized}」",
            "网络");
    }

    /// <summary>
    /// 解析当前上网网卡：指定了网卡就只返回那张卡（不在线时为 <c>null</c>），
    /// 只有「自动选择」才回退到路由表。
    /// </summary>
    public async Task<AdapterInfo?> ResolveAsync(CancellationToken cancellationToken = default)
    {
        string preferred = PreferredName;
        if (preferred.Length > 0)
        {
            foreach (AdapterInfo adapter in ListAdapters())
            {
                if (string.Equals(adapter.Name, preferred, StringComparison.OrdinalIgnoreCase))
                {
                    return adapter;
                }
            }

            // 不回退：DNS 测试与修改都必须落在用户指定的那张网卡上
            _core.Log.Warn($"指定的上网网卡「{preferred}」不存在或未连接，已跳过（不会改用其他网卡）", "网络");
            return null;
        }

        return await _network.AdapterResolver
            .ResolveAsync(_core.Options.Auth.Host, cancellationToken)
            .ConfigureAwait(false);
    }
}
