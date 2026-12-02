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
        ViewModel = new SettingsViewModel(App.Services, App.Services, App.Services);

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

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
        => ViewModel.OpenDataFolderCommand.Execute(null);

    /// <summary>在浏览器中打开发布页。</summary>
    private void OpenReleases_Click(object sender, RoutedEventArgs e)
        => AutoLoginNet.App.Infrastructure.ShellHelper.OpenUrl(ViewModel.ReleasePageUrl);

}
