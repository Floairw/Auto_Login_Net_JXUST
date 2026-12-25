using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>设置页的配置保存、回填与恢复默认值：隔离界面字段与运行配置的同步细节。</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>保存认证与工具配置。</summary>
    private void SaveCore()
    {
        if (!int.TryParse(HttpTimeoutSeconds, out int timeout) || timeout is < 1 or > 120)
        {
            ShowStatus("超时时间无效", "HTTP 超时请填写 1–120 之间的整数（秒）。", isError: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(AuthHost))
        {
            ShowStatus("服务器地址无效", "认证服务器地址不能为空。", isError: true);
            return;
        }

        // 先在独立副本上应用界面值：保存失败时运行中的共享配置不会被污染
        AppOptions draft = _core.Options.Clone();
        bool timeoutChanged = draft.Auth.HttpTimeoutSeconds != timeout;

        draft.Auth.Host = AuthHost.Trim();
        draft.Auth.Port = Math.Clamp(AuthPort, 1, 65535);
        draft.Auth.LoginPath = LoginPath.Trim();
        draft.Auth.HttpTimeoutSeconds = timeout;
        draft.Tools.CampusSpeedTestUrl = CampusSpeedTestUrl.Trim();
        draft.Tools.InternetSpeedTestUrl = InternetSpeedTestUrl.Trim();
        draft.Normalize();

        SettingsSaveResult result = _core.SaveSettings(draft);
        if (!result.Succeeded)
        {
            ShowStatus(
                "设置保存失败",
                $"{result.ErrorMessage}。其余已写入的文件不受影响，配置目录：{_core.Settings.DirectoryPath}",
                isError: true);
            return;
        }

        // 只有写盘成功才把副本同步回共享实例：各服务构造时捕获的就是这个实例
        _core.Options.CopyFrom(draft);

        if (timeoutChanged)
        {
            // HttpClient 的超时无法在实例创建后修改，需要重建
            _core.RecreateHttpClient();
        }

        ShowStatus(
            "设置已保存",
            $"配置已写入 {_core.Settings.DirectoryPath}{(timeoutChanged ? "，HTTP 超时已生效。" : "。")}",
            isError: false);
    }

    /// <summary>
    /// 把内存配置回填到绑定字段并通知界面。
    /// <para>
    /// 构造、「重新加载配置」、「恢复默认配置」三条路径共用：任何一条只刷新内存配置而不回填界面，
    /// 下一次「保存设置」就会把界面上的旧值原样写回磁盘，把刚生效的外部修改或默认值覆盖掉。
    /// </para>
    /// </summary>
    /// <remarks>字段在声明处已初始化为空串；回填后由 <c>OnPropertiesChanged</c> 通知界面，无需 <c>MemberNotNull</c>。</remarks>
    private void LoadFromOptions()
    {
        AppOptions options = _core.Options;
#pragma warning disable MVVMTK0034 // 初始化/回填时直写字段，避免触发保存钩子
        _authHost = options.Auth.Host;
        _authPort = options.Auth.Port;
        _loginPath = options.Auth.LoginPath;
        _httpTimeoutSeconds = options.Auth.HttpTimeoutSeconds.ToString();
        _developerLog = options.Logging.DeveloperLog;
        _campusSpeedTestUrl = options.Tools.CampusSpeedTestUrl;
        _internetSpeedTestUrl = options.Tools.InternetSpeedTestUrl;
        // 直接写字段：走属性会触发一次保存，而这里的值已经来自磁盘
        _updateChannelIndex = options.Update.Channel == UpdateChannel.Beta ? 1 : 0;
#pragma warning restore MVVMTK0034

        OnPropertiesChanged(
            nameof(AuthHost),
            nameof(AuthPort),
            nameof(LoginPath),
            nameof(HttpTimeoutSeconds),
            nameof(DeveloperLog),
            nameof(CampusSpeedTestUrl),
            nameof(InternetSpeedTestUrl),
            nameof(UpdateChannelIndex));
    }

    /// <summary>把当前体检结果格式化为设置页展示文本。</summary>
    private void UpdateConfigCheckText()
    {
        ConfigCheckReport report = _core.ConfigCheck;
        if (!report.HasIssues)
        {
            ConfigCheckText = "配置体检：未发现问题。";
            return;
        }

        string details = string.Join(
            "；",
            report.Issues.Take(3).Select(issue => $"{issue.FileName} {issue.Field}：{issue.Message}"));

        ConfigCheckText = report.Issues.Count > 3
            ? $"配置体检：{report.Summary}。{details} 等共 {report.Issues.Count} 项。"
            : $"配置体检：{report.Summary}。{details}。";
    }

    /// <summary>恢复默认配置（不含已保存的凭据）。</summary>
    public void ResetToDefaults()
    {
        SettingsSaveResult result = _core.Settings.ResetToDefaults(new AppOptions());
        _core.ConfigWatcher.NotifySelfWrite();

        if (!result.Succeeded)
        {
            // 磁盘没被完整重置：内存配置与界面都保持原样，否则下一次保存会把默认值写回，
            // 覆盖掉磁盘上仍然完好的用户配置。
            ShowStatus(
                "恢复默认配置失败",
                $"{result.ErrorMessage}。重启后可能不会保留默认值；已保存的凭据未被删除。",
                isError: true);
            return;
        }

        // 必须回读：只回填界面字段的话，内存里 DNS/hosts/SNI 等没有绑定到界面的配置小节
        // 仍是旧值，之后任意一次保存都会把它们原样写回磁盘，把这次重置抵消掉。
        ReloadOptionsResult reload = _core.ReloadOptions();
        LoadFromOptions();
        UpdateConfigCheckText();

        if (!reload.Succeeded)
        {
            // 默认值已写盘但本次运行未能重新加载：保持原运行配置，提示用户修复后重启
            ShowStatus(
                "恢复默认配置后重新加载失败",
                $"{reload.ErrorMessage}。默认值已写入磁盘但未在本次运行生效，请重启程序；已保存的凭据未被删除。",
                isError: true);
            return;
        }

        ShowStatus(
            "已恢复默认配置",
            "默认值已生效；SNI 修复与 hosts 需重新开关一次。已保存的凭据未被删除。",
            isError: false);
    }
}
