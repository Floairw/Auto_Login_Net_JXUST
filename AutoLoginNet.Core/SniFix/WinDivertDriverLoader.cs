using AutoLoginNet.Diagnostics;
using AutoLoginNet.Processes;

namespace AutoLoginNet.SniFix;

/// <summary>
/// WinDivert 驱动加载失败时的诊断与自愈。
/// <para>
/// 实测两类失败，返回的错误码都很有迷惑性：
/// </para>
/// <list type="bullet">
/// <item>
/// <c>2 (ERROR_FILE_NOT_FOUND)</c>：系统里已有同名 <c>WinDivert</c> 服务，但它的驱动文件已被删除
/// （常见于卸载某个同样用 WinDivert 的加速器之后）。此时驱动根本没机会加载。
/// </item>
/// <item>
/// <c>1450 (ERROR_NO_SYSTEM_RESOURCES)</c>：并不是真的资源不足，而是安全软件（实测火绒）拦截了
/// 驱动加载。这种情况只能由用户手动放行，程序无法绕过。
/// </item>
/// </list>
/// </summary>
public static class WinDivertDriverLoader
{
    /// <summary>驱动服务名，与 WinDivert 内部使用的一致。</summary>
    public const string ServiceName = "WinDivert";

    /// <summary>驱动文件名：随程序分发，位于程序目录。</summary>
    public const string DriverFileName = "WinDivert64.sys";

    /// <summary>sc qc 的查询结果：服务不存在、存在但配置读不到、读到配置。</summary>
    private enum ServiceQueryOutcome
    {
        NotFound,
        Unreadable,
        Found,
    }

    /// <summary>
    /// 加载失败后的自愈尝试：清理指向缺失文件的同名服务。
    /// 只有确认服务存在、驱动文件确实不存在，且镜像路径位于本程序目录时才会删除，
    /// 避免误伤其它加速器安装的 WinDivert。
    /// </summary>
    /// <returns>执行了清理并建议重试时返回 true。</returns>
    public static bool TryCleanupStaleService(ILogService log)
    {
        ArgumentNullException.ThrowIfNull(log);

        try
        {
            ServiceQueryOutcome outcome = QueryServiceBinaryPath(out string? binaryPath);
            if (outcome == ServiceQueryOutcome.NotFound)
            {
                // 服务不存在，没什么可清理的
                return false;
            }

            if (outcome == ServiceQueryOutcome.Unreadable
                || binaryPath is null
                || string.IsNullOrWhiteSpace(binaryPath))
            {
                // 读不到镜像路径就无法确认服务归属，宁可保留也不误删
                log.Warn(
                    $"检测到 {ServiceName} 服务，但读不到它的 BINARY_PATH_NAME，跳过清理",
                    "SNI修复");
                return false;
            }

            string driverPath = NormalizeServiceBinaryPath(binaryPath);
            if (File.Exists(driverPath))
            {
                // 驱动文件在，说明是别的原因失败，不要动这个服务
                return false;
            }

            if (!IsPathUnderDirectory(driverPath, AppContext.BaseDirectory))
            {
                // 同名服务可能由其它加速器安装，只提示不删除
                log.Warn(
                    $"检测到残留的 {ServiceName} 服务，但驱动路径不在本程序目录（{driverPath}），跳过清理",
                    "SNI修复");
                return false;
            }

            log.Warn(
                $"检测到残留的 {ServiceName} 服务（驱动文件不存在：{driverPath}），尝试清理",
                "SNI修复");

            if (!RunSc("delete", ServiceName))
            {
                return false;
            }

            log.Info($"已清理残留的 {ServiceName} 服务", "SNI修复");
            return true;
        }
        catch (Exception ex)
        {
            log.Warn($"清理残留驱动服务时出错：{ex.Message}", "SNI修复");
            return false;
        }
    }

    /// <summary>把加载失败的错误码翻译成用户能照做的说明。</summary>
    public static string DescribeFailure(int errorCode)
        => errorCode switch
        {
            2 => "系统里存在残留的 WinDivert 服务，但驱动文件已丢失；程序会尝试清理后重试，仍失败请手动执行 sc delete WinDivert。",
            5 => "加载驱动被拒绝（需要管理员权限）。请以管理员身份运行本程序。",
            1450 => "驱动被安全软件拦截（实测火绒会拦，返回的「资源不足」是幌子）。请把程序目录下的 "
                + "WinDivert64.sys、WinDivert.dll 与本程序加入安全软件信任区，并允许驱动加载后重试。",
            577 => "驱动签名校验失败。请确认程序目录下的 WinDivert64.sys 未被修改。",
            _ => $"驱动加载失败（错误码 {errorCode}）。",
        };

