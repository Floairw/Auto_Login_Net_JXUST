using System.Diagnostics;
using AutoLoginNet.Diagnostics;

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

    /// <summary>
    /// 加载失败后的自愈尝试：清理指向缺失文件的同名服务。
    /// 只有确认服务存在且其驱动文件确实不存在时才会删除，避免误伤正常安装的 WinDivert。
    /// </summary>
    /// <returns>执行了清理并建议重试时返回 true。</returns>
    public static bool TryCleanupStaleService(ILogService log)
    {
        ArgumentNullException.ThrowIfNull(log);

        try
        {
            if (!TryQueryService(out string? binaryPath) || binaryPath is null)
            {
                // 服务不存在，没什么可清理的
                return false;
            }

            string driverPath = NormalizeBinaryPath(binaryPath);
            if (File.Exists(driverPath))
            {
                // 驱动文件在，说明是别的原因失败，不要动这个服务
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

    /// <summary>查询服务配置，取到 BINARY_PATH_NAME；服务不存在时返回 false。</summary>
    private static bool TryQueryService(out string? binaryPath)
    {
        binaryPath = null;

        // 非零退出码或 1060（指定的服务未安装）都说明取不到配置
        if (!RunScCore($"qc {ServiceName}", out string output)
            || output.Contains("1060", StringComparison.Ordinal))
        {
            return false;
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
                return true;
            }
        }

        return false;
    }

    /// <summary>sc 输出里驱动路径常带 \??\ 前缀，去掉后才能用 File.Exists 判断。</summary>
    private static string NormalizeBinaryPath(string binaryPath)
    {
        string path = binaryPath.Trim();
        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            path = path[4..];
        }

        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>执行 sc 命令，成功返回 true。</summary>
    private static bool RunSc(params string[] arguments)
        => RunScCore(string.Join(' ', arguments), out _);

    /// <summary>sc 命令超时。</summary>
    private const int ScTimeoutMs = 3000;

    /// <summary>sc 进程被终止后等待读流收尾的上限：管道已随进程关闭，不必久等。</summary>
    private const int KilledDrainTimeoutMs = 500;

    /// <summary>
    /// 执行 sc.exe，<paramref name="output"/> 为合并后的 stdout + stderr。
    /// <para>
    /// 两路输出必须并行异步读取：只重定向不读，子进程写满 4KB 管道缓冲后会永久挂住；
    /// 而先 <c>ReadToEnd</c> 再 <c>WaitForExit</c> 会让超时形同虚设——sc 卡住时调用线程一起卡住。
    /// </para>
    /// </summary>
    private static bool RunScCore(string arguments, out string output)
    {
        output = string.Empty;

        try
        {
            var startInfo = new ProcessStartInfo("sc.exe", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(ScTimeoutMs))
            {
                TryKill(process);

                // 进程已终止，但两路读流任务可能仍在跑：必须等它们收尾再返回，
                // 否则 using 释放 Process 后读任务上的异常无人观察。
                WaitReadTasks(KilledDrainTimeoutMs, stdout, stderr);
                return false;
            }

            // 进程已退出、管道写端已关闭，读取任务会很快结束；仍设上限防止异常情况下卡住
            WaitReadTasks(ScTimeoutMs, stdout, stderr);

            output = (stdout.IsCompletedSuccessfully ? stdout.Result : string.Empty)
                + (stderr.IsCompletedSuccessfully ? stderr.Result : string.Empty);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>等待读流任务收尾；读取失败按空输出处理，异常在这里观察掉，不再上抛。</summary>
    private static void WaitReadTasks(int timeoutMs, params Task<string>[] readers)
    {
        try
        {
            Task.WaitAll(readers, timeoutMs);
        }
        catch (AggregateException)
        {
            // 读取失败按空输出处理，不影响退出码判定
        }

        // 统一挂一个只观察异常的续体：哪怕读任务在等待超时之后才以异常结束，也不会成为未观察异常
        foreach (Task<string> reader in readers)
        {
            _ = reader.ContinueWith(
                static task => { _ = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>超时后终止 sc 进程；进程可能已自行退出，失败无影响。</summary>
    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 忽略终止失败
        }
    }
}
