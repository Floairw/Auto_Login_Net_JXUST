namespace AutoLoginNet.Tests;

[TestClass]
public sealed class AtomicFileTests
{
    [TestMethod]
    public void WriteAllText_ConcurrentWrites_LeaveCompleteContent()
    {
        using var dir = new TempDirectory();
        string path = dir.File("target.json");

        // 并发写同一目标：每个写入者必须写自己的临时文件再替换，
        // 目标文件只能是某一次写入的完整内容，不能出现两次写入拼接的残缺 JSON。
        Parallel.For(0, 64, i =>
        {
            try
            {
                AtomicFile.WriteAllText(path, "{\"n\":" + i + ",\"payload\":\"" + new string('x', 1024) + "\"}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows 上并发替换同一目标可能因文件被占用而失败（IOException 或拒绝访问）；
                // 此时目标应保持上一次的完整内容，不允许出现半截内容。
            }
        });

        string content = File.ReadAllText(path);

        Assert.IsTrue(content.StartsWith("{\"n\":", StringComparison.Ordinal), "内容必须来自一次完整写入");
        Assert.IsTrue(content.EndsWith('}'), "内容必须是完整 JSON");
        Assert.AreEqual(1, content.Split("{\"n\":").Length - 1, "不允许出现拼接的多段 JSON");
    }

    [TestMethod]
    public void WriteAllText_CreatesParentDirectory()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "a", "b", "c.json");

        AtomicFile.WriteAllText(path, "{\"ok\":true}");

        Assert.AreEqual("{\"ok\":true}", File.ReadAllText(path));
    }

    [TestMethod]
    public void WriteAllText_DeletesOnlyStaleTempFilesForSameTarget()
    {
        using var dir = new TempDirectory();
        string path = dir.File("target.json");
        string stale = path + ".tmp.aaaa";
        string fresh = path + ".tmp.bbbb";
        string other = dir.File("other.json.tmp.cccc");
        File.WriteAllText(stale, "old");
        File.WriteAllText(fresh, "new");
        File.WriteAllText(other, "old");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromHours(2));
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow - TimeSpan.FromHours(2));

        AtomicFile.WriteAllText(path, "{\"ok\":true}");

        Assert.IsFalse(File.Exists(stale), "超过一小时的同目标临时文件应被清理");
        Assert.IsTrue(File.Exists(fresh), "并发写入者正在用的临时文件不得删除");
        Assert.IsTrue(File.Exists(other), "不要清理其他目标的临时文件");
        Assert.AreEqual("{\"ok\":true}", File.ReadAllText(path));
    }
}
