namespace AutoLoginNet.Hosts;

/// <summary>hosts 文件的当前状态。</summary>
public enum HostsState
{
    /// <summary>未写入托管块。</summary>
    NotApplied,

    /// <summary>已写入托管块，且内容与预期一致。</summary>
    Applied,

    /// <summary>托管块存在但内容已被改动（用户手工编辑过）。</summary>
    Outdated,

    /// <summary>无法读取 hosts 文件。</summary>
    Unknown,
}

/// <summary>hosts 文件状态详情。</summary>
/// <param name="State">状态。</param>
/// <param name="AlreadyMappedCount">
/// 用户手写条目中已覆盖的预期映射数量。等于预期规则总数时，
/// 说明用户此前已手工维护过这些域名，启用功能不会带来变化。
/// </param>
public sealed record HostsStatusInfo(HostsState State, int AlreadyMappedCount);

/// <summary>hosts 读写结果。</summary>
/// <param name="Success">是否成功。</param>
/// <param name="State">操作后的状态。</param>
/// <param name="Message">说明信息（失败原因）。</param>
/// <param name="BackupPath">本次操作生成的备份文件路径。</param>
public sealed record HostsApplyResult(bool Success, HostsState State, string Message, string BackupPath = "")
{
    public static HostsApplyResult Failure(string message, HostsState state = HostsState.Unknown)
        => new(false, state, message);
}

/// <summary>一份 hosts 备份文件。</summary>
/// <param name="FilePath">备份文件完整路径。</param>
/// <param name="CreatedAt">备份时间（取自文件名中的时间戳）。</param>
/// <param name="SizeBytes">备份文件大小。</param>
public sealed record HostsBackupInfo(string FilePath, DateTimeOffset CreatedAt, long SizeBytes);

/// <summary>hosts 文件的读取与写入。</summary>
public interface IHostsFileService
{
    /// <summary>hosts 文件路径。</summary>
    string FilePath { get; }

    /// <summary>内置的校园网域名映射规则。</summary>
    IReadOnlyList<HostsEntry> DefaultEntries { get; }

    /// <summary>读取状态详情（含「用户已手工映射多少条」）。</summary>
    Task<HostsStatusInfo> GetStatusInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>写入校园网托管块（覆盖旧的托管块，保留用户原有内容）。</summary>
    Task<HostsApplyResult> ApplyAsync(CancellationToken cancellationToken = default);

    /// <summary>移除校园网托管块，恢复用户原始内容。</summary>
    Task<HostsApplyResult> RestoreAsync(CancellationToken cancellationToken = default);

    /// <summary>列出可用的 hosts 备份（按时间倒序，最新在前）。</summary>
    IReadOnlyList<HostsBackupInfo> ListBackups();

    /// <summary>
    /// 从指定备份文件还原 hosts；还原前会先备份当前内容，便于撤销。
    /// <para>只接受备份目录内、文件名以备份前缀开头的文件，避免被传入任意路径覆盖 hosts。</para>
    /// </summary>
    /// <param name="backupPath">备份文件完整路径。</param>
    Task<HostsApplyResult> RestoreFromBackupAsync(
        string backupPath,
        CancellationToken cancellationToken = default);

    /// <summary>读取指定托管块的状态。</summary>
    /// <param name="block">托管块定义。</param>
    /// <param name="expectedEntries">该块应有的映射规则，用于判断内容是否被改动。</param>
    Task<(HostsState State, IReadOnlyList<HostsEntry> Entries)> GetBlockStateAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken = default);

    /// <summary>读取指定托管块的状态详情。</summary>
    Task<HostsStatusInfo> GetBlockStatusInfoAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken = default);

    /// <summary>写入指定托管块（覆盖该块的旧内容，其它块与用户内容保持不变）。</summary>
    Task<HostsApplyResult> ApplyBlockAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> entries,
        CancellationToken cancellationToken = default);

    /// <summary>移除指定托管块。</summary>
    Task<HostsApplyResult> RemoveBlockAsync(HostsBlock block, CancellationToken cancellationToken = default);
}
