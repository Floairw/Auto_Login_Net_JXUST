using System.Net;
using System.Net.Sockets;

namespace AutoLoginNet.Hosts;

/// <summary>一条 hosts 映射规则。</summary>
/// <param name="IpAddress">IP 地址（IPv4 或 IPv6）。</param>
/// <param name="HostName">域名。</param>
/// <param name="Comment">行尾注释，例如「官网」。</param>
public sealed record HostsEntry(string IpAddress, string HostName, string Comment = "")
{
    // 2026-11-29：生产代码零引用（仅单元测试使用），按要求注释保留，需要时取消注释即可。
    //     /// <summary>是否为 IPv6 地址。</summary>
    //     public bool IsIPv6 => IPAddress.TryParse(IpAddress, out var address)
    //         && address.AddressFamily == AddressFamily.InterNetworkV6;

    /// <summary>是否为合法的 IPv4 / IPv6 地址。</summary>
    public bool IsValidIp => IPAddress.TryParse(IpAddress, out _);

    /// <summary>
    /// 渲染为 hosts 文件中的一行。
    /// 对齐域名与注释列，便于人工查看——这些内容用户是会直接打开文件看的。
    /// </summary>
    public string ToLine(int hostNameColumnWidth)
    {
        string padded = HostName.PadRight(Math.Max(hostNameColumnWidth, HostName.Length));
        return string.IsNullOrWhiteSpace(Comment)
            ? $"{IpAddress} {padded}".TrimEnd()
            : $"{IpAddress} {padded} # {Comment}";
    }

    /// <summary>界面预览用的单行文本：域名 + 注释。</summary>
    public string DisplayText => string.IsNullOrWhiteSpace(Comment) ? HostName : $"{HostName}（{Comment}）";

    /// <summary>解析一行；非映射行（注释、空行）返回 null。</summary>
    public static HostsEntry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        string work = line.Trim();
        string comment = string.Empty;

        // 注释以 # 开始；但 IPv6 的 :: 不含 #，可安全按第一个 # 切分
        int hashIndex = work.IndexOf('#');
        if (hashIndex >= 0)
        {
            comment = work[(hashIndex + 1)..].Trim();
            work = work[..hashIndex].Trim();
        }

        if (work.Length == 0)
        {
            return null;
        }

        string[] parts = work.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        return new HostsEntry(parts[0], parts[1], comment);
    }
}

/// <summary>
/// hosts 文件的解析与「托管块」生成。
/// <para>
/// 设计要点：只维护带哨兵注释的托管区块，且可以有多块（校园网一块、游戏平台 SNI 修复一块）。
/// 优点有四——幂等（重复应用不会累积重复行）、可精确撤销（只删自己的块，绝不动用户手写的条目）、
/// 功能隔离（关闭一个功能不影响另一个）、用户可读（打开文件就能看到哪些是应用写入的）。
/// </para>
/// </summary>
public static class HostsFile
{
    // 2026-11-29：生产代码零引用（仅单元测试使用），按要求注释保留，需要时取消注释即可。
    //     /// <summary>校园网托管块起始标记（保留旧名，等价于 <see cref="HostsBlocks.CampusBeginMarker"/>）。</summary>
    //     public const string BeginMarker = HostsBlocks.CampusBeginMarker;
    //
    //     /// <summary>校园网托管块结束标记（等价于 <see cref="HostsBlocks.CampusEndMarker"/>）。</summary>
    //     public const string EndMarker = HostsBlocks.CampusEndMarker;

