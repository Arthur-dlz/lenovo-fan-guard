using LenovoFanGuard.Core.Hardware;

namespace LenovoFanGuard.App;

/// <summary>
/// 进程入口：单实例互斥（Global\ 命名——EnergyDrv/DYTC 是整机硬件，Local\ 只在当前
/// 登录会话内唯一，控制台+RDP/快速用户切换可各起一实例并同时写风扇档位互相覆盖；
/// Global\ 跨会话互斥堵住该缺口。含 abandoned 接管）→ 全局异常兜底 →
/// 托盘消息循环。任何异常退出路径都先 best-effort 写强冷 NORMAL(0)，再提示/退出。
/// UAC 由 app.manifest 的 requireAdministrator 声明（每次启动会弹 UAC）。
/// </summary>
internal static class Program
{
    private const string SingleInstanceMutexName = @"Global\LenovoFanGuard.SingleInstance";

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew && !TryAcquireExisting(mutex))
        {
            MessageBox.Show(
                "LenovoFanGuard 已在运行，请在系统托盘查看。",
                "LenovoFanGuard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        TrayApplicationContext? context = null;

        Application.ThreadException += (_, e) =>
        {
            EmergencyRestoreNormal(context);
            MessageBox.Show(
                $"界面线程发生未处理异常，已强制回落风扇安全状态：{e.Exception.Message}",
                "LenovoFanGuard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Application.Exit();
        };

        // 非 UI 线程未捕获异常：进程即将终止，尽力把风扇拉回 NORMAL(0)。
        AppDomain.CurrentDomain.UnhandledException += (_, _) => EmergencyRestoreNormal(context);

        try
        {
            context = new TrayApplicationContext();
            Application.Run(context);
        }
        catch (Exception ex)
        {
            EmergencyRestoreNormal(context);
            MessageBox.Show(
                $"启动或主循环失败，已强制回落风扇安全状态：{ex.Message}",
                "LenovoFanGuard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            try
            {
                context?.Dispose();
            }
            catch
            {
                // 退出路径不再抛异常。
            }

            EmergencyRestoreNormal(context);

            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 未持有互斥锁（abandoned 接管后已释放）时忽略。
            }
        }
    }

    /// <summary>EmergencyRestoreNormal 跨线程互斥：UI 异常/非 UI 异常/finally/SessionEnding 四路并发不重入。</summary>
    private static readonly object _emergencyGate = new();

    /// <summary>
    /// 异常/关机路径的强制安全回落：先让托盘上下文尽力停掉续保与 DYTC 档，
    /// 再直接写强冷 NORMAL(0)。两段都 best-effort，保证 NORMAL 至少发一次。
    /// 四路并发调用用 <see cref="_emergencyGate"/> 互斥，避免直连写与在飞写交错。
    /// </summary>
    internal static void EmergencyRestoreNormal(TrayApplicationContext? context)
    {
        lock (_emergencyGate)
        {
            try
            {
                context?.EmergencyShutdown();
            }
            catch
            {
                // 上下文已损坏也继续直连设备兜底。
            }

            try
            {
                new EnergyDrvTransport().WriteMaxCooling(false);
            }
            catch
            {
                // 无设备/无权限时无法兜底，进程退出由固件自身兜底。
            }
        }
    }

    /// <summary>
    /// 第二实例：尝试立即取锁。前实例已释放则接管；前实例崩溃留下的 abandoned 互斥锁
    /// 视为已接管（<see cref="AbandonedMutexException"/>）；仍在运行则返回 false。
    /// </summary>
    private static bool TryAcquireExisting(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }
}
