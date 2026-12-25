namespace AutoLoginNet.App;

/// <summary>主窗口退出流程中可独立测试的释放步骤。</summary>
public sealed partial class MainWindow
{
    /// <summary>释放服务集合；释放异常只写日志，不能跳过后续的升级安装器启动。</summary>
    private static void DisposeServicesForExit()
    {
        try
        {
            App.Services?.Dispose();
        }
        catch (Exception ex)
        {
            try
            {
                App.Services?.Log.Warn($"退出释放服务失败，继续退出流程：{ex.Message}", "应用");
            }
            catch
            {
                // 日志服务不可用时仍继续启动安装器或退出
            }
        }
    }
}
