using AutoLoginNet.Network;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace AutoLoginNet.Windows;

/// <summary>
/// netsh 输出解析：接口表、IPv4 默认路由表与 DNS 配置。
/// <para>
/// 全部是纯函数、不依赖 IO，输出编码由调用方决定。表头与状态列在中文/英文系统上不同，
/// 因此除「行首列布局」与「已连接状态词」外，不依赖任何本地化文本。
/// </para>
/// </summary>
internal static partial class NetshOutputParser
{
    /// <summary>
    /// IPv4 默认路由的前缀。只有它代表「从这张网卡出去上网」；
    /// 同网段、组播、回环等其它前缀都是内部路由，不在本功能职责内。
    /// </summary>
    internal const string DefaultRoutePrefix = "0.0.0.0/0";

    /// <summary>
    /// 解析 <c>netsh interface ipv4|ipv6 show interfaces</c> 的表格。
    /// <para>
    /// 输出是「本地化表头 + 全虚线分隔行 + 数据行」，中文系统形如：
    /// <code>
    /// Idx Met MTU 状态 名称
    /// --- ---------- ---------- ------------ ---------------------------
    ///   9          35        1500  connected     WLAN
    ///  60          25        1500  connected     以太网 2
    /// </code>
    /// 表头行以字母开头、分隔行以 '-' 开头，都不会被「行首数字」规则匹配到；
    /// 名称列可能含空格和括号，所以只按前四列定位，其余整段都是名称。
    /// Idx 也要解析出来：默认路由只带接口索引，必须靠它映射到接口名称。
    /// </para>
    /// </summary>
    internal static IReadOnlyList<NetshInterfaceRow> ParseInterfaceTable(string output)
    {
        var rows = new List<NetshInterfaceRow>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return rows;
        }

        foreach (string line in output.Split('\n'))
        {
            Match match = InterfaceRowRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            {
                continue;
            }

            if (!int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int metric))
            {
                continue;
            }