    /// <summary>从文件内容中解析出所有映射规则（含用户手写与托管块内的）。</summary>
    public static List<HostsEntry> ParseEntries(string content)
    {
        var entries = new List<HostsEntry>();
        if (string.IsNullOrEmpty(content))
        {
            return entries;
        }

        foreach (string line in content.Split('\n'))
        {
            HostsEntry? entry = HostsEntry.Parse(line);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>文件是否已包含指定托管块。</summary>
    public static bool ContainsBlock(string content, HostsBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);

        return !string.IsNullOrEmpty(content)
            && content.Contains(block.BeginMarker, StringComparison.Ordinal);
    }

    /// <summary>
    /// 统计用户<b>手写</b>条目里已经存在的同名映射数量（不含任何托管块内部）。
    /// 用途：若用户此前手工维护过这些域名，启用功能后不会产生任何变化，
    /// 界面需要据此提示，避免用户误以为开关失效。
    /// </summary>
    public static int CountExistingMappings(string content, IReadOnlyList<HostsEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        HashSet<string> existing = ParseUserEntries(content)
            .Select(e => e.HostName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return entries.Count(e => existing.Contains(e.HostName));
    }

    /// <summary>解析用户手写条目（跳过全部托管块内部）。</summary>
    public static List<HostsEntry> ParseUserEntries(string content)
    {
        var entries = new List<HostsEntry>();
        if (string.IsNullOrEmpty(content))
        {
            return entries;
        }

        bool insideBlock = false;
        foreach (string line in content.Split('\n'))
        {
            string trimmed = line.Trim();

            if (HostsBlocks.IsBeginMarker(trimmed))
            {
                insideBlock = true;
                continue;
            }

            if (insideBlock)
            {
                if (HostsBlocks.IsEndMarker(trimmed))
                {
                    insideBlock = false;
                }

                continue;
            }

            HostsEntry? entry = HostsEntry.Parse(trimmed);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>取出指定托管块内的映射规则。</summary>
    public static List<HostsEntry> ExtractBlockEntries(string content, HostsBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);

        var entries = new List<HostsEntry>();
        if (string.IsNullOrEmpty(content))
        {
            return entries;
        }

        bool insideBlock = false;
        foreach (string line in content.Split('\n'))
        {
            string trimmed = line.Trim();

            if (!insideBlock && trimmed == block.BeginMarker)
            {
                insideBlock = true;
                continue;
            }

            if (insideBlock && trimmed == block.EndMarker)
            {
                break;
            }

            if (insideBlock)
            {
                HostsEntry? entry = HostsEntry.Parse(trimmed);
                if (entry is not null)
                {
                    entries.Add(entry);
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// 尝试生成应用后的完整文件内容：移除指定块的旧内容，再追加新的托管块。
    /// 其它托管块与用户原有内容（包括结尾换行风格）尽量保持原样。
    /// <para>
    /// 同名托管块未闭合（起始标记在、结束标记缺失，通常是写入被外部截断）时返回 false：
    /// 此时块的边界不可信，照常追加会形成两个起始标记、一个结束标记，
    /// 后续移除会连带丢掉结束标记之后的用户手写条目。
    /// </para>
    /// </summary>
    /// <param name="originalContent">原文件内容。</param>
    /// <param name="block">要写入的托管块。</param>
    /// <param name="entries">要写入的映射规则。</param>
    /// <param name="updated">写入后的内容；返回 false 时等于原内容。</param>
    public static bool TryApplyBlock(
        string originalContent,
        HostsBlock block,
        IReadOnlyList<HostsEntry> entries,
        out string updated)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(entries);

        string newline = DetectNewline(originalContent);
        if (!TryRemoveBlock(originalContent, block, out string withoutBlock, newline))
        {
            // 未闭合：不猜边界，原样返回并让调用方报错
            updated = originalContent;
            return false;
        }

        var builder = new System.Text.StringBuilder(withoutBlock);

        // 保证托管块之前有且仅有一个换行
        if (builder.Length > 0 && !withoutBlock.EndsWith(newline, StringComparison.Ordinal))
        {
            builder.Append(newline);
        }

        builder.Append(block.BeginMarker).Append(newline);

        int width = entries.Count == 0 ? 0 : entries.Max(e => e.HostName.Length);
        foreach (HostsEntry entry in entries)
        {
            builder.Append(entry.ToLine(width)).Append(newline);
        }

        builder.Append(block.EndMarker).Append(newline);

        updated = builder.ToString();
        return true;
    }

    /// <summary>生成应用后的完整文件内容；同名托管块未闭合时返回原内容（不做任何改动）。</summary>
    public static string ApplyBlock(string originalContent, HostsBlock block, IReadOnlyList<HostsEntry> entries)
    {
        TryApplyBlock(originalContent, block, entries, out string updated);
        return updated;
    }

    // 2026-11-29：生产代码零引用（仅单元测试使用），按要求注释保留，需要时取消注释即可。
    //     /// <summary>生成校园网托管块的完整文件内容（保留旧入口）。</summary>
    //     public static string ApplyManagedBlock(string originalContent, IReadOnlyList<HostsEntry> entries)
    //         => ApplyBlock(originalContent, HostsBlocks.Campus, entries);

    /// <summary>
    /// 尝试移除指定托管块。
    /// <para>
    /// 起始标记存在但结束标记缺失时（写入被外部截断、断电半写），块的边界不可信：
    /// 此时拒绝删除并返回 false，否则会把块后面的用户手写条目一起丢掉。
    /// </para>
    /// </summary>
    /// <param name="content">原文件内容。</param>
    /// <param name="block">要移除的托管块。</param>
    /// <param name="updated">移除后的内容；返回 false 时等于原内容。</param>
    /// <param name="newline">输出使用的换行符。</param>
    public static bool TryRemoveBlock(string content, HostsBlock block, out string updated, string newline = "\r\n")
    {
        ArgumentNullException.ThrowIfNull(block);

        if (string.IsNullOrEmpty(content))
        {
            updated = string.Empty;
            return true;
        }

        var kept = new List<string>();
        bool insideBlock = false;
        bool foundBegin = false;

        foreach (string line in content.Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');

            if (!insideBlock && trimmed.Trim() == block.BeginMarker)
            {
                insideBlock = true;
                foundBegin = true;
                continue;
            }

            if (insideBlock)
            {
                if (trimmed.Trim() == block.EndMarker)
                {
                    insideBlock = false;
                }

                continue;
            }

            kept.Add(trimmed);
        }

        if (foundBegin && insideBlock)
        {
            // 未闭合：不猜边界，原样返回并让调用方报错
            updated = content;
            return false;
        }

        while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1]))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        updated = kept.Count == 0 ? string.Empty : string.Join(newline, kept) + newline;
        return true;
    }

    /// <summary>移除指定托管块，返回剩余内容；块未闭合时原样返回（不改动任何行）。</summary>
    public static string RemoveBlock(string content, HostsBlock block, string newline = "\r\n")
    {
        TryRemoveBlock(content, block, out string updated, newline);
        return updated;
    }

    // 2026-11-29：生产代码零引用（仅单元测试使用），按要求注释保留，需要时取消注释即可。
    //     /// <summary>移除校园网托管块（保留旧入口）。</summary>
    //     public static string RemoveManagedBlock(string content, string newline = "\r\n")
    //         => RemoveBlock(content, HostsBlocks.Campus, newline);

    /// <summary>探测文件使用的换行风格，默认 CRLF（Windows hosts 文件的常规写法）。</summary>
    public static string DetectNewline(string content)
        => string.IsNullOrEmpty(content) || content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
