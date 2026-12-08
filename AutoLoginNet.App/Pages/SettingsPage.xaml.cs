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

    private bool _initializing = true;

    public SettingsPage()
    {
        // 视图模型交给工厂创建，页面不再自己拼装服务参数
        ViewModel = App.Services.ViewModels.CreateSettings();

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
