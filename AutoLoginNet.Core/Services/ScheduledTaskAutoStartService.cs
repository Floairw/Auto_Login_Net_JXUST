using AutoLoginNet.Diagnostics;
using AutoLoginNet.Processes;

namespace AutoLoginNet.Services;

/// <summary>
/// 通过计划任务（登录时 + 最高权限）管理开机自启。
/// <para>
/// 创建/删除最高权限任务需要管理员权限；应用以管理员身份运行，调用方（App 层）直接执行。
/// 这里额外维护一个「期望状态」标记文件：普通权限下查询计划任务可能被拒绝，
/// 标记文件保证界面开关状态始终与用户意图一致，而不会闪现回退。
/// </para>
/// </summary>
public sealed class ScheduledTaskAutoStartService : IAutoStartService
{
    /// <summary>schtasks.exe 的执行入口，测试可替换以配置输出与退出码。</summary>
    internal interface ISchTasksRunner
    {
        /// <summary>异步执行 schtasks 命令并返回完整结果。</summary>
        Task<ProcessOutcome> RunAsync(CancellationToken cancellationToken, params string[] args);

        /// <summary>同步执行 schtasks 查询并返回完整结果。</summary>
        ProcessOutcome Run(params string[] args);
    }

    private readonly ILogService _log;
    private readonly string? _markerFile;
    private readonly ISchTasksRunner _runner;

    public ScheduledTaskAutoStartService(ILogService log, string? markerFile = null)
        : this(log, markerFile, SystemSchTasksRunner.Instance)
    {
    }

    /// <summary>供单元测试注入可配置输出与退出码的 schtasks 执行器。</summary>
    internal ScheduledTaskAutoStartService(ILogService log, string? markerFile, ISchTasksRunner runner)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _markerFile = markerFile;
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public string? LastError { get; private set; }

    public bool IsEnabled
    {
        get
        {
            // 只读一次标记文件：既用于取任务名，也作为查询失败时的兜底
            AutoStartMarker? marker = ReadMarker();
            string taskName = marker?.TaskName is { Length: > 0 } name ? name : AutoStartCommand.DefaultTaskName;
            TaskQuery query = QueryTaskState(taskName);

            // 能明确查询到时以实际状态为准；查询本身失败（通常是权限不足）才退回标记文件
            return query.Presence switch
            {
                TaskPresence.Exists => true,
                TaskPresence.Missing => false,
                _ => marker?.Enabled ?? false,
            };
        }
    }

    public async Task<bool> SetEnabledAsync(
        bool enabled,
        AutoStartCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        LastError = null;

        bool ok = enabled
            ? await CreateTaskAsync(command, cancellationToken).ConfigureAwait(false)
            : await DeleteTaskAsync(command, cancellationToken).ConfigureAwait(false);

        if (ok)
        {
            WriteMarker(new AutoStartMarker(enabled, command.TaskName));
            return true;
        }

        LastError ??= enabled
            ? "创建开机自启任务失败，请确认已同意管理员授权"
            : "取消开机自启失败，请确认已同意管理员授权";
        return false;
    }

    private async Task<bool> CreateTaskAsync(AutoStartCommand command, CancellationToken cancellationToken)
    {
        string action = string.IsNullOrWhiteSpace(command.Arguments)
            ? NetUtils.Quote(command.ExecutablePath)
            : $"{NetUtils.Quote(command.ExecutablePath)} {command.Arguments}";

        ProcessOutcome outcome = await _runner.RunAsync(
            cancellationToken,
            "/Create",
            "/TN", command.TaskName,
            "/TR", action,
            "/SC", "ONLOGON",
            "/RL", "HIGHEST",
            "/F").ConfigureAwait(false);

        int exitCode = outcome.ExitCode;
        if (exitCode == 0)
        {
            _log.Info($"已启用开机自启（计划任务 {command.TaskName}，最高权限）：{command.ExecutablePath}", "开机自启");
            return true;
        }

        LastError = exitCode < 0
            ? "无法启动 schtasks.exe，可能被安全软件拦截"
            : $"schtasks 创建任务失败（退出码 {exitCode}），通常表示未获得管理员权限";
        _log.Error(LastError, "开机自启");
        return false;
    }

    private async Task<bool> DeleteTaskAsync(AutoStartCommand command, CancellationToken cancellationToken)
    {
        ProcessOutcome deleteOutcome = await _runner.RunAsync(
            cancellationToken,
            "/Delete",
            "/TN", command.TaskName,
            "/F").ConfigureAwait(false);

        if (deleteOutcome.ExitCode == 0)
        {
            _log.Info("已取消开机自启", "开机自启");
            return true;
        }

        // 任务本来就不存在时同样视为成功；但只有查询明确判定「不存在」才算成功，
        // 查询因权限或计划任务服务故障失败时不能当成任务已删除。
        TaskQuery query = QueryTaskState(command.TaskName);
        if (query.Presence == TaskPresence.Missing)
        {
            _log.Info("已取消开机自启", "开机自启");
            return true;
        }

        LastError = DescribeDeleteFailure(deleteOutcome, query);
        _log.Error(LastError, "开机自启");
        return false;
    }

