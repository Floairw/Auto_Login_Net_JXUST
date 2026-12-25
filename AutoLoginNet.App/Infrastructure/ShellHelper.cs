using AutoLoginNet.App.UiSupport;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>界面通用辅助：消息条、对话框、外部程序调用与提权。</summary>
public static class ShellHelper
{
    /// <summary>当前可执行文件路径。</summary>
    public static string ExecutablePath
        => Environment.ProcessPath ?? System.Reflection.Assembly.GetExecutingAssembly().Location;

    /// <summary>用资源管理器打开目录。</summary>
    public static void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch
        {
            // 打开目录失败无需打扰用户
        }
    }

    /// <summary>在默认浏览器中打开链接。</summary>
    public static void OpenUrl(string url)
    {
        // 只放行 http/https：url 可能来自配置文件（tools.yaml 的两个测速地址），而本进程以
        // requireAdministrator 运行。交给 Shell 执行时 file://、UNC 路径或可执行文件路径都会被
        // 直接启动，等于把配置里的一个字符串变成管理员权限的任意代码执行。
        if (!IsHttpUrl(url))
        {
            try
            {
                App.Services?.Log.Warn($"已拒绝打开非 http(s) 链接：{url}", "界面");
            }
            catch
            {
                // 日志还没就绪（极早期启动）时忽略
            }

            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch
        {
            // 忽略打开失败
        }
    }

    /// <summary>是否为绝对 http/https 地址；本地路径、UNC 与其他协议一律拒绝。</summary>
    private static bool IsHttpUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>用系统默认方式运行文件（MSI 安装包会弹出安装向导）。</summary>
    /// <returns>true 表示进程已启动；false 表示启动失败。</returns>
    public static bool RunFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动已下载的安装程序；启动失败时记录错误并用原生 MessageBox 提示用户手动安装。
    /// <para>退出阶段窗口已关闭，不能再用 WinUI 对话框，所以这里走 Win32 弹窗。</para>
    /// </summary>
    /// <param name="installerPath">安装包路径。</param>
    public static void RunInstallerOrReport(string installerPath)
    {
        if (RunFile(installerPath))
        {
            return;
        }

        string message = $"无法启动安装程序：\n{installerPath}\n\n请手动双击该安装包完成安装。";
        try
        {
            App.Services?.Log.Error(message, "更新");
        }
        catch
        {
            // 日志服务不可用时仍要弹窗提示用户
        }

        ShowNativeMessageBox("无法启动安装程序", message);
    }

    /// <summary>原生错误提示框：不依赖 WinUI 窗口，退出阶段也能显示。</summary>
    private static void ShowNativeMessageBox(string title, string message)
    {
        try
        {
            MessageBoxW(IntPtr.Zero, message, title, MbIconError | MbSetForeground);
        }
        catch
        {
            // 弹窗失败不影响退出流程
        }
    }

    /// <summary>
    /// 以管理员权限用记事本打开文件（hosts 需要管理员权限才能保存修改）。
    /// </summary>
    /// <returns>true 表示已成功拉起编辑器；false 表示用户取消了 UAC 或启动失败。</returns>
    public static bool OpenFileAsAdministrator(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        // 直接对 notepad.exe 提权：不依赖 .txt 之外文件类型的 edit 动词注册情况，
        // 提权进程只拿到文件路径，不会额外启动本应用。
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
                Verb = "runas",
            });

            return true;
        }
        catch
        {
            // 用户取消 UAC 或提权失败
            return false;
        }
    }

    /// <summary>弹出提示对话框；已有对话框打开时静默跳过（提示不是必需操作，不值得弹第二个）。</summary>
    public static async Task ShowMessageAsync(XamlRoot? xamlRoot, string title, string message)
    {
        if (xamlRoot is null || !ContentDialogGate.TryEnter())
        {
            return;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "知道了",
            };

            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            LogDialogFailure(ex);
        }
        finally
        {
            ContentDialogGate.Release();
        }
    }

    /// <summary>
    /// 弹出确认对话框。
    /// 已有对话框打开或对话框自身打开失败时返回 false（按「用户没确认」处理），
    /// 让误触/连点变成「什么也没发生」，而不是让程序崩在按钮点击里。
    /// </summary>
    public static async Task<bool> ConfirmAsync(XamlRoot? xamlRoot, string title, string message, string confirmText = "确定")
    {
        if (xamlRoot is null || !ContentDialogGate.TryEnter())
        {
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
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
            LogDialogFailure(ex);
            return false;
        }
        finally
        {
            ContentDialogGate.Release();
        }
    }

    /// <summary>对话框打开失败只记日志：不能因为「弹窗弹不出来」而让整个操作抛异常。</summary>
    private static void LogDialogFailure(Exception ex)
    {
        try
        {
            App.Services?.Log.Error($"对话框打开失败：{ex.Message}", "界面");
        }
        catch
        {
            // 日志还没就绪（极早期启动）时忽略
        }
    }

    private const uint MbIconError = 0x00000010;

    private const uint MbSetForeground = 0x00010000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

}
