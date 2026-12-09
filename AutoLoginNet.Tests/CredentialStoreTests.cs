using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;
using AutoLoginNet.Windows;

namespace AutoLoginNet.Tests;

/// <summary>
/// 凭据存储的流程与失败路径：使用可逆的假保护器，专注判重、落盘、日志与格式兼容，
/// 不依赖真实 DPAPI 的用户/机器绑定。
/// </summary>
[TestClass]
public sealed class JsonCredentialStoreTests
{
    [TestMethod]
    public void SaveThenLoad_RoundTripsAllFields()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("credentials.json"), new FakeCredentialProtector(), new RecordingLogService());

        store.Save("2024001", "p@ssw0rd", OperatorKind.Mobile);

        Assert.IsTrue(store.Exists);
        LoginCredential? loaded = store.Load();

        Assert.IsNotNull(loaded);
        Assert.AreEqual("2024001", loaded!.UserName);
        Assert.AreEqual("p@ssw0rd", loaded.Password);
        Assert.AreEqual(OperatorKind.Mobile, loaded.Operator);
        Assert.AreEqual("2024001@cmcc", loaded.Account);
    }

    [TestMethod]
    public void Save_WritesEncryptedPasswordNotPlainText()
    {
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");
        var protector = new FakeCredentialProtector();
        var store = new JsonCredentialStore(path, protector, new RecordingLogService());

        store.Save("2024001", "PlainSecret", OperatorKind.Campus);

        string raw = File.ReadAllText(path);
        Assert.IsFalse(raw.Contains("PlainSecret", StringComparison.Ordinal), "磁盘上不得出现明文密码");
        Assert.IsTrue(
            raw.Contains(protector.Protect("PlainSecret"), StringComparison.Ordinal),
            "磁盘上应保存保护器输出的密文");
        Assert.IsTrue(raw.Contains("\"schemaVersion\": 2", StringComparison.Ordinal), "应写入当前凭据格式版本");
    }

    [TestMethod]
    public void Load_MissingFile_ReturnsNull()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("nope.json"), new FakeCredentialProtector(), new RecordingLogService());
        Assert.IsNull(store.Load());
    }

    [TestMethod]
    public void Load_UnsupportedSchemaVersion_ReturnsNullAndWarns()
    {
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");

        // v1 与 v2 的差异：v1 的字段名与运营商表示都不同。这里用 v1 的真实 PascalCase 键名，
        // 才能同时验证「旧文件缺 userName 字段」时版本检查先于内容检查生效。
        File.WriteAllText(path, """
        {
          "SchemaVersion": 1,
          "Username": "olduser",
          "Password": "anything",
          "Choice": "@telecom",
          "SaveDate": "2026-01-01T00:00:00+08:00"
        }
        """);

        var log = new RecordingLogService();
        var store = new JsonCredentialStore(path, new FakeCredentialProtector(), log);

        Assert.IsNull(store.Load(), "旧版本凭据必须被拒绝，而不是静默降级使用");
        Assert.IsTrue(
            log.Entries.Any(e => e.Message.Contains("重新登录", StringComparison.Ordinal)),
            $"应提示用户重新登录以保存新格式。实际日志：{string.Join(" | ", log.Entries.Select(e => e.Message))}");
    }

    [TestMethod]
    public void Load_CorruptJson_ReturnsNullWithoutThrowing()
    {
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");
        File.WriteAllText(path, "{ this is not json");

        var log = new RecordingLogService();
        var store = new JsonCredentialStore(path, new FakeCredentialProtector(), log);

        Assert.IsNull(store.Load(), "无法解析的凭据文件必须当作不存在");
        Assert.IsTrue(
            log.Contains("读取凭据文件失败"),
            $"应记录具体失败原因。实际日志：{string.Join(" | ", log.Entries.Select(e => e.Message))}");
    }

    [TestMethod]
    public void Load_DecryptionFailure_ReturnsNullAndLogs()
    {
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");
        File.WriteAllText(path, """
        { "schemaVersion": 2, "userName": "u", "password": "not-encrypted", "operator": 0 }
        """);

        var log = new RecordingLogService();
        var store = new JsonCredentialStore(path, new FakeCredentialProtector(), log);

        Assert.IsNull(store.Load());
        Assert.IsTrue(log.Entries.Any(e => e.Message.Contains("解密失败", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Clear_RemovesFile()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("credentials.json"), new FakeCredentialProtector(), new RecordingLogService());

        store.Save("u", "p", OperatorKind.Campus);
        Assert.IsTrue(store.Exists);

        store.Clear();
        Assert.IsFalse(store.Exists);
    }

    [TestMethod]
    public void Clear_ConcurrentWithSave_KeepsStoreConsistent()
    {
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");
        var store = new JsonCredentialStore(path, new FakeCredentialProtector(), new RecordingLogService());
        store.Save("u", "p", OperatorKind.Campus);

        Parallel.For(0, 400, i =>
        {
            if (i % 2 == 0)
            {
                store.Save("u", "p", OperatorKind.Campus);
            }
            else
            {
                store.Clear();
            }
        });

        // 并发的 Clear 可能在 Save 之后删除文件，却留下「已保存」的内存记录：
        // 此时再存同一份凭据会被判重跳过，文件永久缺失。
        store.Save("u", "p", OperatorKind.Campus);

        Assert.IsTrue(File.Exists(path), "Clear 与 Save 并发后，再保存同一份凭据必须真正落盘");
    }

    [TestMethod]
    public void Save_WhenFileDeletedExternally_RecreatesFile()
    {
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");
        var store = new JsonCredentialStore(path, new FakeCredentialProtector(), new RecordingLogService());
        store.Save("u", "p", OperatorKind.Campus);

        // 文件被外部清理后，相同内容不能再被判重跳过
        File.Delete(path);
        Assert.IsTrue(store.Save("u", "p", OperatorKind.Campus), "文件不存在时保存必须真正落盘");
        Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public void Save_LeavesNoTemporaryFileBehind()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("credentials.json"), new FakeCredentialProtector(), new RecordingLogService());
        store.Save("u", "p", OperatorKind.Campus);

        Assert.AreEqual(0, Directory.GetFiles(dir.Path, "*.tmp").Length, "原子写入的临时文件应已被移动");
    }

    [TestMethod]
    public void Save_LogsRedactedAccountOnly()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var store = new JsonCredentialStore(dir.File("credentials.json"), new FakeCredentialProtector(), log);

        store.Save("2024001@cmcc", "p", OperatorKind.Mobile);

        Assert.IsFalse(
            log.Entries.Any(e => e.Message.Contains("2024001@cmcc", StringComparison.Ordinal)),
            "日志不得出现完整账号");
        Assert.IsTrue(
            log.Entries.Any(e => e.Message.Contains("20***1@cmcc", StringComparison.Ordinal)),
            "日志应保留脱敏账号便于排查");
    }

    [TestMethod]
    public void Load_LegacyFileWithoutSchemaVersion_IsRejectedAndAsksToRelogin()
    {
        // 旧文件没有 schemaVersion 字段：反序列化后必须是 0，否则会被当成 v2 静默使用
        using var dir = new TempDirectory();
        string path = dir.File("credentials.json");
        File.WriteAllText(path, """
        { "userName": "olduser", "password": "anything", "operator": 0 }
        """);

        var log = new RecordingLogService();
        var store = new JsonCredentialStore(path, new FakeCredentialProtector(), log);

        Assert.IsNull(store.Load(), "缺少版本字段的旧文件应被拒绝");
        Assert.IsTrue(
            log.Entries.Any(e => e.Message.Contains("当前仅支持版本 2", StringComparison.Ordinal)),
            $"应说明支持的版本。实际日志：{string.Join(" | ", log.Entries.Select(e => e.Message))}");
    }
}

