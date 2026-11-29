using System.Runtime.InteropServices;

namespace SshTunnels.Services;

/// <summary>
/// 隐藏到托盘后回收工作集，降低常驻物理内存。私有提交内存仍由运行时持有，
/// 再次打开窗口时按需换页回来。
/// </summary>
internal static class MemoryTrimService
{
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr processHandle);

    private static int _pending;

    /// <summary>延迟几秒再回收，避免用户快速重新打开窗口时立刻换页。</summary>
    public static void TrimAfterHide(Func<bool> stillHidden)
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                if (!stillHidden())
                {
                    return;
                }

                using var process = Process.GetCurrentProcess();
                EmptyWorkingSet(process.Handle);
                Log.Info("已隐藏到托盘，工作集已回收。");
            }
            catch
            {
                // 回收失败不影响程序。
            }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        });
    }
}
