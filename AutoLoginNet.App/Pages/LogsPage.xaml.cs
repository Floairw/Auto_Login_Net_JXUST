using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AutoLoginNet.App.Pages;

/// <summary>运行日志页。</summary>
public sealed partial class LogsPage : Page
{
    /// <summary>距底部多少像素以内视为“停留在最新”，超出则暂停自动滚动。</summary>
    private const double PinnedThreshold = 48;

    /// <summary>ListView 内部真正的滚动器：外层不再包 ScrollViewer，否则虚拟化会失效。</summary>
    private ScrollViewer? _listScrollViewer;

    public LogsPage()
    {
        ViewModel = new LogsViewModel(App.Services, App.Services);
        InitializeComponent();

        LevelCombo.ItemsSource = new List<string> { "全部", "调试及以上", "信息及以上", "警告及以上", "仅错误" };
        LevelCombo.SelectedIndex = 0;

        // 切走再切回时复用同一实例，避免重复订阅 EntryWritten/Flushed 造成重复刷新
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;

        // 由视图模型在「一批日志已推送到界面」后通知，而不是每条日志都滚动一次。
        // 不在这里退订：页面被缓存后 Unloaded 会先于下次 Loaded 触发，
        // 退订后再回到本页就会失去自动滚动。视图模型与页面的生命周期本就一致。
        ViewModel.Flushed += OnFlushed;

        // 模板应用前拿不到内部 ScrollViewer，用 LayoutUpdated 兜住第一次布局
        LogList.LayoutUpdated += OnLogListLayoutUpdated;

        // 不在构造函数里读日志：紧接其后的 Loaded 会再加载一次，构造阶段的读盘纯属重复，
        // 页面被缓存后再次显示时也只有 Loaded 触发，统一放在 Loaded 处理即可。
        Loaded += OnLoaded;
    }

    public LogsViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // 模板重建（切主题、页面被回收后重新进入）会换掉内部 ScrollViewer：
            // 旧订阅要退掉并重新查找，否则自动滚动会悄悄失效
            ResetListScrollViewer();
            LogList.LayoutUpdated -= OnLogListLayoutUpdated;
            LogList.LayoutUpdated += OnLogListLayoutUpdated;
            HookListScrollViewer();

            await ViewModel.RefreshAsync();
            ScrollToLatestIfPinned();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"加载运行日志失败：{ex}", "日志");
        }
    }

    private void ResetListScrollViewer()
    {
        if (_listScrollViewer is null)
        {
            return;
        }

        _listScrollViewer.ViewChanged -= LogScrollViewer_ViewChanged;
        _listScrollViewer = null;
    }

    private void OnLogListLayoutUpdated(object? sender, object e)
    {
        // 不再拿到就退订：切主题或模板重建会换掉内部 ScrollViewer，
        // 旧实例随即脱离视觉树，必须重新查找并挂上新的
        if (_listScrollViewer is not null && IsInside(LogList, _listScrollViewer))
        {
            return;
        }

        ResetListScrollViewer();
        HookListScrollViewer();
    }

    /// <summary>判断节点是否仍在指定根节点之下（父链遍历，深度很小）。</summary>
    private static bool IsInside(DependencyObject root, DependencyObject? node)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, root))
            {
                return true;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return false;
    }

    private void HookListScrollViewer()
    {
        if (_listScrollViewer is not null)
        {
            return;
        }

        _listScrollViewer = FindDescendant<ScrollViewer>(LogList);
        if (_listScrollViewer is not null)
        {
            _listScrollViewer.ViewChanged += LogScrollViewer_ViewChanged;
        }
    }

    private static T? FindDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            T? nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private void OnFlushed(object? sender, EventArgs e) => ScrollToLatestIfPinned();

    /// <summary>跟踪用户是否停留在列表底部，避免查看历史时被强行拽回。</summary>
    private void LogScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
        {
            return;
        }

        double distanceFromBottom = viewer.ScrollableHeight - viewer.VerticalOffset;
        ViewModel.SetPinnedToBottom(distanceFromBottom <= PinnedThreshold);
    }

    private void ScrollToLatestIfPinned()
    {
        if (!ViewModel.ShouldAutoScroll || ViewModel.Entries.Count == 0)
        {
            return;
        }

        HookListScrollViewer();
        _listScrollViewer?.ChangeView(null, _listScrollViewer.ScrollableHeight, null, disableAnimation: true);
    }

    private void LevelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel.Filter.MinimumLevel = LevelCombo.SelectedIndex switch
        {
            1 => LogLevel.Debug,
            2 => LogLevel.Info,
            3 => LogLevel.Warning,
            4 => LogLevel.Error,
            _ => null,
        };
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.RefreshAsync();
            ScrollToLatestIfPinned();
        }
        catch (Exception ex)
        {
            App.Services?.Log.Error($"刷新运行日志失败：{ex}", "日志");
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.ClearAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"清空日志失败：{ex}", "日志");
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
        => ShellHelper.OpenFolder(AppPaths.LogDirectory);
}