            string state = match.Groups[4].Value;
            string name = match.Groups[5].Value.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            rows.Add(new NetshInterfaceRow(name, metric, IsConnectedState(state), index));
        }

        return rows;
    }

    /// <summary>
    /// 解析 <c>netsh interface ipv4 show route</c> 的表格，只返回 IPv4 默认路由（0.0.0.0/0）。
    /// <para>
    /// 列布局固定为 Publish Type Met Prefix Idx Gateway/Interface Name，但 <c>Publish</c> 与 <c>Type</c>
    /// 两列是本地化文本：英文系统是 <c>No Manual</c>，中文系统是 <c>否 手动</c>（真机就是中文系统，
    /// 早期版本按英文 No/Yes/Age 匹配，导致中文系统一条路由都解析不出来，功能直接失败）。
    /// 因此这里不依赖 Publish/Type 的取值，改为「按空白切词 + 定位前缀列 0.0.0.0/0」，
    /// 前缀前一个词是 Met、后两个词是 Idx 与网关，列语义与语言无关。
    /// </para>
    /// <para>
    /// 网关不是 IPv4 地址的行（On-link，或网关列写接口名）无法用
    /// <c>netsh set route</c> 的「接口 + 下一跳」定位，直接跳过；其它前缀都是内部路由，不碰。
    /// </para>
    /// </summary>
    internal static IReadOnlyList<NetshRouteRow> ParseRouteTable(string output)
    {
        var rows = new List<NetshRouteRow>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return rows;
        }

        foreach (string line in output.Split('\n'))
        {
            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int prefixIndex = Array.FindIndex(
                tokens,
                token => string.Equals(token, DefaultRoutePrefix, StringComparison.Ordinal));

            // 前缀列前面必须有 Met，后面必须有 Idx 与网关；表头/虚线行里没有 0.0.0.0/0，天然被过滤。
            if (prefixIndex < 1 || prefixIndex + 2 >= tokens.Length)
            {
                continue;
            }

            // 只关心默认路由；其它前缀改了会破坏本机网络（这里已由 prefixIndex 定位保证）。
            if (!int.TryParse(tokens[prefixIndex - 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int metric))
            {
                continue;
            }

            if (!int.TryParse(tokens[prefixIndex + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            {
                continue;
            }

            // 网关列只取第一个词；形如「On-link」「在链路上」不是 IPv4 地址，无法用 set route 定位。
            string gateway = tokens[prefixIndex + 2];
            if (!IPAddress.TryParse(gateway, out IPAddress? address)
                || address.AddressFamily != AddressFamily.InterNetwork)
            {
                continue;
            }

            rows.Add(new NetshRouteRow(index, gateway, metric));
        }

        return rows;
    }

    /// <summary>
    /// 解析 netsh 的 DNS 配置输出：静态配置优先，其次为 DHCP 下发。
    /// <para>
    /// 必须同时处理两种小节，否则「手动改回自动获取」之后会把 DHCP 下发的地址
    /// 误读成「没有 DNS」。首地址与标题同行，其余为缩进续行。
    /// </para>
    /// </summary>
    internal static DnsPair? ParseDnsConfiguration(string output)
    {
        (List<string> addresses, bool isStatic) = ParseDnsSections(output);
        return addresses.Count == 0
            ? null
            : new DnsPair(addresses[0], addresses.Count > 1 ? addresses[1] : string.Empty, isStatic);
    }

    /// <summary>
    /// 解析 DNS 配置输出里的完整服务器列表（静态小节优先，其次 DHCP）。
    /// 写入前会清空全部静态配置，只记前两条会让第 3 条及以后在回滚时永久丢失。
    /// </summary>
    internal static IReadOnlyList<string> ParseDnsServerAddresses(string output)
        => ParseDnsSections(output).Addresses;

    /// <summary>取出 DNS 两个小节：静态有地址就用静态，否则用 DHCP；<c>IsStatic</c> 标明用的是哪一个。</summary>
    private static (List<string> Addresses, bool IsStatic) ParseDnsSections(string output)
    {
        List<string> staticAddresses = ExtractSection(output, IsStaticDnsHeader);
        if (staticAddresses.Count > 0)
        {
            return (staticAddresses, true);
        }

        List<string> dhcpAddresses = ExtractSection(output, IsDhcpDnsHeader);
        if (dhcpAddresses.Count > 0)
        {
            return (dhcpAddresses, false);
        }

        // 既有中英标题一条地址都没拿到时，交给结构化兜底再判一次：
        // 纯 None 的中英输出没有可确认的地址候选，兜底同样返回空，不会误判；
        // 非中英输出则可能只有别的本地化静态标题带地址，不能因为英文 DHCP 关键词偶然命中就提前放弃。
        if (string.IsNullOrWhiteSpace(output))
        {
            return (dhcpAddresses, false);
        }

        return TryParseByStructure(output, out List<string> fallbackAddresses, out bool fallbackIsStatic)
            ? (fallbackAddresses, fallbackIsStatic)
            : (new List<string>(), false);
    }

    /// <summary>
    /// 解析出的一行接口信息。IPv4 表给出 IPv4 跃点，IPv6 表给出 IPv6 跃点；
    /// 两张表共用同一套列布局，因此共用这个解析器。
    /// <paramref name="Index"/> 是 Idx 列，用来把默认路由的接口索引映射成名称。
    /// </summary>
    internal readonly record struct NetshInterfaceRow(string Name, int Metric, bool Connected, int Index);

    /// <summary>解析出的一行 IPv4 默认路由：接口索引 + 下一跳网关 + 路由自身跃点。</summary>
    internal readonly record struct NetshRouteRow(int Index, string Gateway, int Metric);

    /// <summary>
    /// 数据行：Idx、Met、MTU 三列数字 + 状态（单个词）+ 名称（可含空格）。
    /// 用「行首三列必须是数字」这一硬约束天然过滤掉表头与虚线分隔行。
    /// </summary>
    [GeneratedRegex(@"^\s*(\d+)\s+(\d+)\s+(\d+)\s+(\S+)\s+(.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex InterfaceRowRegex();

    /// <summary>从一个 DNS 小节标题行开始收集 IPv4 地址，遇到不含地址的行即结束。</summary>
    private static List<string> ExtractSection(string output, Func<string, bool> isHeader)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return new List<string>();
        }

        string[] lines = output.Split('\n');
        int headerIndex = Array.FindIndex(lines, line => isHeader(line));
        return headerIndex < 0
            ? new List<string>()
            : ExtractAddresses(lines, headerIndex);
    }

    /// <summary>从指定标题行开始收集 IPv4 地址（含标题同行与缩进续行），遇到不含地址的行即结束。</summary>
    private static List<string> ExtractAddresses(string[] lines, int headerIndex)
    {
        var addresses = new List<string>();
        for (int i = headerIndex; i < lines.Length; i++)
        {
            MatchCollection matches = IPv4Regex().Matches(lines[i]);
            if (matches.Count == 0)
            {
                break;
            }

            foreach (Match match in matches)
            {
                addresses.Add(match.Value);
            }
        }

        return addresses.Distinct().ToList();
    }

    /// <summary>
    /// 语言无关的 DNS 小节识别兜底；识别不唯一或结构不明确时返回 false，调用方按原有空结果处理。
    /// <para>
    /// 仅在既有中英标题解析没有拿到任何地址时调用。结构约束：标题行是「标签: 值」，标签含 <c>DNS</c> 字样，
    /// 值以 IPv4 地址或 <c>None</c> 类占位词开头。标签含 <c>DHCP</c> 归为自动获取小节，否则归为静态候选；
    /// 不含 DNS 或值结构不符的行（接口名、注册后缀等）忽略。只有占位词、没有 IPv4 的候选不产出地址；
    /// 同一类候选出现多条视为歧义并整体放弃，避免猜错。
    /// </para>
    /// </summary>
    private static bool TryParseByStructure(
        string output,
        out List<string> addresses,
        out bool isStatic)
    {
        addresses = new List<string>();
        isStatic = false;

        string[] lines = output.Split('\n');
        StructuralDnsHeader? staticCandidate = null;
        StructuralDnsHeader? dhcpCandidate = null;

        for (int i = 0; i < lines.Length; i++)
        {
            Match match = DnsHeaderRegex().Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            string label = match.Groups["label"].Value;
            if (!label.Contains("DNS", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string value = match.Groups["value"].Value.Trim();
            Match address = IPv4Regex().Match(value);
            bool hasAddress = address.Success && address.Index == 0;
            if (!hasAddress && !NoneLikePlaceholderRegex().IsMatch(value))
            {
                continue;
            }

            var candidate = new StructuralDnsHeader(i, hasAddress);
            bool isDhcpSection = label.Contains("DHCP", StringComparison.OrdinalIgnoreCase);
            if (isDhcpSection)
            {
                if (dhcpCandidate is not null)
                {
                    return false;
                }

                dhcpCandidate = candidate;
            }
            else
            {
                if (staticCandidate is not null)
                {
                    return false;
                }

                staticCandidate = candidate;
            }
        }

        // 静态小节有地址时优先静态（与既有语义一致）；否则看 DHCP 小节。
        if (staticCandidate is { HasAddress: true } staticHeader)
        {
            addresses = ExtractAddresses(lines, staticHeader.LineIndex);
            isStatic = true;
            return addresses.Count > 0;
        }

        if (dhcpCandidate is { HasAddress: true } dhcpHeader)
        {
            addresses = ExtractAddresses(lines, dhcpHeader.LineIndex);
            return addresses.Count > 0;
        }

        return false;
    }

    /// <summary>结构化兜底识别出的 DNS 小节标题：所在行号与标题同行是否带 IPv4 地址。</summary>
    private readonly record struct StructuralDnsHeader(int LineIndex, bool HasAddress);

    /// <summary>判断是否为「已静态配置的 DNS 服务器」小节标题。</summary>
    private static bool IsStaticDnsHeader(string line)
        => line.Contains("Statically Configured DNS Servers", StringComparison.OrdinalIgnoreCase)
            || line.Contains("静态配置的 DNS 服务器", StringComparison.Ordinal);

    /// <summary>判断是否为「通过 DHCP 配置的 DNS 服务器」小节标题。</summary>
    private static bool IsDhcpDnsHeader(string line)
        => (line.Contains("DNS", StringComparison.OrdinalIgnoreCase)
                && line.Contains("DHCP", StringComparison.OrdinalIgnoreCase))
            || line.Contains("通过 DHCP 配置的 DNS 服务器", StringComparison.Ordinal);

    /// <summary>
    /// 状态列判定：英文 connected / 中文 已连接 视为已连接，其余（disconnected、已断开…）视为断开。
    /// 断开的网卡不参与改跃点，所以只有「明确连上」才返回 true，宁可少改也不误改。
    /// </summary>
    private static bool IsConnectedState(string state)
        => state.Equals("connected", StringComparison.OrdinalIgnoreCase)
            || state.Equals("已连接", StringComparison.Ordinal);

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex IPv4Regex();

    /// <summary>结构化兜底的标题行：「标签: 值」，兼容全角冒号与冒号前空格。</summary>
    [GeneratedRegex(@"^\s*(?<label>[^:：]+?)\s*[:：](?<value>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex DnsHeaderRegex();

    /// <summary>None 类占位词：不含数字的单个字母词（允许末尾句点），如 None / Keine / Aucun / なし。</summary>
    [GeneratedRegex(@"^[\p{L}\p{M}]+\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex NoneLikePlaceholderRegex();
}
