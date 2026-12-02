namespace AutoLoginNet.Updates;

/// <summary>更新通道。</summary>
public enum UpdateChannel
{
    /// <summary>只检查正式版（GitHub 的 <c>releases/latest</c>）。</summary>
    Stable = 0,

    /// <summary>包含预发布，跳过草稿后取版本号最高的发布。</summary>
    Beta = 1,
}

/// <summary>更新通道与配置文件字符串值之间的转换。</summary>
public static class UpdateChannelParser
{
    /// <summary>解析配置值；空值或非法值一律回退 <see cref="UpdateChannel.Stable"/>。</summary>
    public static UpdateChannel Parse(string? value)
        => string.Equals(value?.Trim(), "beta", StringComparison.OrdinalIgnoreCase)
            ? UpdateChannel.Beta
            : UpdateChannel.Stable;

    /// <summary>转成写入配置文件的值（<c>stable</c> / <c>beta</c>）。</summary>
    public static string ToValue(UpdateChannel channel)
        => channel == UpdateChannel.Beta ? "beta" : "stable";
}
