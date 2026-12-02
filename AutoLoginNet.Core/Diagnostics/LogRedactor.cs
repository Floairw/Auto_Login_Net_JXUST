using System.Text.RegularExpressions;

namespace AutoLoginNet.Diagnostics;

/// <summary>
/// 日志脱敏。密码、口令类字段一律替换为 ***，避免任何凭据进入日志文件。
/// <para>
/// 单条正则即可覆盖表单（<c>key=value</c>）、URL 查询串与 JSON（<c>"key":"value"</c>）三种形态，
/// 键名与分隔符原样保留、成对引号补回，因此输出仍然是合法的键值文本，JSON 也仍然可以被解析。
/// </para>
/// </summary>
public static partial class LogRedactor
{
    private const string Mask = "***";

    /// <summary>需要脱敏的字段名（不区分大小写、按整词匹配）。</summary>
    private const string SecretKeys =
        "user_password|password|passwd|pwd|upass|token|access_token|refresh_token|secret|credential";

    /// <summary>对消息做脱敏处理；null 或空返回空字符串。</summary>
    public static string Redact(string? message)
        => string.IsNullOrEmpty(message) ? string.Empty : SecretRegex().Replace(message, MaskValue);

    /// <summary>
    /// 账号脱敏：只保留前 2 位与末 1 位，带运营商后缀（如 <c>@cmcc</c>）时保留后缀。
    /// 完整学号同样属于个人信息，与密码一样不应进入日志。
    /// </summary>
    /// <param name="account">完整账号；null 或空返回 <c>***</c>。</param>
    public static string RedactAccount(string? account)
    {
        if (string.IsNullOrEmpty(account))
        {
            return Mask;
        }

        // 账号过短时首尾都取不到可保留的信息，整体遮挡
        if (account.Length <= 4)
        {
            return Mask;
        }

        int suffixIndex = account.IndexOf('@', StringComparison.Ordinal);
        string suffix = suffixIndex >= 0 ? account[suffixIndex..] : string.Empty;
        string name = suffixIndex >= 0 ? account[..suffixIndex] : account;

        // 名字部分过短时无法做「前 2 后 1」，保留后缀便于排查运营商
        if (name.Length <= 3)
        {
            return Mask + suffix;
        }

        return string.Concat(name.AsSpan(0, 2), Mask, name.AsSpan(name.Length - 1), suffix);
    }

    /// <summary>把匹配到的值替换为 ***，键名、分隔符与成对的引号原样保留。</summary>
    private static string MaskValue(Match match)
    {
        string prefix = match.Groups["key"].Value + match.Groups["sep"].Value;
        string value = match.Groups["value"].Value;

        // 值带引号时必须补回同类引号：否则 {"password":"abc"} 会变成 {"password":***，JSON 直接损坏
        if (value.Length >= 4
            && value.StartsWith("\\\"", StringComparison.Ordinal)
            && value.EndsWith("\\\"", StringComparison.Ordinal))
        {
            return prefix + "\\\"" + Mask + "\\\"";
        }

        if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
        {
            return prefix + "\"" + Mask + "\"";
        }

        if (value.Length >= 2 && value.StartsWith('\'') && value.EndsWith('\''))
        {
            return prefix + "'" + Mask + "'";
        }

        return prefix + Mask;
    }

    // 说明：
    //   key   —— 字段名（允许被 ' 或 " 包裹；也允许 JSON 转义后的 \"key\" 形式）
    //   sep   —— 分隔符 = 或 :，可带空格；不含分隔符的纯单词（如 topsecret）不会命中
    //   value —— 优先匹配带引号的整体，否则匹配到 & 空白 , 或右花括号为止；
    //            分号不终止，宁可多遮一段，也不让 user_password=abc;def 只遮住 abc；
    //            单独捕获值才能判断引号种类，遮盖后补回同一对引号
    [GeneratedRegex(
        $@"(?<key>\\?['""]?(?:\b(?:{SecretKeys})\b)(?:\\?['""])?)(?<sep>\s*[:=]\s*)(?<value>""[^""]*""|'[^']*'|[^&\s,}}]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretRegex();
}
