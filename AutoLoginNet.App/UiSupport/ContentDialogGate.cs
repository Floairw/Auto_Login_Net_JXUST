namespace AutoLoginNet.App.UiSupport;

/// <summary>
/// 进程内唯一的 ContentDialog 串行闸。
/// <para>
/// WinUI 3 同一时刻只允许一个 ContentDialog 打开，第二个 ShowAsync 会抛 COMException 0x80000019。
/// ShellHelper 与 ContentDialogService 原来各持一把闸、互不知情，撞车时只能吞异常，
/// 用户点了注销/清除凭据却没有任何反应。两边现在统一走这里；拿不到闸就按「不弹」处理。
/// </para>
/// </summary>
internal static class ContentDialogGate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>尝试占闸；返回 true 时调用方必须在 finally 里 <see cref="Release"/>。</summary>
    public static bool TryEnter() => Gate.Wait(0);

    /// <summary>释放闸。</summary>
    public static void Release() => Gate.Release();
}
