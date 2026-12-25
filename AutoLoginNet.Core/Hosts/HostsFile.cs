using System.Net;

namespace AutoLoginNet.Hosts;

/// <summary>一条 hosts 映射规则。</summary>
/// <param name="IpAddress">IP 地址（IPv4 或 IPv6）。</param>
/// <param name="HostName">域名。</param>
/// <param name="Comment">行尾注释，例如「官网」。</param>
public sealed record HostsEntry(string IpAddress, string HostName, string Comment = "")
{
    /// <summary>域名里不允许出现的字符：空白会把一行拆成多个字段，注释符会让映射失效。</summary>
    private static readonly char[] ForbiddenInHostName = ['\r', '\n', '\t', ' ', '#'];

    /// <summary>注释里不允许出现的字符：只有换行会越出行边界。</summary>
    private static readonly char[] ForbiddenInComment = ['\r', '\n'];

    /// <summary>是否为合法的 IPv4 / IPv6 地址。</summary>
    public bool IsValidIp => IPAddress.TryParse(IpAddress, out _);

    /// <summary>
    /// 是否可以安全写进 hosts 文件：地址必须是合法 IP，域名不得含空白或注释符，注释不得含换行。
    /// <para>
    /// 写入的是系统 hosts 文件、进程以管理员身份运行，而条目来自配置文件：
    /// 未把关的换行会把一行拆成多行，等于让配置里的一个字符串向系统 hosts 注入任意规则。
    /// </para>
    /// </summary>
    public bool IsSafeToWrite
        => IsValidIp
            && !string.IsNullOrWhiteSpace(HostName)
            && HostName.AsSpan().IndexOfAny(ForbiddenInHostName) < 0
            && (Comment is null || Comment.AsSpan().IndexOfAny(ForbiddenInComment) < 0);

    /// <summary>
    /// 渲染为 hosts 文件中的一行。
    /// 对齐域名与注释列，便于人工查看——这些内容用户是会直接打开文件看的。
    /// </summary>
    /// <param name="hostNameColumnWidth">域名列的最小宽度。</param>
    /// <param name="includeComment">
    /// 是否在行尾写注释。写入系统 hosts 的托管块传 false：只写 ASCII 的 IP 与域名，
    /// 避免 Windows hosts 解析器遇到非 ASCII 注释后忽略映射。
    /// </param>
    public string ToLine(int hostNameColumnWidth, bool includeComment = true)
    {
        string padded = HostName.PadRight(Math.Max(hostNameColumnWidth, HostName.Length));
        return !includeComment || string.IsNullOrWhiteSpace(Comment)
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
/// <para>
/// 块标记使用全 ASCII 文本；旧版中文标记仍可被识别，下次写入时连同旧块一起移除并改成新标记，
/// 因此升级后第一次应用就完成迁移。
/// </para>
/// </summary>
public static class HostsFile
{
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
            && (content.Contains(block.BeginMarker, StringComparison.Ordinal)
                || (block.LegacyBeginMarker is not null
                    && content.Contains(block.LegacyBeginMarker, StringComparison.Ordinal)));
    }

    /// <summary>
    /// 统计用户手写条目里已经存在的同名映射数量（不含任何托管块内部）。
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

    /// <summary>解析用户手写条目（跳过全部托管块内部，含旧版中文标记块）。</summary>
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

            if (!insideBlock && block.IsBeginMarker(trimmed))
            {
                insideBlock = true;
                continue;
            }

            if (insideBlock && block.IsEndMarker(trimmed))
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
    /// 尝试生成应用后的完整文件内容：只替换指定托管块占用的字符区间，其余内容逐字节保留。
    /// <para>
    /// 不重新拼装整份文件，是为了不改动块之外的任何细节：行尾风格、空行、文件尾是否有换行
    /// 都按原样留下，符合界面「只写托管规则，其余内容不变」的承诺。
    /// </para>
    /// <para>
    /// 同名托管块未闭合（起始标记在、结束标记缺失，通常是写入被外部截断）时返回 false：
    /// 此时块的边界不可信，照常写入会形成两个起始标记、一个结束标记，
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
        string blockText = BuildBlock(block, entries, newline);

        if (!TryFindBlockSpan(originalContent, block, out int start, out int end))
        {
            // 未闭合：不猜边界，原样返回并让调用方报错
            updated = originalContent;
            return false;
        }

        if (start < 0)
        {
            // 首次写入：块前固定补一个换行，与最后一行之间始终有分隔。
            // 原文没有结尾换行时块自身也不带结尾换行，删除时再收回这个分隔，才能逐字节回到原文。
            if (originalContent.Length == 0)
            {
                updated = blockText;
                return true;
            }

            string blockContent = originalContent.EndsWith('\n') ? blockText : blockText[..^newline.Length];
            updated = originalContent + newline + blockContent;
            return true;
        }

        // 块在文件尾且原文没有结尾换行时，替换后也不能凭空多出一个换行
        string replacement = end == originalContent.Length && !originalContent.EndsWith('\n')
            ? blockText[..^newline.Length]
            : blockText;

        updated = string.Concat(originalContent.AsSpan(0, start), replacement, originalContent.AsSpan(end));
        return true;
    }

