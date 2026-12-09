using System.IO;

namespace AutoLoginNet.Tests;

/// <summary>
/// 架构门禁：防止分层回退与“上帝类”继续膨胀。
/// 只读取源码文件，不加载 WinUI 程序集。
/// </summary>
[TestClass]
public sealed class ArchitectureTests
{
    [TestMethod]
    public void PresentationSources_DoNotReferenceWinUI()
    {
        string root = FindRepositoryRoot();
        string directory = Path.Combine(root, "AutoLoginNet.Presentation");
        string[] offenders = Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(path => File.ReadAllLines(path).Any(line =>
                line.TrimStart().StartsWith("using Microsoft.UI", StringComparison.Ordinal)
                || line.TrimStart().StartsWith("using Windows.UI", StringComparison.Ordinal)))
            .ToArray();

        Assert.AreEqual(0, offenders.Length, $"Presentation 不得引用 WinUI：{string.Join(", ", offenders)}");
    }

    [TestMethod]
    public void OversizedSources_DoNotGrowBeyondBudget()
    {
        string root = FindRepositoryRoot();
        var budgets = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["AutoLoginNet.Presentation/ViewModels/NetworkToolsViewModel.cs"] = 400,
            ["AutoLoginNet.Presentation/ViewModels/AdapterToolsViewModel.cs"] = 450,
            ["AutoLoginNet.Presentation/ViewModels/DnsToolsViewModel.cs"] = 420,
            ["AutoLoginNet.Presentation/ViewModels/SniFixViewModel.cs"] = 500,
            ["AutoLoginNet.Presentation/ViewModels/HostsToolsViewModel.cs"] = 320,
            ["AutoLoginNet.Presentation/ViewModels/SettingsViewModel.cs"] = 750,
            ["AutoLoginNet.App/MainWindow.xaml.cs"] = 800,
            ["AutoLoginNet.App/AppServices.cs"] = 650,
        };

        foreach ((string relative, int budget) in budgets)
        {
            string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.IsTrue(File.Exists(path), $"找不到架构门禁文件：{relative}");
            int lines = File.ReadAllLines(path).Length;
            Assert.IsTrue(lines <= budget, $"{relative} 已 {lines} 行，超过上限 {budget}；请拆分而不是继续堆叠。");
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Auto_Login_Net_JXUST.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        Assert.Fail("找不到仓库根目录（Auto_Login_Net_JXUST.sln）");
        return string.Empty;
    }
}
