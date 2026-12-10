using LenovoFanGuard.Cli;

// 写档命令运行期间挂接进程级急停：Ctrl+C 与进程退出都 best-effort 回写
// 强冷 NORMAL 与初始 DYTC 档，避免中断后机器停在 FAST/DYTC 档。
// 未注册急停动作的命令（只读命令）调用为空操作。
// CancelKeyPress 必须 e.Cancel=true：否则进程被运行时立即终止，急停回写与主线程
// 在途写并发且 finally 不执行——恰是该钩子要防的 FAST/DYTC 残留路径。
// 但只读命令（未注册急停动作）不得永久拦截 Ctrl+C，否则只能关终端杀进程：
// 此处放行走默认终止（t13 必修-3）。写档在飞才 e.Cancel=true + 一次性急停回写。
Console.CancelKeyPress += (_, e) =>
{
    if (!CliCommands.IsWriteCommandInFlight)
    {
        return;
    }

    e.Cancel = true;
    CliCommands.RunEmergencyRestore();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) => CliCommands.RunEmergencyRestore();

return CliCommands.Run(args);
