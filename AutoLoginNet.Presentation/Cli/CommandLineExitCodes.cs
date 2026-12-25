using AutoLoginNet.Auth;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;

namespace AutoLoginNet.Presentation.Cli;

/// <summary>命令行模式的进程退出码。</summary>
public static class CommandLineExitCodes
{
    /// <summary>操作成功。</summary>
    public const int Success = 0;

    /// <summary>操作失败。</summary>
    public const int Failure = 1;

    /// <summary>无法完成：没有已保存的凭据。</summary>
    public const int NoSavedCredential = 2;

    /// <summary>登录：成功或账号已在线返回 0，其余返回 1。</summary>
    /// <param name="result">登录结果。</param>
    /// <returns>进程退出码。</returns>
    public static int ForLogin(LoginResult result) => result.IsSuccess ? Success : Failure;

    /// <summary>注销：成功或本来就不在线返回 0，其余返回 1。</summary>
    /// <param name="result">注销结果。</param>
    /// <returns>进程退出码。</returns>
    public static int ForLogout(LogoutResult result)
        => result.IsSuccess || result.Status == LogoutStatus.NotOnline ? Success : Failure;

    /// <summary>状态：校园网或外网任一探测可达返回 0，都不可达返回 1。</summary>
    /// <param name="snapshot">网络探测快照。</param>
    /// <returns>进程退出码。</returns>
    public static int ForStatus(NetworkSnapshot snapshot)
        => snapshot.Campus.Reachable || snapshot.External.Reachable ? Success : Failure;

    /// <summary>诊断：诊断包生成成功返回 0，否则返回 1。</summary>
    /// <param name="result">诊断包导出结果。</param>
    /// <returns>进程退出码。</returns>
    public static int ForDiagnose(DiagnosticsBundleResult result)
        => result.Succeeded ? Success : Failure;
}