    /// <summary>查询计划任务的存在状态：存在、明确不存在或因权限/服务故障无法判断。</summary>
    private TaskQuery QueryTaskState(string taskName)
    {
        // 列出全部任务再按名称匹配：不依赖系统语言的「任务不存在」错误文本，
        // 也能区分「查询成功但列表里没有该任务」与「查询本身失败」。
        ProcessOutcome outcome = _runner.Run("/Query", "/FO", "CSV", "/NH");
        if (outcome.ExitCode != 0)
        {
            // 系统没有任何计划任务时可能返回非 0 并给出「没有任务」提示；其余失败无法判定存在性。
            if (IsNoTasksNotice(CombinedOutput(outcome)))
            {
                return new TaskQuery(TaskPresence.Missing, outcome.ExitCode, outcome.Diagnostic);
            }

            return new TaskQuery(TaskPresence.Unknown, outcome.ExitCode, outcome.Diagnostic);
        }

        return new TaskQuery(
            TaskListContains(outcome.StdOut, taskName) ? TaskPresence.Exists : TaskPresence.Missing,
            outcome.ExitCode,
            outcome.Diagnostic);
    }

    /// <summary>计划任务存在性查询的结论。</summary>
    private enum TaskPresence
    {
        /// <summary>查询明确显示任务不存在。</summary>
        Missing,

        /// <summary>查询明确显示任务存在。</summary>
        Exists,

        /// <summary>查询失败或被拒绝，无法判断。</summary>
        Unknown,
    }

    /// <summary>一次查询的结论、退出码与诊断摘要。</summary>
    private readonly record struct TaskQuery(TaskPresence Presence, int ExitCode, string Diagnostic);

    private static string CombinedOutput(ProcessOutcome outcome)
        => $"{outcome.StdOut}\n{outcome.StdErr}";

    /// <summary>
    /// 在全量任务列表（/FO CSV /NH）里按任务名查找。CSV 首列为带引号的任务路径，
    /// 如 <c>"\AutologinForDrcom"</c>；忽略根目录前缀与大小写。
    /// </summary>
    private static bool TaskListContains(string taskList, string taskName)
    {
        string target = taskName.Trim().TrimStart('\\');
        if (target.Length == 0)
        {
            return false;
        }

        foreach (string rawLine in taskList.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('"'))
            {
                continue;
            }

            int closingQuote = line.IndexOf('"', 1);
            if (closingQuote < 0)
            {
                continue;
            }

            string listedName = line[1..closingQuote].TrimStart('\\');
            if (string.Equals(listedName, target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判断查询成功但没有任务时返回的提示。</summary>
    private static bool IsNoTasksNotice(string output)
    {
        string[] markers =
        [
            "no scheduled tasks presently available",
            "there are no scheduled tasks",
            "no scheduled tasks",
            "没有计划任务",
            "没有可用的计划任务",
            "没有可显示的计划任务",
        ];
        return markers.Any(marker => output.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>生成删除失败原因：区分未获权限、服务故障与任务仍然存在。</summary>
    private static string DescribeDeleteFailure(ProcessOutcome deleteOutcome, TaskQuery query)
    {
        if (deleteOutcome.ExitCode < 0)
        {
            return "无法启动 schtasks.exe，可能被安全软件拦截";
        }

        string reason = $"schtasks 删除任务失败（退出码 {deleteOutcome.ExitCode}），通常表示未获得管理员权限";
        if (query.Presence == TaskPresence.Unknown)
        {
            string queryDetail = string.IsNullOrWhiteSpace(query.Diagnostic)
                ? "无错误输出"
                : query.Diagnostic;
            reason += $"；查询任务状态也失败（退出码 {query.ExitCode}：{queryDetail}）";
        }
        else if (query.Presence == TaskPresence.Exists)
        {
            reason += "；任务仍然存在";
        }

        return reason;
    }

    /// <summary>schtasks 命令超时。</summary>
    private const int SchTasksTimeoutMs = 10000;

    /// <summary>默认执行器：直接调用系统 schtasks.exe。</summary>
    private sealed class SystemSchTasksRunner : ISchTasksRunner
    {
        public static readonly SystemSchTasksRunner Instance = new();

        public Task<ProcessOutcome> RunAsync(CancellationToken cancellationToken, params string[] args)
            => ProcessRunner.RunAsync("schtasks.exe", args, SchTasksTimeoutMs, cancellationToken, ProcessRunner.SystemAnsiEncoding);

        public ProcessOutcome Run(params string[] args)
            => ProcessRunner.Run("schtasks.exe", args, SchTasksTimeoutMs, outputEncoding: ProcessRunner.SystemAnsiEncoding);
    }

    private AutoStartMarker? ReadMarker()
    {
        if (_markerFile is null)
        {
            return null;
        }

        try
        {
            return File.Exists(_markerFile)
                ? System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(_markerFile), AppJsonContext.Default.AutoStartMarker)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private void WriteMarker(AutoStartMarker marker)
    {
        if (_markerFile is null)
        {
            return;
        }

        try
        {
            string? directory = Path.GetDirectoryName(_markerFile);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(
                _markerFile,
                System.Text.Json.JsonSerializer.Serialize(marker, AppJsonContext.Default.AutoStartMarker));
        }
        catch
        {
            // 标记文件仅用于界面状态回显，失败不影响主流程
        }
    }
}
