using AutoLoginNet.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoLoginNet.App.Pages;

/// <summary>设置页：外观、认证服务器与数据位置。（开机自启已移至首页）</summary>
public sealed partial class SettingsPage : Page
{
    /// <summary>状态提示里的「打开日志目录」动作：把用户直接带到日志所在位置。</summary>
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        => AutoLoginNet.App.Infrastructure.ShellHelper.OpenFolder(AutoLoginNet.AppPaths.LogDirectory);

    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.ExportDiagnosticsAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"导出诊断包失败：{ex}", "诊断");
        }
    }

    private void ReloadConfig_Click(object sender, RoutedEventArgs e) => ViewModel.ReloadConfig();

    private bool _initializing = true;

    public SettingsPage()
    {
        ViewModel = new SettingsViewModel(App.Services);

        // 设置页与其它页一样缓存实例：否则每进一次就新建一个 VM，
        // 它对配置变更事件的订阅会一直累积
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;

        InitializeComponent();

        ThemeCombo.SelectedIndex = ViewModel.ThemeIndex;
        _initializing = false;
    }

    public SettingsViewModel ViewModel { get; }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing)
        {
            ViewModel.ThemeIndex = ThemeCombo.SelectedIndex;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.SetBusy(true);
        try
        {
            ViewModel.Save();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"保存设置失败：{ex}", "设置");
        }
        finally
        {
            App.MainWindow?.SetBusy(false);
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool confirmed = await Infrastructure.ShellHelper.ConfirmAsync(
                XamlRoot,
                "恢复默认配置",
                "将把认证服务器、工具地址等配置恢复为默认值（不会删除已保存的凭据）。确定继续吗？",
                "恢复默认");

            if (!confirmed)
            {
                return;
            }

            ViewModel.ResetToDefaults();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"恢复默认配置失败：{ex}", "设置");
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
        => ViewModel.OpenDataFolderCommand.Execute(null);

    /// <summary>从 GitHub 检查更新；请求与状态更新都由视图模型完成。</summary>
    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.CheckUpdateAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"检查更新时出错：{ex}", "更新");
        }
    }

    /// <summary>在浏览器中打开发布页。</summary>
    private void OpenReleases_Click(object sender, RoutedEventArgs e)
        => AutoLoginNet.App.Infrastructure.ShellHelper.OpenUrl(ViewModel.ReleasePageUrl);

    /// <summary>
    /// 下载安装包并在用户确认后启动安装程序。
    /// <para>升级安装需要先卸载旧版，因此启动安装向导后本程序会正常退出（走既有的退出清理）。</para>
    /// </summary>
    private async void DownloadInstall_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? installerPath = await ViewModel.DownloadUpdateAsync();
            if (installerPath is null)
            {
                return;
            }

            bool confirmed = await Infrastructure.ShellHelper.ConfirmAsync(
                XamlRoot,
                "下载完成",
                "是否立即启动安装程序？\n\n安装向导启动后本程序会退出（升级安装需要先卸载旧版），请按向导提示完成安装。",
                "立即安装");
            if (!confirmed)
            {
                await Infrastructure.ShellHelper.ShowMessageAsync(
                    XamlRoot,
                    "安装包已下载",
                    $"安装包保存在：\n{installerPath}\n\n可随时双击运行安装。");
                return;
            }

            if (!Infrastructure.ShellHelper.RunFile(installerPath))
            {
                await Infrastructure.ShellHelper.ShowMessageAsync(
                    XamlRoot,
                    "无法启动安装程序",
                    $"安装包已下载到：\n{installerPath}\n\n请手动双击运行。");
                return;
            }

            if (App.MainWindow is MainWindow window)
            {
                // 必须走显式退出：直接 Close 在「关闭到托盘」开启时只是把窗口收进托盘，
                // 进程仍在运行，安装向导升级时会撞文件占用
                await window.ExitForUpdateAsync();
            }
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"下载安装更新失败：{ex}", "更新");
        }
    }
}