    /// <summary>
    /// 查询驱动文件与 WinDivert 服务的真实状态。
    /// <para>
    /// 只判断文件存在会漏掉最常见的一类故障：安全软件允许文件落地，却拦住了服务安装或驱动加载，
    /// 此时文件在、协议伪装层却起不来。因此这里再用 sc query 确认服务的安装与运行状态。
    /// </para>
    /// </summary>
    public static SniDriverStatus QueryDriverStatus()
    {
        string driverPath = Path.Combine(AppContext.BaseDirectory, DriverFileName);
        bool fileExists = File.Exists(driverPath);

        ProcessOutcome outcome = ProcessRunner.Run("sc.exe", new[] { "query", ServiceName }, ScTimeoutMs);
        string output = outcome.StdOut + outcome.StdErr;

        if (outcome.Succeeded)
        {
            // 中文系统的 sc 会把状态括注成「正在运行」，英文与中文两种写法都要认
            bool running = output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase)
                || output.Contains("正在运行", StringComparison.Ordinal);
            return new SniDriverStatus(fileExists, ServiceInstalled: true, ServiceRunning: running);
        }

        // 1060 是「指定的服务未安装」，属于正常缺失，不算查询失败
        if (output.Contains("1060", StringComparison.Ordinal))
        {
            return new SniDriverStatus(fileExists, ServiceInstalled: false, ServiceRunning: false,
                "系统里没有该服务（错误 1060）");
        }

        string reason = string.IsNullOrWhiteSpace(outcome.Diagnostic)
            ? $"sc query 失败（退出码 {outcome.ExitCode}）"
            : $"sc query 失败（退出码 {outcome.ExitCode}）：{outcome.Diagnostic}";
        return new SniDriverStatus(fileExists, ServiceInstalled: false, ServiceRunning: false, reason);
    }

    /// <summary>查询服务配置并取 BINARY_PATH_NAME，同时区分「服务不存在」与「读不到配置」。</summary>
    private static ServiceQueryOutcome QueryServiceBinaryPath(out string? binaryPath)
    {
        binaryPath = null;

        if (!RunScCore(new[] { "qc", ServiceName }, out string output))
        {
            // 1060（指定的服务未安装）是正常情况；其余失败说明配置读不到
            return output.Contains("1060", StringComparison.Ordinal)
                ? ServiceQueryOutcome.NotFound
                : ServiceQueryOutcome.Unreadable;
        }

        foreach (string line in output.Split('\n'))
        {
            int index = line.IndexOf("BINARY_PATH_NAME", StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            int colon = line.IndexOf(':', index);
            if (colon < 0)
            {
                continue;
            }

            string value = line[(colon + 1)..].Trim();
            if (value.Length > 0)
            {
                binaryPath = value;
                return ServiceQueryOutcome.Found;
            }
        }

        return ServiceQueryOutcome.Unreadable;
    }

    /// <summary>
    /// 把 sc 输出的镜像路径还原成系统路径：去掉成对引号与 \??\ 前缀，再展开环境变量。
    /// </summary>
    internal static string NormalizeServiceBinaryPath(string binaryPath)
    {
        string path = binaryPath.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
        {
            path = path[1..^1].Trim();
        }

        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            path = path[4..];
        }

        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>
    /// 判断服务镜像路径是否落在指定目录内（Windows 路径大小写不敏感）。
    /// <para>
    /// 纯路径比较，不访问文件系统：非法路径直接返回 false；
    /// 前缀按「目录 + 分隔符」比较，避免 C:\App2 被误判为在 C:\App 下。
    /// </para>
    /// </summary>
    internal static bool IsPathUnderDirectory(string? filePath, string? directory)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            string candidate = Path.GetFullPath(filePath);
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (root.Length == 0)
            {
                return false;
            }

            string prefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            return candidate.Length > prefix.Length
                && candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>执行 sc 命令，成功返回 true。</summary>
    private static bool RunSc(params string[] arguments)
        => RunScCore(arguments, out _);

    /// <summary>sc 命令超时。</summary>
    private const int ScTimeoutMs = 3000;

    /// <summary>
    /// 执行 sc.exe，<paramref name="output"/> 为合并后的 stdout + stderr。
    /// <para>
    /// 超时、终止与读流收尾统一交给 <see cref="ProcessRunner.Run"/> 处理，
    /// 这里只把两路输出拼起来并按退出码判定成败。
    /// </para>
    /// </summary>
    private static bool RunScCore(IReadOnlyList<string> arguments, out string output)
    {
        ProcessOutcome outcome = ProcessRunner.Run("sc.exe", arguments, ScTimeoutMs);
        output = outcome.StdOut + outcome.StdErr;
        return outcome.Succeeded;
    }
}
