namespace AutoLoginNet.Presentation.Services;

/// <summary>重新加载配置的结果：失败时保留当前生效的配置，并把原因交给界面展示。</summary>
public sealed class ReloadOptionsResult
{
    private ReloadOptionsResult(bool succeeded, string? errorMessage)
    {
        Succeeded = succeeded;
        ErrorMessage = errorMessage;
    }

    /// <summary>重新加载成功，新配置已生效。</summary>
    public static ReloadOptionsResult Success { get; } = new(true, null);

    /// <summary>重新加载失败：当前生效的配置未被改动。</summary>
    /// <param name="errorMessage">给界面展示的失败原因。</param>
    public static ReloadOptionsResult Fail(string errorMessage) => new(false, errorMessage);

    /// <summary>是否加载成功并已应用到运行配置。</summary>
    public bool Succeeded { get; }

    /// <summary>失败时给界面展示的说明；成功时为 null。</summary>
    public string? ErrorMessage { get; }
}
