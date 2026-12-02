using System.Text.RegularExpressions;

namespace AutoLoginNet.Updates;

/// <summary>
/// 程序版本比较。
/// <para>
/// 忽略 <c>v</c> 前缀与 <c>.dev</c> 之类的标签，只比较前四段数字（与 MSI 的 ProductVersion 规则一致）。
/// </para>
/// </summary>
public static class VersionComparer
{
    /// <summary>版本开头的数字段，最多四段；<c>2.2.0.4.dev</c> 取到 <c>2.2.0.4</c>。</summary>
    private static readonly Regex NumericPrefix = new(
        @"^(\d+(?:\.\d+){0,3})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// 比较两个版本号。
    /// <para>
    /// <paramref name="latest"/> 比 <paramref name="current"/> 新时返回大于 0，相同返回 0，更旧返回小于 0；
    /// 任一版本号无法解析时返回 <c>null</c>（调用方应按「无法比较」处理）。
    /// </para>
    /// </summary>
    public static int? Compare(string current, string latest)
    {
        int[]? left = Parse(current);
        int[]? right = Parse(latest);
        if (left is null || right is null)
        {
            return null;
        }

        for (int i = 0; i < 4; i++)
        {
            int a = i < left.Length ? left[i] : 0;
            int b = i < right.Length ? right[i] : 0;
            if (a != b)
            {
                return a < b ? 1 : -1;
            }
        }

        return 0;
    }

    /// <summary>版本号能否解析（用于从发布列表里跳过无法识别的标签）。</summary>
    public static bool IsValid(string? version) => Parse(version) is not null;

    /// <summary>把版本字符串解析成数字段；无法解析时返回 <c>null</c>。</summary>
    private static int[]? Parse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        string text = version.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        Match match = NumericPrefix.Match(text);
        if (!match.Success)
        {
            return null;
        }

        string[] parts = match.Groups[1].Value.Split('.');
        var numbers = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out numbers[i]))
            {
                return null;
            }
        }

        return numbers;
    }
}
