namespace AutoLoginNet.Configuration;

/// <summary>配置加载失败时的体检报告构造：把具体失败原因作为错误级问题展示。</summary>
public static class ConfigLoadReport
{
    /// <summary>构造只包含一条加载失败问题的报告。</summary>
    /// <param name="fileName">失败的文件名；整体加载失败时为 null。</param>
    /// <param name="message">具体失败说明。</param>
    public static ConfigCheckReport Create(string? fileName, string message)
        => Create(ConfigCheckReport.Empty, fileName, message);

    /// <summary>把加载失败问题排在体检问题之前，保证界面优先展示真正导致回退的原因。</summary>
    /// <param name="validation">本次读取得到的体检结果。</param>
    /// <param name="fileName">失败的文件名；整体加载失败时为 null。</param>
    /// <param name="message">具体失败说明。</param>
    public static ConfigCheckReport Create(ConfigCheckReport validation, string? fileName, string message)
    {
        ArgumentNullException.ThrowIfNull(validation);

        var issues = new List<ConfigIssue>(validation.Issues.Count + 1)
        {
            new(fileName ?? "配置", "load", $"读取配置文件失败：{message}", ConfigIssueSeverity.Error),
        };
        issues.AddRange(validation.Issues);
        return new ConfigCheckReport(issues);
    }
}