/// <summary>
/// 真实 DPAPI 的平台回归：Windows 数据保护接口本身必须可用。
/// 存储流程由 JsonCredentialStoreTests 用假保护器覆盖，两者分工明确、不重复。
/// </summary>
[TestCategory("DPAPI")]
[TestClass]
public sealed class DpapiCredentialProtectorTests
{
    [TestMethod]
    public void ProtectThenUnprotect_RoundTrips()
    {
        var protector = new DpapiCredentialProtector();
        const string secret = "p@ssw0rd-中文-🔐";

        string cipher = protector.Protect(secret);

        Assert.AreNotEqual(secret, cipher);
        Assert.AreEqual(secret, protector.Unprotect(cipher));
    }

    [TestMethod]
    public void Protect_ProducesDifferentCipherTextEachTime()
    {
        var protector = new DpapiCredentialProtector();
        Assert.AreNotEqual(protector.Protect("same"), protector.Protect("same"), "DPAPI 每次加密结果应不同");
    }

    [TestMethod]
    public void Unprotect_GarbageInput_Throws()
    {
        var protector = new DpapiCredentialProtector();
        Assert.ThrowsExactly<System.Security.Cryptography.CryptographicException>(
            () => protector.Unprotect(Convert.ToBase64String(new byte[] { 1, 2, 3, 4 })));
    }
}
