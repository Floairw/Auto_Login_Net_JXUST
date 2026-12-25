namespace AutoLoginNet.Presentation.Cli;

/// <summary>命令行参数解析。</summary>
public static class CommandLineParser
{
    /// <summary>登录参数。</summary>
    public const string LoginArgument = "--login";

    /// <summary>注销参数。</summary>
    public const string LogoutArgument = "--logout";

    /// <summary>状态查询参数。</summary>
    public const string StatusArgument = "--status";

    /// <summary>诊断参数。</summary>
    public const string DiagnoseArgument = "--diagnose";

    /// <summary>
    /// 从命令行参数中识别模式；同时给出多个时按「登录 &gt; 注销 &gt; 状态 &gt; 诊断」优先。
    /// </summary>
    /// <param name="arguments">原始命令行参数；<see langword="null"/> 或空序列视为未指定模式。</param>
    /// <returns>识别出的模式；没有匹配项时为 <see cref="CommandLineMode.None"/>。</returns>
    public static CommandLineMode Parse(IEnumerable<string>? arguments)
    {
        if (arguments is null)
        {
            return CommandLineMode.None;
        }

        var set = new HashSet<string>(
            arguments.Select(argument => argument.Trim().ToLowerInvariant()),
            StringComparer.Ordinal);

        if (set.Contains(LoginArgument))
        {
            return CommandLineMode.Login;
        }

        if (set.Contains(LogoutArgument))
        {
            return CommandLineMode.Logout;
        }

        if (set.Contains(StatusArgument))
        {
            return CommandLineMode.Status;
        }

        return set.Contains(DiagnoseArgument) ? CommandLineMode.Diagnose : CommandLineMode.None;
    }
}
