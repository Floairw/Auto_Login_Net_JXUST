using System.Diagnostics;
using System.Text;

namespace AutoLoginNet.Processes;

/// <summary>外部进程执行结果。</summary>
/// <param name="ExitCode">退出码；进程无法启动或超时为 -1。</param>
/// <param name="StdOut">标准输出。</param>
/// <param name="StdErr">标准错误。</param>
public readonly record struct ProcessOutcome(int ExitCode, string StdOut, string StdErr)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>
    /// 失败原因的一行摘要：优先取标准错误，为空时回退到标准输出。
    /// <para>
    /// 必须回退——netsh 把错误信息写在标准输出上（实测 <c>netsh interface ipv4 show bogus</c>
    /// 退出码 1、stderr 为 0 字节），只看 stderr 会让每条失败日志都退化成「(无输出)」，
    /// 排查时无从下手。
    /// </para>
    /// </summary>
    public string Diagnostic => OutputText.FirstLine(string.IsNullOrWhiteSpace(StdErr) ? StdOut : StdErr);
}

/// <summary>
/// 进程执行辅助。集中处理超时、编码与输出读取，
/// 避免各处重复实现并防止因管道写满导致的死锁。
/// </summary>
public static class ProcessRunner
{
    /// <summary>
    /// 系统 ANSI 代码页（中文 Windows 为 GBK）；只有明确按 ANSI 输出的旧工具才需要显式传入。
    /// </summary>
    internal static Encoding SystemAnsiEncoding { get; } = GetSystemAnsiEncoding();

    /// <summary>执行并捕获输出。</summary>
    /// <param name="outputEncoding">
    /// 子进程输出的解码方式；默认 UTF-8。Windows 11 的 netsh、sc 实测按 UTF-8 输出中文，
    /// 不能按控制台代码页猜测；仍按系统 ANSI 输出的旧工具（如 schtasks）由调用方显式传入
    /// <see cref="SystemAnsiEncoding"/>。
    /// </param>
    public static Task<ProcessOutcome> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMs = 10000,
        CancellationToken cancellationToken = default,
        Encoding? outputEncoding = null)
        => RunAsync(fileName, arguments, timeoutMs, cancellationToken, outputEncoding, environment: null);

    /// <summary>
    /// 同步执行并捕获输出，语义与 <c>RunAsync</c> 完全一致。
    /// <para>
    /// 供本身是同步签名的底层工具调用（sc、schtasks 等）：内部所有等待都带
    /// <c>ConfigureAwait(false)</c>，因此不会在 UI 线程上造成死锁。
    /// </para>
    /// </summary>
    public static ProcessOutcome Run(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMs = 10000,
        CancellationToken cancellationToken = default,
        Encoding? outputEncoding = null)
        => RunAsync(fileName, arguments, timeoutMs, cancellationToken, outputEncoding, environment: null)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();

    /// <summary>
    /// 执行并捕获输出，同时把 <paramref name="environment"/> 作为子进程环境变量注入。
    /// <para>
    /// 参数走环境变量的目的是让脚本正文保持固定：命令行里不出现任何外部数据，
    /// 从机制上消除拼接与转义问题。
    /// </para>
    /// </summary>
    private static async Task<ProcessOutcome> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMs,
        CancellationToken cancellationToken,
        Encoding? outputEncoding,
        IReadOnlyDictionary<string, string>? environment)
    {
        Encoding encoding = outputEncoding ?? Encoding.UTF8;
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = encoding,
                StandardErrorEncoding = encoding,
            };

            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            if (environment is not null)
            {
                foreach (KeyValuePair<string, string> pair in environment)
                {
                    startInfo.Environment[pair.Key] = pair.Value;
                }
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new ProcessOutcome(-1, string.Empty, $"无法启动 {fileName}");
            }

            // 异步读取，避免子进程因输出缓冲写满而阻塞
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeout = new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);

                // 进程已被终止，但两个读取任务还挂在管道上：不等它们收尾会留下未观察的任务异常，
                // 进程对象释放后读取还可能抛 ObjectDisposedException。
                await ObserveReadingTasksAsync(stdoutTask, stderrTask).ConfigureAwait(false);

                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                return new ProcessOutcome(-1, string.Empty, $"{fileName} 执行超过 {timeoutMs} ms 未结束");
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            return new ProcessOutcome(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProcessOutcome(-1, string.Empty, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>执行 PowerShell 命令并返回标准输出。</summary>
    public static async Task<string?> RunPowerShellAsync(
        string command,
        int timeoutMs = 15000,
        CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command },
            timeoutMs,
            cancellationToken,
            outputEncoding: Encoding.UTF8).ConfigureAwait(false);

        return outcome.Succeeded ? outcome.StdOut : null;
    }

    /// <summary>
    /// 执行固定的 PowerShell 脚本，参数经 <paramref name="environment"/> 以环境变量传入（脚本内用 $env:NAME 读取）。
    /// <para>
    /// 与 <see cref="RunPowerShellAsync"/> 的编码、超时与取消语义一致：输出按 UTF-8 解码，失败返回 null。
    /// </para>
    /// </summary>
    public static async Task<string?> RunPowerShellScriptAsync(
        string script,
        IReadOnlyDictionary<string, string> environment,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var outcome = await RunAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script },
            timeoutMs,
            cancellationToken,
            Encoding.UTF8,
            environment).ConfigureAwait(false);

        return outcome.Succeeded ? outcome.StdOut : null;
    }

    /// <summary>终止进程后等读取任务收尾；被终止进程的管道读取异常没有诊断价值，直接吞掉。</summary>
    private static async Task ObserveReadingTasksAsync(Task<string> stdout, Task<string> stderr)
    {
        try
        {
            await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // 读取任务以异常结束属于终止后的预期情况
        }
    }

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

    private static Encoding GetSystemAnsiEncoding()
    {
        EncodingCompatibility.EnsureRegistered();

        try
        {
            // 注册 CodePages 后 GetEncoding(0) 才可取到系统 ANSI 代码页（中文系统为 936）。
            // schtasks 等旧工具仍按该代码页输出，需由对应调用方显式指定。
            return Encoding.GetEncoding(0);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }
}
