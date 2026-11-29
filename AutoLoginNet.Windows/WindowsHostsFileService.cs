using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using System.Text;

namespace AutoLoginNet.Windows;

/// <summary>
/// Windows hosts 文件读写实现。
/// <para>
/// 安全约束（改坏 hosts 会影响整机域名解析，因此格外保守）：
/// 1) 只维护带哨兵注释的托管区块，<b>绝不触碰用户手写的任何条目</b>，多个托管块互不影响；
/// 2) 内容有变化时先把原文件备份到数据目录，文件名带时间戳；内容没变化既不写也不备份，与已有备份相同则复用旧备份；
/// 3) 写入后读回校验，校验不过立刻用原内容回滚；
/// 4) 保留原文件的换行风格与无 BOM 编码。
/// </para>
/// <para>
/// 为什么不走「临时文件 + 改名替换」：<c>drivers\etc</c> 目录里对 hosts 做同目录改名，
/// 会被安全软件的 HIPS 驱动拦截并返回 <c>Access denied</c>——火绒实测如此，
/// 而原地写入与跨目录覆盖复制都放行。因此这里改成原地截断写入；
/// 崩溃窗口靠「写入前备份 + 写后校验 + 失败回滚」兜住。
/// </para>
/// </summary>
public sealed class WindowsHostsFileService : IHostsFileService
{
    private static readonly string DefaultHostsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        @"drivers\etc\hosts");

    /// <summary>备份文件名前缀，与 <see cref="DataDirectoryCleaner"/> 的清理规则一致。</summary>
    private const string BackupFilePrefix = "hosts.backup.";

    /// <summary>去重比对的最大份数；更早的备份交给 <see cref="DataDirectoryCleaner"/> 回收，不必逐份读取。</summary>
    private const int MaxBackupComparison = 50;

    private readonly AppOptions _options;
    private readonly ILogService _log;
    private readonly string _backupDirectory;

    /// <param name="backupDirectory">
    /// 备份目录，默认 <see cref="AppPaths.BackupDirectory"/>（安装目录下的 Backup）；
    /// 测试与便携部署可指向别处，避免污染真实数据。
    /// </param>
    public WindowsHostsFileService(
        AppOptions options,
        ILogService log,
        string? hostsPath = null,
        string? backupDirectory = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        FilePath = string.IsNullOrWhiteSpace(hostsPath) ? DefaultHostsPath : hostsPath;
        _backupDirectory = string.IsNullOrWhiteSpace(backupDirectory) ? AppPaths.BackupDirectory : backupDirectory;
    }

    public string FilePath { get; }

    public IReadOnlyList<HostsEntry> DefaultEntries => _options.Hosts.Entries;

    // public HostsBlock CampusBlock => HostsBlocks.Campus;
    //
    // public Task<(HostsState State, IReadOnlyList<HostsEntry> Entries)> GetStateAsync(
    //     CancellationToken cancellationToken = default)
    //     => GetBlockStateAsync(HostsBlocks.Campus, DefaultEntries, cancellationToken);

    public async Task<(HostsState State, IReadOnlyList<HostsEntry> Entries)> GetBlockStateAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(expectedEntries);

        try
        {
            if (!File.Exists(FilePath))
            {
                return (HostsState.Unknown, Array.Empty<HostsEntry>());
            }

            string content = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            List<HostsEntry> entries = HostsFile.ParseEntries(content);

            if (!HostsFile.ContainsBlock(content, block))
            {
                return (HostsState.NotApplied, entries);
            }

            // 对比托管块内的规则是否与当前配置一致
            List<HostsEntry> managed = HostsFile.ExtractBlockEntries(content, block);
            bool inSync = managed.Count == expectedEntries.Count
                && managed.Select(e => (e.IpAddress, e.HostName))
                    .SequenceEqual(expectedEntries.Select(e => (e.IpAddress, e.HostName)));

            return (inSync ? HostsState.Applied : HostsState.Outdated, entries);
        }
        catch (Exception ex)
        {
            _log.Error($"读取 hosts 文件失败：{ex.Message}", "HOSTS");
            return (HostsState.Unknown, Array.Empty<HostsEntry>());
        }
    }

    public Task<HostsStatusInfo> GetStatusInfoAsync(CancellationToken cancellationToken = default)
        => GetBlockStatusInfoAsync(HostsBlocks.Campus, DefaultEntries, cancellationToken);

    public async Task<HostsStatusInfo> GetBlockStatusInfoAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken = default)
    {
        (HostsState state, IReadOnlyList<HostsEntry> entries) =
            await GetBlockStateAsync(block, expectedEntries, cancellationToken).ConfigureAwait(false);

        int alreadyMapped = 0;
        try
        {
            if (File.Exists(FilePath))
            {
                string content = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
                alreadyMapped = HostsFile.CountExistingMappings(content, expectedEntries);
            }
        }
        catch
        {
            // 统计失败不影响状态展示
        }

        return new HostsStatusInfo(state, entries.Count, alreadyMapped);
    }

    public Task<HostsApplyResult> ApplyAsync(CancellationToken cancellationToken = default)
        => ApplyBlockAsync(HostsBlocks.Campus, DefaultEntries, cancellationToken);

    public Task<HostsApplyResult> RestoreAsync(CancellationToken cancellationToken = default)
        => RemoveBlockAsync(HostsBlocks.Campus, cancellationToken);

    public Task<HostsApplyResult> ApplyBlockAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> entries,
        CancellationToken cancellationToken = default)
    {
        return WriteAsync(
            original => HostsFile.ApplyBlock(original, block, entries),
            action: "写入",
            successMessage: $"已写入 {entries.Count} 条{DescribeBlock(block)}规则",
            block,
            entries,
            cancellationToken);
    }

    public async Task<HostsApplyResult> RemoveBlockAsync(HostsBlock block, CancellationToken cancellationToken = default)
    {
        // 托管块未闭合（外部截断/断电半写）时边界不可信，删除会把块后的用户条目一起丢掉：
        // 这里直接拒绝，绝不猜。
        try
        {
            if (File.Exists(FilePath))
            {
                string content = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
                if (!HostsFile.TryRemoveBlock(content, block, out _))
                {
                    const string message = "hosts 中的托管块缺少结束标记（可能被外部截断或被安全软件改写），"
                        + "为安全起见未做任何修改；请手动检查 hosts，或先重新写入托管块再移除";
                    _log.Error($"移除 hosts 托管块失败：{message}", "HOSTS");
                    return HostsApplyResult.Failure(message);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"读取 hosts 文件失败：{ex.Message}", "HOSTS");
            return HostsApplyResult.Failure($"读取 hosts 文件失败：{ex.Message}");
        }

        return await WriteAsync(
            // 用 lambda 包一层：RemoveBlock 带可选参数，方法组无法直接转成 Func<string,string>
            original => HostsFile.RemoveBlock(original, block),
            action: "移除",
            successMessage: $"已移除程序写入的{DescribeBlock(block)}规则，其余内容保持不变",
            block,
            Array.Empty<HostsEntry>(),
            cancellationToken).ConfigureAwait(false);
    }

    private static string DescribeBlock(HostsBlock block)
        => block == HostsBlocks.SniFix ? "游戏平台 SNI 修复" : "校园网域名解析";

    private async Task<HostsApplyResult> WriteAsync(
        Func<string, string> transform,
        string action,
        string successMessage,
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken)
    {
        string step = "读取 hosts 文件";
        try
        {
            if (!File.Exists(FilePath))
            {
                return HostsApplyResult.Failure($"找不到 hosts 文件：{FilePath}");
            }

            string original = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);

            // 托管块未闭合（外部截断/断电半写）时边界不可信：写入会追加出第二个起始标记，
            // 后续移除会连带丢掉结束标记之后的用户手写条目。与 RemoveBlockAsync 同一原则：一律拒绝，绝不猜。
            if (!HostsFile.TryRemoveBlock(original, block, out _))
            {
                const string corrupt = "hosts 中的托管块缺少结束标记（可能被外部截断或被安全软件改写），"
                    + "为安全起见未做任何修改；请手动检查 hosts，或先移除该托管块再重试";
                _log.Error($"{action} hosts 托管块失败：{corrupt}", "HOSTS");
                return HostsApplyResult.Failure(corrupt);
            }

            string updated = transform(original);

            // 内容本来就一致：既不需要备份，也不需要重写文件。
            // 否则用户每次点「开启/关闭」都会堆一份内容相同的备份。
            if (string.Equals(updated, original, StringComparison.Ordinal))
            {
                _log.Info($"{action} hosts 托管块：内容没有变化，跳过写入与备份", "HOSTS");
                // 文件本来就对，但解析缓存里可能还留着旧地址，照样刷一次
                DnsResolverCache.Flush();
                (HostsState current, _) = await GetBlockStateAsync(block, expectedEntries, cancellationToken).ConfigureAwait(false);
                return new HostsApplyResult(true, current, "hosts 内容没有变化，未重复写入，也没有新增备份");
            }

            // 写入前备份，便于人工回滚
            string backupPath = Backup(original);

            _log.Debug(
                $"{action} hosts 托管块：{expectedEntries.Count} 条规则，{original.Length} 字符 → {updated.Length} 字符，备份 {backupPath}",
                "HOSTS");

            step = "写入 hosts 文件";
            await ReplaceContentAsync(updated, cancellationToken).ConfigureAwait(false);

            // 读回校验：确认写进去的确实是期望内容，否则用原内容回滚
            step = "校验 hosts 文件";
            string written = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(written, updated, StringComparison.Ordinal))
            {
                await ReplaceContentAsync(original, cancellationToken).ConfigureAwait(false);
                const string corrupt = "hosts 写入后校验失败，已用写入前的内容回滚，文件未被破坏";
                _log.Error($"{corrupt}（{FilePath}）", "HOSTS");
                return HostsApplyResult.Failure(corrupt);
            }

            _log.Info($"{action} hosts 托管块成功（{FilePath}，备份：{backupPath}）", "HOSTS");
            CleanupStrayTempFile();
            DnsResolverCache.Flush();

            (HostsState state, _) = await GetBlockStateAsync(block, expectedEntries, cancellationToken).ConfigureAwait(false);
            return new HostsApplyResult(true, state, successMessage, backupPath);
        }
        catch (Exception ex)
        {
            string message = ex is UnauthorizedAccessException
                ? $"{step}被拒绝：安全软件或系统策略拦截了对 hosts 的修改（{ex.GetType().Name}）"
                : $"{step}失败：{ex.Message}";

            _log.Error($"{action} hosts 失败：{message}", "HOSTS");
            return HostsApplyResult.Failure(message);
        }
    }

    /// <summary>
    /// 原地覆盖 hosts 内容。
    /// <para>
    /// 刻意不用「写临时文件再改名」：同目录改名会被安全软件的 HIPS 驱动拦成
    /// <c>Access denied</c>（火绒实测），而原地写入在所有已测路径下都放行。
    /// </para>
    /// </summary>
    private async Task ReplaceContentAsync(string content, CancellationToken cancellationToken)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        byte[] bytes = encoding.GetBytes(content);

        using var stream = new FileStream(
            FilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// 清掉老版本遗留在 hosts 旁边的 <c>*.aln.tmp</c>。
    /// <para>
    /// 旧实现「写临时文件再改名」在被拦截时会失败并留下这个文件，属于无主垃圾，
    /// 每次写入成功后顺带清理一次。
    /// </para>
    /// </summary>
    private void CleanupStrayTempFile()
    {
        try
        {
            string stray = FilePath + ".aln.tmp";
            if (File.Exists(stray))
            {
                File.Delete(stray);
                _log.Info($"已清理遗留的临时文件：{stray}", "HOSTS");
            }
        }
        catch (Exception ex)
        {
            // 清理失败不影响写入结果
            _log.Warn($"清理遗留临时文件失败（不影响注入）：{ex.Message}", "HOSTS");
        }
    }

    /// <summary>
    /// 把当前 hosts 备份到备份目录；失败不影响主流程。
    /// <para>
    /// 已经存在内容完全相同的备份时直接复用，不再写新文件——反复「开启/关闭」会交替出现同样的内容，
    /// 每一轮都新建一份毫无意义的重复备份。
    /// </para>
    /// </summary>
    private string Backup(string content)
    {
        try
        {
            Directory.CreateDirectory(_backupDirectory);

            string? identical = FindIdenticalBackup(content);
            if (identical is not null)
            {
                _log.Info($"hosts 内容与已有备份一致，复用旧备份（{identical}）", "HOSTS");
                return identical;
            }

            // 文件名精确到秒：同一秒内多次写入会撞名，加 -2、-3 后缀区分（清理器解析时会忽略后缀）
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string path = Path.Combine(_backupDirectory, $"{BackupFilePrefix}{stamp}.txt");
            for (int suffix = 2; File.Exists(path); suffix++)
            {
                path = Path.Combine(_backupDirectory, $"{BackupFilePrefix}{stamp}-{suffix}.txt");
            }

            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }
        catch (Exception ex)
        {
            _log.Warn($"备份 hosts 失败（不影响写入）：{ex.Message}", "HOSTS");
            return string.Empty;
        }
    }

    /// <summary>在已有备份里找内容完全相同的一份；找不到返回 null。</summary>
    private string? FindIdenticalBackup(string content)
    {
        try
        {
            if (!Directory.Exists(_backupDirectory))
            {
                return null;
            }

            int byteCount = Encoding.UTF8.GetByteCount(content);
            IEnumerable<FileInfo> candidates = new DirectoryInfo(_backupDirectory)
                .GetFiles(BackupFilePrefix + "*.txt")
                .OrderByDescending(file => file.Name, StringComparer.Ordinal)
                .Take(MaxBackupComparison);

            foreach (FileInfo file in candidates)
            {
                if (file.Length != byteCount)
                {
                    continue; // 长度不同直接跳过，省一次读取
                }

                if (string.Equals(File.ReadAllText(file.FullName), content, StringComparison.Ordinal))
                {
                    return file.FullName;
                }
            }
        }
        catch (Exception ex)
        {
            // 去重只是优化：读不到已有备份就照常新建，不影响主流程
            _log.Warn($"比对已有 hosts 备份失败（不影响新建备份）：{ex.Message}", "HOSTS");
        }

        return null;
    }

    // 2026-11-29：生产代码零引用（仅单元测试使用），按要求注释保留，需要时取消注释即可。
    //     /// <summary>取出校园网托管块内的映射规则（兼容旧调用）。</summary>
    //     internal static List<HostsEntry> ExtractManagedEntries(string content)
    //         => HostsFile.ExtractBlockEntries(content, HostsBlocks.Campus);
}
