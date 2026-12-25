using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using System.Globalization;
using System.Text;

namespace AutoLoginNet.Windows;

/// <summary>
/// Windows hosts 文件读写实现。
/// <para>
/// 安全约束（改坏 hosts 会影响整机域名解析，因此格外保守）：
/// 1) 只维护带哨兵注释的托管区块，绝不触碰用户手写的任何条目，多个托管块互不影响；
/// 2) 内容有变化时先把原文件备份到数据目录，文件名带时间戳；内容没变化既不写也不备份，与已有备份相同则复用旧备份；
/// 3) 写入后读回校验，校验不过立刻用原内容回滚；
/// 4) 保留原文件的换行风格；UTF-8 按内容选 BOM（含非 ASCII 带 BOM，纯 ASCII 不带）；ANSI/GBK 等非 UTF-8 文件按原始字节保真写回。
/// </para>
/// <para>
/// 为什么不走「同目录临时文件 + 改名替换」：<c>drivers\etc</c> 目录里对 hosts 做同目录改名，
/// 会被安全软件的 HIPS 驱动拦截并返回 <c>Access denied</c>——火绒实测如此。
/// 因此临时文件写在备份目录（不同目录，不受那条规则限制），写完落盘后优先用
/// <c>File.Replace</c>（Win32 <c>ReplaceFile</c>）替换目标，保留 hosts 原有的 ACL 与属性；
/// 跨卷、平台不支持或替换失败时退回改名覆盖。同卷替换是原子的，中途崩溃不会留下 0 字节的 hosts。
/// </para>
/// </summary>
public sealed class WindowsHostsFileService : IHostsFileService
{
    private static readonly string DefaultHostsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        @"drivers\etc\hosts");

    /// <summary>备份文件名前缀，与 <see cref="DataDirectoryCleaner"/> 的清理规则一致。</summary>
    private const string BackupFilePrefix = "hosts.backup.";

    /// <summary>
    /// 原子替换用的临时文件名。
    /// <para>
    /// 刻意不匹配 <c>hosts.backup.*.txt</c>，免得被备份清理当成备份误删。
    /// 名字固定：所有写入都在 <see cref="_writeGate"/> 内串行执行，不会互相覆盖，
    /// 上一轮崩溃遗留的临时文件会被下一次写入直接覆盖，不会越积越多。
    /// </para>
    /// </summary>
    private const string TempFileName = "hosts.write.tmp";

    /// <summary>去重比对的最大份数；更早的备份交给 <see cref="DataDirectoryCleaner"/> 回收，不必逐份读取。</summary>
    private const int MaxBackupComparison = 50;

    private readonly AppOptions _options;
    private readonly ILogService _log;
    private readonly string _backupDirectory;

    /// <summary>带 BOM 的 UTF-8：中文系统（CP936）的 hosts 解析器只识别带 BOM 的非 ASCII UTF-8 内容。</summary>
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>无 BOM 的 UTF-8：纯 ASCII 的 hosts 保持该形式，还原后不多出 BOM。</summary>
    private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>「hosts 疑似被外部截断」是否已告警：状态是轮询的，同一问题只提示一次。</summary>
    private int _truncationWarned;

    /// <summary>串行化所有 hosts 写入：自动暂停/恢复与界面手动开关可能同时到达。</summary>
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>创建 hosts 文件服务实例；未指定路径与备份目录时使用默认位置。</summary>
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

    /// <inheritdoc />
    public IReadOnlyList<HostsBackupInfo> ListBackups()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return Array.Empty<HostsBackupInfo>();
        }

        try
        {
            return new DirectoryInfo(_backupDirectory)
                .GetFiles(BackupFilePrefix + "*.txt")
                .OrderByDescending(file => file.Name, StringComparer.Ordinal)
                .Select(file => new HostsBackupInfo(file.FullName, ParseBackupTime(file), file.Length))
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Warn($"枚举 hosts 备份失败：{ex.Message}", "HOSTS");
            return Array.Empty<HostsBackupInfo>();
        }
    }

    /// <inheritdoc />
    public async Task<HostsApplyResult> RestoreFromBackupAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 与写入路径一致：取消也走结果对象，不让 OCE 穿透到调用方
            return HostsApplyResult.Failure("等待 hosts 写锁时已取消，未做任何修改");
        }

        try
        {
            return await RestoreFromBackupCoreAsync(backupPath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<HostsApplyResult> RestoreFromBackupCoreAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupPath))
        {
            return HostsApplyResult.Failure("未指定要还原的备份文件");
        }

        string step = "读取备份文件";
        try
        {
            // 只允许还原备份目录内的备份文件：防止被传入任意路径把 hosts 覆盖成别的文件
            string fullPath = Path.GetFullPath(backupPath);
            string backupRoot = Path.GetFullPath(_backupDirectory);
            bool inBackupDirectory = string.Equals(
                Path.GetDirectoryName(fullPath),
                backupRoot,
                StringComparison.OrdinalIgnoreCase);
            bool isBackupFile = Path.GetFileName(fullPath).StartsWith(BackupFilePrefix, StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(fullPath).Equals(".txt", StringComparison.OrdinalIgnoreCase);
            if (!inBackupDirectory || !isBackupFile)
            {
                return HostsApplyResult.Failure("只能从 hosts 备份目录中选择备份文件");
            }

            if (!File.Exists(fullPath))
            {
                return HostsApplyResult.Failure($"备份文件不存在：{Path.GetFileName(fullPath)}");
            }

            byte[] backupBytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);

            // 还原是覆盖操作：先把当前 hosts 备份一份，用户不满意还能再还原回来。
            // 备份失败则不还原——没有回滚手段的覆盖操作不能做。
            step = "备份当前 hosts 文件";
            string currentBackupPath = string.Empty;
            byte[]? currentBytes = null;
            if (File.Exists(FilePath))
            {
                currentBytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
                currentBackupPath = Backup(currentBytes) ?? string.Empty;
                if (currentBackupPath.Length == 0)
                {
                    return HostsApplyResult.Failure(
                        "备份当前 hosts 失败，为安全起见未执行还原；请检查备份目录的写入权限或磁盘空间");
                }
            }

            step = "还原 hosts 文件";
            try
            {
                await WriteContentAsync(backupBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeError)
            {
                bool restored = await TryRestoreAsync(currentBytes, $"还原写入失败：{writeError.Message}").ConfigureAwait(false);
                string writeMessage = restored
                    ? $"还原 hosts 失败：{writeError.Message}（已用还原前的内容回滚，文件未被破坏）"
                    : $"还原 hosts 失败且回滚失败，请从备份 {Path.GetFileName(fullPath)} 手动恢复：{writeError.Message}";
                _log.Error(writeMessage, "HOSTS");
                return HostsApplyResult.Failure(writeMessage);
            }

            step = "校验 hosts 文件";
            byte[] writtenBytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            if (!writtenBytes.SequenceEqual(backupBytes))
            {
                bool restored = await TryRestoreAsync(currentBytes, "还原后校验失败").ConfigureAwait(false);
                string corrupt = restored
                    ? "hosts 还原后校验失败，已用还原前的内容回滚，文件未被破坏"
                    : "hosts 还原后校验失败且回滚失败，请查看日志并从备份手动恢复";
                _log.Error($"{corrupt}（{FilePath}）", "HOSTS");
                return HostsApplyResult.Failure(corrupt);
            }

            CleanupStrayTempFile();
            DnsResolverCache.Flush();

            string message = $"已从备份 {Path.GetFileName(fullPath)} 还原 hosts（还原前的文件已另存为备份）";
            _log.Info(message, "HOSTS");

            (HostsState state, _) = await GetBlockStateAsync(HostsBlocks.Campus, DefaultEntries, cancellationToken)
                .ConfigureAwait(false);
            return new HostsApplyResult(true, state, message, currentBackupPath);
        }
        catch (Exception ex)
        {
            string message = ex is UnauthorizedAccessException
                ? $"{step}被拒绝：安全软件或系统策略拦截了对 hosts 的修改（{ex.GetType().Name}）"
                : $"{step}失败：{ex.Message}";
            _log.Error($"还原 hosts 失败：{message}", "HOSTS");
            return HostsApplyResult.Failure(message);
        }
    }

    /// <summary>从备份文件名解析备份时间；解析失败退回文件修改时间。</summary>
    private static DateTimeOffset ParseBackupTime(FileInfo file)
    {
        // 文件名：hosts.backup.yyyyMMdd-HHmmss[-n].txt
        const int stampLength = 15;
        if (file.Name.Length >= BackupFilePrefix.Length + stampLength)
        {
            string stamp = file.Name.Substring(BackupFilePrefix.Length, stampLength);
            if (DateTime.TryParseExact(
                    stamp,
                    "yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime parsed))
            {
                return new DateTimeOffset(parsed);
            }
        }

        return new DateTimeOffset(file.LastWriteTime);
    }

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

            var (content, _, _) = await ReadContentAsync(cancellationToken).ConfigureAwait(false);
            List<HostsEntry> entries = HostsFile.ParseEntries(content);
            WarnIfFileTruncated(content, block);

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

    /// <summary>
    /// 检测 hosts 是否疑似被外部截断（文件被清空，或托管块有起始标记却缺结束标记）且备份目录里有备份。
    /// <para>
    /// 只记 Warning 供诊断与日志：自动恢复的收益抵不上误改用户文件的风险，恢复动作留给用户确认。
    /// </para>
    /// </summary>
    private void WarnIfFileTruncated(string content, HostsBlock block)
    {
        if (Volatile.Read(ref _truncationWarned) != 0)
        {
            return;
        }

        bool empty = content.Trim().Length == 0;
        bool unclosed = !empty
            && HostsFile.ContainsBlock(content, block)
            && !HostsFile.TryRemoveBlock(content, block, out _);

        if ((!empty && !unclosed) || ListBackups().Count == 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _truncationWarned, 1) != 0)
        {
            return;
        }

        _log.Warn(
            $"检测到 hosts 疑似被外部截断（{(empty ? "文件为空" : "托管块缺少结束标记")}），备份目录中有可用备份；"
                + "为避免误改用户文件，程序未自动恢复，请用「从备份还原」或手动处理",
            "HOSTS");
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
                var (content, _, _) = await ReadContentAsync(cancellationToken).ConfigureAwait(false);
                alreadyMapped = HostsFile.CountExistingMappings(content, expectedEntries);
            }
        }
        catch
        {
            // 统计失败不影响状态展示
        }

        return new HostsStatusInfo(state, alreadyMapped);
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
        // 条目会原样写进系统 hosts，而本进程以管理员身份运行：含换行的域名或注释会把一行拆成多行，
        // 等于让配置文件向系统 hosts 注入任意规则。写入前逐条把关，不合格就整体拒绝，不做部分写入。
        if (!entries.All(entry => entry is not null && entry.IsSafeToWrite))
        {
            const string message = "hosts 规则里存在非法条目（地址不是合法 IP，或域名/注释含换行等空白字符），"
                + "为安全起见未做任何修改；请在「设置 → 校内域名解析」中修正后重试";
            _log.Error($"写入 hosts 托管块失败：{message}", "HOSTS");
            return Task.FromResult(HostsApplyResult.Failure(message));
        }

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
                var (content, _, _) = await ReadContentAsync(cancellationToken).ConfigureAwait(false);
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
            // 用 lambda 包一层：RemoveBlock 带可选参数，方法组无法直接转成 Func<string,string>。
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
        try
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return HostsApplyResult.Failure("等待 hosts 写锁时已取消，未做任何修改");
        }

        try
        {
            return await WriteCoreAsync(transform, action, successMessage, block, expectedEntries, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<HostsApplyResult> WriteCoreAsync(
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

            (string original, byte[] originalBytes, Encoding encoding) =
                await ReadContentAsync(cancellationToken).ConfigureAwait(false);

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

            // 写入编码可能无法表示托管块里的字符（Latin1 回退时中文注释会被替换成 '?'）：
            // 先按写入编码归一化，保证「内容是否变化」的判断与磁盘字节一致，重复应用不会每次重写。
            Encoding writeEncoding = SelectWriteEncoding(updated, encoding);
            updated = NormalizeForEncoding(updated, writeEncoding);
            byte[] updatedBytes = EncodeContent(updated, writeEncoding);

            // 内容本来就一致：既不需要备份，也不需要重写文件。
            // 否则用户每次点「开启/关闭」都会堆一份内容相同的备份。
            // 按写入字节比较：文本相同但需要补 BOM 的旧文件也必须真正重写。
            if (updatedBytes.SequenceEqual(originalBytes))
            {
                _log.Info($"{action} hosts 托管块：内容没有变化，跳过写入与备份", "HOSTS");
                // 文件本来就对，但解析缓存里可能还留着旧地址，照样刷一次
                DnsResolverCache.Flush();
                (HostsState current, _) = await GetBlockStateAsync(block, expectedEntries, cancellationToken).ConfigureAwait(false);
                return new HostsApplyResult(true, current, "hosts 内容没有变化，未重复写入，也没有新增备份");
            }

            // 写入前备份，便于人工回滚。备份失败则不写：原地截断写入失败时会留下半截 hosts，
            // 没有可用备份就等于把一个不可回滚的坏文件留给用户。
            string? createdBackup = Backup(originalBytes);
            if (createdBackup is null)
            {
                const string noBackup = "备份 hosts 失败，为安全起见未做任何修改；请检查备份目录的写入权限或磁盘空间";
                _log.Error($"{action} hosts 托管块失败：{noBackup}", "HOSTS");
                return HostsApplyResult.Failure(noBackup);
            }

            string backupPath = createdBackup;

            _log.Debug(
                $"{action} hosts 托管块：{expectedEntries.Count} 条规则，{original.Length} 字符 → {updated.Length} 字符，编码 {writeEncoding.WebName}，备份 {backupPath}",
                "HOSTS");

            step = "写入 hosts 文件";
            try
            {
                await WriteContentAsync(updatedBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeError)
            {
                // 原地截断写入在异常或取消时可能已写坏文件：必须用写入前的内容复原
                bool restored = await TryRestoreAsync(originalBytes, $"写入失败：{writeError.Message}").ConfigureAwait(false);
                string writeMessage = restored
                    ? $"写入 hosts 失败：{writeError.Message}（已用写入前的内容回滚，文件未被破坏）"
                    : $"写入 hosts 失败且回滚失败，请从备份 {Path.GetFileName(backupPath)} 手动恢复：{writeError.Message}";
                _log.Error($"{action} hosts 失败：{writeMessage}", "HOSTS");
                return HostsApplyResult.Failure(writeMessage);
            }

            // 读回校验：确认写进去的确实是期望内容，否则用写入前的原始字节回滚。
            // 这里比对字节而不是解码后的文本：非 UTF-8（Latin1 回退）时托管块的中文注释
            // 无法被该编码表示，会被替换成 '?'，按文本比对会把正常的编码替换误判成写入失败。
            step = "校验 hosts 文件";
            byte[] writtenBytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            if (!writtenBytes.SequenceEqual(updatedBytes))
            {
                bool restored = await TryRestoreAsync(originalBytes, "写入后校验失败").ConfigureAwait(false);
                string corrupt = restored
                    ? "hosts 写入后校验失败，已用写入前的内容回滚，文件未被破坏"
                    : "hosts 写入后校验失败且回滚失败，请查看日志并从备份手动恢复";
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
    /// 读取 hosts 的原始字节并按原编码解码，同时给出写回时应使用的编码。
    /// <para>
    /// hosts 可能被记事本等工具保存成 ANSI（GBK）等非 UTF-8 编码：UTF-8 + 替换回退读取会把
    /// 非 UTF-8 字节变成 U+FFFD，再按 UTF-8 写回就会永久丢失用户原有字节（典型是中文注释）。
    /// 判定顺序：有 UTF-8 BOM 按带 BOM 的 UTF-8 解码；无 BOM 先按严格 UTF-8 解码；
    /// 严格解码失败则回退 Latin1（ISO-8859-1，字节 1:1 映射），写回时逐字节还原。
    /// 无 BOM UTF-8 是否在写回时补 BOM 由 <see cref="SelectWriteEncoding"/> 决定。
    /// </para>
    /// </summary>
    private async Task<(string Content, byte[] Bytes, Encoding WriteEncoding)> ReadContentAsync(
        CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);

        byte[] bom = Encoding.UTF8.GetPreamble();
        bool hasBom = bytes.Length >= bom.Length;
        for (int i = 0; hasBom && i < bom.Length; i++)
        {
            hasBom = bytes[i] == bom[i];
        }

        if (hasBom)
        {
            return (Utf8WithBom.GetString(bytes, bom.Length, bytes.Length - bom.Length), bytes, Utf8WithBom);
        }

        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            return (strictUtf8.GetString(bytes), bytes, strictUtf8);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), bytes, Encoding.Latin1);
        }
    }

    /// <summary>
    /// 按选定编码生成完整写入字节（带 BOM 的编码补回 BOM，
    /// 非 UTF-8（Latin1 回退）逐字节还原用户原有字节）。
    /// </summary>
    private static byte[] EncodeContent(string content, Encoding encoding)
    {
        byte[] body = encoding.GetBytes(content);
        byte[] preamble = encoding.GetPreamble();
        if (preamble.Length == 0)
        {
            return body;
        }

        byte[] bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        return bytes;
    }

    /// <summary>
    /// 按写入编码做一次「编码 → 解码」归一化，抹平该编码无法表示的字符
    /// （Latin1 回退时托管块的中文注释会被替换成 '?'），让内容比较与写回字节保持一致。
    /// </summary>
    private static string NormalizeForEncoding(string content, Encoding encoding)
    {
        byte[] bytes = EncodeContent(content, encoding);
        byte[] preamble = encoding.GetPreamble();
        return encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length);
    }

    /// <summary>
    /// 选择逐字节写入编码：UTF-8 内容含非 ASCII 字符时用带 BOM 的 UTF-8，纯 ASCII 用无 BOM UTF-8；
    /// 非 UTF-8 保持原编码。
    /// Windows 中文系统按 ANSI 读取无 BOM hosts，遇到托管块里的 UTF-8 中文注释后不采用该块及后续映射，
    /// 表现为 hosts 写入成功但客户端仍连原地址；含中文注释的托管块必须带 BOM 才会被系统采用。
    /// </summary>
    private static Encoding SelectWriteEncoding(string content, Encoding readEncoding)
    {
        if (readEncoding.CodePage != Encoding.UTF8.CodePage)
        {
            return readEncoding;
        }

        return content.Any(c => c > 0x7F) ? Utf8WithBom : Utf8WithoutBom;
    }

    /// <summary>
    /// 原子替换 hosts：先把完整内容写进备份目录的临时文件并落盘，再用 <c>File.Replace</c> 替换目标
    /// （保留 hosts 原有的 ACL 与属性），跨卷、平台不支持或替换失败时退回改名覆盖。
    /// <para>
    /// 早期实现是原地截断写入（<c>FileMode.Create</c>）：进程被杀或掉电会让系统 hosts 变成
    /// 0 字节，而程序刻意不做自动恢复（误改用户文件的风险更大），只能等用户手动还原。
    /// 同目录改名又会被 HIPS 拦成 <c>Access denied</c>，所以临时文件放在备份目录。
    /// </para>
    /// <para>
    /// 备份目录与 <c>drivers\etc</c> 同卷时（默认安装路径即如此），改名是原子的：
    /// hosts 要么是完整的旧内容，要么是完整的新内容。跨卷时 <c>MoveFileEx</c> 会退化成
    /// 「复制 + 删除」、不再原子，但新内容此时已完整落盘在临时文件里，不会再出现空文件。
    /// </para>
    /// </summary>
    private async Task WriteContentAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_backupDirectory);

        string tempPath = Path.Combine(_backupDirectory, TempFileName);

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            ReplaceOrMoveIntoPlace(tempPath);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    /// <summary>
    /// 把已落盘的临时文件放到 hosts 位置。
    /// <para>
    /// 目标存在且与临时文件同卷时优先 <c>File.Replace</c>（Win32 <c>ReplaceFile</c>）：
    /// 新内容沿用 hosts 原有的 ACL、属性与创建时间，避免备份目录临时文件的继承 ACL 覆盖系统 hosts 的保护。
    /// 目标不存在、跨卷、平台不支持或替换失败时退回 <c>File.Move(overwrite: true)</c>：
    /// 跨卷移动会退化为「复制 + 删除」，但完整内容已在临时文件落盘，不会留下 0 字节 hosts；
    /// 失败仍交给调用方用写入前的原始字节回滚。
    /// </para>
    /// </summary>
    private void ReplaceOrMoveIntoPlace(string tempPath)
    {
        if (File.Exists(FilePath) && IsSameVolume(tempPath, FilePath))
        {
            try
            {
                File.Replace(tempPath, FilePath, destinationBackupFileName: null);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // ReplaceFile 不可用或目标拒绝替换时退回改名覆盖；写入失败由调用方的回滚兜底。
                _log.Debug($"hosts 替换改用改名覆盖（{ex.GetType().Name}：{ex.Message}）", "HOSTS");
            }
        }

        File.Move(tempPath, FilePath, overwrite: true);
    }

    /// <summary>判断两个路径是否位于同一个卷根（跨卷时 ReplaceFile 不可用）。</summary>
    private static bool IsSameVolume(string firstPath, string secondPath)
        => string.Equals(
            Path.GetPathRoot(Path.GetFullPath(firstPath)),
            Path.GetPathRoot(Path.GetFullPath(secondPath)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>替换失败后清掉临时文件；删不掉不影响调用方的错误处理。</summary>
    private void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"清理 hosts 临时文件失败（不影响本次结果）：{ex.Message}", "HOSTS");
        }
    }

    /// <summary>
    /// 把 hosts 恢复到指定内容；<paramref name="content"/> 为 null 表示写入前文件不存在，恢复即删除。
    /// <para>
    /// 回滚必须无视取消标记：触发回滚的路径往往正是取消或超时，
    /// 沿用同一个 token 会让复原动作直接失败。
    /// </para>
    /// </summary>
    private async Task<bool> TryRestoreAsync(byte[]? content, string reason)
    {
        try
        {
            if (content is null)
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }

                _log.Info($"hosts 已恢复到写入前的状态（文件原本不存在，已删除）：{reason}", "HOSTS");
            }
            else
            {
                await WriteContentAsync(content, CancellationToken.None).ConfigureAwait(false);
                _log.Info($"hosts 已恢复到写入前的内容：{reason}", "HOSTS");
            }

            DnsResolverCache.Flush();
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"hosts 回滚失败（{reason}），请从备份手动恢复 {FilePath}：{ex.Message}", "HOSTS");
            return false;
        }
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
    /// 把当前 hosts 的原始字节备份到备份目录；失败返回 null，调用方必须放弃这次写入。
    /// <para>
    /// 备份保存原始字节而不是解码后的文本：hosts 可能是 GBK 等非 UTF-8 编码，
    /// 按文本重写会让回滚改变用户原有字节。
    /// </para>
    /// <para>
    /// 已经存在内容完全相同的备份时直接复用，不再写新文件——反复「开启/关闭」会交替出现同样的内容，
    /// 每一轮都新建一份毫无意义的重复备份。
    /// </para>
    /// </summary>
    private string? Backup(byte[] content)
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

            File.WriteAllBytes(path, content);
            return path;
        }
        catch (Exception ex)
        {
            // 原地截断写入没有备份就无法回滚，因此这里交给调用方中止本次写入
            _log.Error($"备份 hosts 失败（{_backupDirectory}）：{ex.Message}", "HOSTS");
            return null;
        }
    }

    /// <summary>在已有备份里找内容完全相同的一份（按原始字节比对）；找不到返回 null。</summary>
    private string? FindIdenticalBackup(byte[] content)
    {
        try
        {
            if (!Directory.Exists(_backupDirectory))
            {
                return null;
            }

            IEnumerable<FileInfo> candidates = new DirectoryInfo(_backupDirectory)
                .GetFiles(BackupFilePrefix + "*.txt")
                .OrderByDescending(file => file.Name, StringComparer.Ordinal)
                .Take(MaxBackupComparison);

            foreach (FileInfo file in candidates)
            {
                if (file.Length != content.Length)
                {
                    continue; // 长度不同直接跳过，省一次读取
                }

                if (File.ReadAllBytes(file.FullName).SequenceEqual(content))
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
}