    /// <summary>生成托管块的完整文本，每行都以 <paramref name="newline"/> 结尾。</summary>
    private static string BuildBlock(HostsBlock block, IReadOnlyList<HostsEntry> entries, string newline)
    {
        int width = entries.Count == 0 ? 0 : entries.Max(e => e.HostName.Length);

        var builder = new System.Text.StringBuilder();
        builder.Append(block.BeginMarker).Append(newline);
        foreach (HostsEntry entry in entries)
        {
            builder.Append(entry.ToLine(width, includeComment: false)).Append(newline);
        }

        builder.Append(block.EndMarker).Append(newline);
        return builder.ToString();
    }

    /// <summary>
    /// 定位托管块在原文中的字符区间：起始标记行首到结束标记行尾（含行尾换行）。
    /// 没有该块时两个下标都是 -1；起始标记在而结束标记缺失时返回 false（块边界不可信，不得猜）。
    /// </summary>
    private static bool TryFindBlockSpan(string content, HostsBlock block, out int start, out int end)
    {
        start = -1;
        end = -1;

        int lineStart = 0;
        while (lineStart <= content.Length)
        {
            int lineEnd = content.IndexOf('\n', lineStart);
            int nextStart = lineEnd < 0 ? content.Length + 1 : lineEnd + 1;
            string line = (lineEnd < 0 ? content[lineStart..] : content[lineStart..lineEnd]).TrimEnd('\r').Trim();

            if (start < 0 && block.IsBeginMarker(line))
            {
                start = lineStart;
            }
            else if (start >= 0 && block.IsEndMarker(line))
            {
                end = Math.Min(nextStart, content.Length);
                return true;
            }

            if (lineEnd < 0)
            {
                break;
            }

            lineStart = nextStart;
        }

        // 起始标记存在但结束标记缺失
        return start < 0;
    }

    /// <summary>生成应用后的完整文件内容；同名托管块未闭合时返回原内容（不做任何改动）。</summary>
    public static string ApplyBlock(string originalContent, HostsBlock block, IReadOnlyList<HostsEntry> entries)
    {
        TryApplyBlock(originalContent, block, entries, out string updated);
        return updated;
    }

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
    public static bool TryRemoveBlock(string content, HostsBlock block, out string updated)
    {
        ArgumentNullException.ThrowIfNull(block);

        if (string.IsNullOrEmpty(content))
        {
            updated = string.Empty;
            return true;
        }

        if (!TryFindBlockSpan(content, block, out int start, out int end))
        {
            // 未闭合：不猜边界，原样返回并让调用方报错
            updated = content;
            return false;
        }

        // 只删块占用的字符区间。当前格式写入时块前必有一个换行：原文以换行结尾时它构成空行分隔，
        // 原文没有结尾换行时它就是最后一行的行尾；删除时收回这个换行，写入与移除才能逐字节往返。
        // 旧版（中文标记）块前没有这层分隔，回退会吃掉用户最后一行的行尾换行。
        bool legacyBlock = start >= 0
            && block.LegacyBeginMarker is not null
            && content.AsSpan(start).StartsWith(block.LegacyBeginMarker, StringComparison.Ordinal);
        bool separated = start >= 2
            && (content[start - 2] == '\n'
                || (start >= 3 && content[start - 2] == '\r' && content[start - 3] == '\n'));

        int removeStart = start;
        if (start > 0
            && end == content.Length
            && content[start - 1] == '\n'
            && !legacyBlock
            && (!content.EndsWith('\n') || separated))
        {
            removeStart = start - 1;
            if (removeStart > 0 && content[removeStart - 1] == '\r')
            {
                removeStart--;
            }
        }

        updated = start < 0 ? content : string.Concat(content.AsSpan(0, removeStart), content.AsSpan(end));
        return true;
    }

    /// <summary>移除指定托管块，返回剩余内容；块未闭合时原样返回（不改动任何行）。</summary>
    public static string RemoveBlock(string content, HostsBlock block)
    {
        TryRemoveBlock(content, block, out string updated);
        return updated;
    }

    /// <summary>探测文件使用的换行风格，默认 CRLF（Windows hosts 文件的常规写法）。</summary>
    public static string DetectNewline(string content)
        => string.IsNullOrEmpty(content) || content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
