// 进程执行实现已统一迁移到 AutoLoginNet.Core（命名空间 AutoLoginNet.Processes）。
// ProcessOutcome 随之迁到 Core，用全局别名保证 Windows 项目内既有调用点无需改动。
global using ProcessOutcome = AutoLoginNet.Processes.ProcessOutcome;

using System.Text;
using CoreProcessRunner = AutoLoginNet.Processes.ProcessRunner;

namespace AutoLoginNet.Windows;

/// <summary>
/// 进程执行辅助（Windows 层入口）。
/// <para>
/// 具体实现见 <see cref="AutoLoginNet.Processes.ProcessRunner"/>：这里只做转发，
/// 保留原有的类型名与签名，使 Windows 层既有调用点零改动。
/// </para>
/// </summary>
public static class ProcessRunner
{
    /// <summary>执行并捕获输出。</summary>
    /// <param name="outputEncoding">
    /// 子进程输出的解码方式。netsh 等原生工具按控制台 OEM 代码页输出（中文系统为 GBK），
    /// 而 PowerShell 在被重定向时按 UTF-8 输出——两者混用会导致中文变成乱码，
    /// 因此必须由调用方显式指定。
    /// </param>
    public static Task<ProcessOutcome> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMs = 10000,
        CancellationToken cancellationToken = default,
        Encoding? outputEncoding = null)
        => CoreProcessRunner.RunAsync(fileName, arguments, timeoutMs, cancellationToken, outputEncoding);

    /// <summary>执行 PowerShell 命令并返回标准输出。</summary>
    public static Task<string?> RunPowerShellAsync(
        string command,
        int timeoutMs = 15000,
        CancellationToken cancellationToken = default)
        => CoreProcessRunner.RunPowerShellAsync(command, timeoutMs, cancellationToken);

    /// <summary>
    /// 执行固定的 PowerShell 脚本，参数经 <paramref name="environment"/> 以环境变量传入（脚本内用 $env:NAME 读取）。
    /// <para>
    /// 与 <see cref="RunPowerShellAsync"/> 的编码、超时与取消语义一致：输出按 UTF-8 解码，失败返回 null。
    /// </para>
    /// </summary>
    public static Task<string?> RunPowerShellScriptAsync(
        string script,
        IReadOnlyDictionary<string, string> environment,
        int timeoutMs,
        CancellationToken cancellationToken = default)
        => CoreProcessRunner.RunPowerShellScriptAsync(script, environment, timeoutMs, cancellationToken);
}
