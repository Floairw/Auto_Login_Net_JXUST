using AutoLoginNet.SniFix;

namespace AutoLoginNet.Tests;

/// <summary>
/// WinDivert 加固逻辑的测试：只覆盖不访问服务、注册表与原生 dll 的纯路径判断。
/// 真正的 sc qc / sc delete 需要管理员权限且会改动系统服务，放到手工验证。
/// </summary>
[TestClass]
public sealed class WinDivertDriverLoaderTests
{
    /// <summary>sc 输出里的镜像路径可能带 NT 前缀和整体引号，归一化后才是可用路径。</summary>
    [TestMethod]
    public void NormalizeServiceBinaryPath_StripsNtPrefixAndQuotes()
    {
        const string expected = @"C:\Program Files\AutoLoginNet\WinDivert64.sys";

        Assert.AreEqual(expected, WinDivertDriverLoader.NormalizeServiceBinaryPath(
            @"""\??\C:\Program Files\AutoLoginNet\WinDivert64.sys"""));
    }

    /// <summary>没有前缀时只做去空白，路径本身保持不变。</summary>
    [TestMethod]
    public void NormalizeServiceBinaryPath_KeepsPlainPath()
    {
        Assert.AreEqual(
            @"C:\App\WinDivert64.sys",
            WinDivertDriverLoader.NormalizeServiceBinaryPath(@"  C:\App\WinDivert64.sys  "));
    }

    /// <summary>本程序目录下的镜像路径才算自己的服务。</summary>
    [TestMethod]
    public void IsPathUnderDirectory_AcceptsOwnDirectory()
    {
        Assert.IsTrue(WinDivertDriverLoader.IsPathUnderDirectory(
            @"C:\App\WinDivert64.sys", @"C:\App"));
        Assert.IsTrue(WinDivertDriverLoader.IsPathUnderDirectory(
            @"C:\App\WinDivert64.sys", @"C:\App\"));
        Assert.IsTrue(WinDivertDriverLoader.IsPathUnderDirectory(
            @"C:\APP\WinDivert64.sys", @"c:\app"), "Windows 路径比较应忽略大小写");
    }

    /// <summary>同名前缀、父目录、其它盘符都不算本程序目录，避免误删别人的服务。</summary>
    [TestMethod]
    public void IsPathUnderDirectory_RejectsForeignDirectories()
    {
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(
            @"C:\App2\WinDivert64.sys", @"C:\App"), "不能按字符串前缀把 App2 当成 App");
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(
            @"C:\WinDivert64.sys", @"C:\App"));
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(
            @"D:\App\WinDivert64.sys", @"C:\App"));
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(
            @"C:\App", @"C:\App"), "目录本身不是镜像文件");
    }

    /// <summary>空值一律按「不属于」处理，让调用方走「只记录不删除」分支。</summary>
    [TestMethod]
    public void IsPathUnderDirectory_MissingInput_ReturnsFalse()
    {
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(null, @"C:\App"));
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(@"C:\App\x.sys", null));
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(" ", @"C:\App"));
        Assert.IsFalse(WinDivertDriverLoader.IsPathUnderDirectory(@"C:\App\x.sys", " "));
    }
}

/// <summary>
/// <see cref="WinDivertNative"/> 的 dll 解析目标计算：只验证名称匹配与路径拼接，不真正加载 dll。
/// </summary>
[TestClass]
public sealed class WinDivertNativeTests
{
    /// <summary>只有 WinDivert.dll 绑定到程序目录；其它库交回默认解析。</summary>
    [TestMethod]
    public void GetBundledLibraryPath_BindsWinDivertToBaseDirectory()
    {
        string expected = Path.Combine(AppContext.BaseDirectory, "WinDivert.dll");

        Assert.AreEqual(expected, WinDivertNative.GetBundledLibraryPath("WinDivert.dll"));
        Assert.AreEqual(expected, WinDivertNative.GetBundledLibraryPath("windivert.DLL"));
        Assert.IsNull(WinDivertNative.GetBundledLibraryPath("WinDivert64.sys"));
        Assert.IsNull(WinDivertNative.GetBundledLibraryPath("other.dll"));
    }
}
