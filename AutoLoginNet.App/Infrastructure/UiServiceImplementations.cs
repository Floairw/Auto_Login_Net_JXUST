using AutoLoginNet.Diagnostics;
using AutoLoginNet.Presentation.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 用 <see cref="ContentDialog"/> 实现确认/提示。
/// <para>
/// 沿用全局串行闸：WinUI 3 同时只允许一个 ContentDialog 打开，第二个 <c>ShowAsync</c>
/// 会抛 COMException；拿不到闸就按「用户取消」处理，绝不把异常抛给调用方。
/// </para>
/// </summary>
public sealed class ContentDialogService : IDialogService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly Func<XamlRoot?> _xamlRootProvider;
    private readonly ILogService _log;

    public ContentDialogService(Func<XamlRoot?> xamlRootProvider, ILogService log)
    {
        _xamlRootProvider = xamlRootProvider ?? throw new ArgumentNullException(nameof(xamlRootProvider));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定")
    {
        XamlRoot? root = _xamlRootProvider();
        if (root is null || !Gate.Wait(0))
        {
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = confirmText,
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            LogFailure(ex);
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<bool> ShowMessageAsync(string title, string message)
    {
        XamlRoot? root = _xamlRootProvider();
        if (root is null || !Gate.Wait(0))
        {
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "知道了",
            };

            await dialog.ShowAsync();
            return true;
        }
        catch (Exception ex)
        {
            LogFailure(ex);
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    private void LogFailure(Exception ex)
    {
        try
        {
            _log.Error($"对话框打开失败：{ex.Message}", "界面");
        }
        catch
        {
            // 日志不可用时忽略
        }
    }
}

/// <summary>把静态 <see cref="ShellHelper"/> 包装成可注入接口。</summary>
public sealed class ShellLauncher : IShellLauncher
{
    public void OpenFolder(string path) => ShellHelper.OpenFolder(path);

    public void OpenUrl(string url) => ShellHelper.OpenUrl(url);

    public bool TryRunFile(string path) => ShellHelper.RunFile(path);

    public bool TryOpenFileAsAdministrator(string path) => ShellHelper.OpenFileAsAdministrator(path);
}

/// <summary>把主窗口的主题服务包装成可注入接口；窗口尚未创建时是空操作。</summary>
public sealed class ThemeApplier : IThemeApplier
{
    private readonly Func<ThemeService?> _themeProvider;

    public ThemeApplier(Func<ThemeService?> themeProvider)
    {
        _themeProvider = themeProvider ?? throw new ArgumentNullException(nameof(themeProvider));
    }

    public ThemeMode Current => _themeProvider()?.Current ?? ThemeMode.System;

    public void Apply(ThemeMode mode) => _themeProvider()?.Apply(mode);
}

/// <summary>把主窗口的忙碌条包装成可注入接口；窗口尚未创建时是空操作。</summary>
public sealed class BusyIndicator : IBusyIndicator
{
    private readonly Action<bool> _setter;

    public BusyIndicator(Action<bool> setter)
    {
        _setter = setter ?? throw new ArgumentNullException(nameof(setter));
    }

    public void SetBusy(bool busy) => _setter(busy);
}
