using LenovoFanGuard.Cli;

// 写档命令运行期间挂接进程级急停：Ctrl+C 与进程退出都 best-effort 回写
// 强冷 NORMAL 与初始 DYTC 档，避免中断后机器停在 FAST/DYTC 档。
// 未注册急停动作的命令（只读命令）调用为空操作。
Console.CancelKeyPress += (_, _) => CliCommands.RunEmergencyRestore();
AppDomain.CurrentDomain.ProcessExit += (_, _) => CliCommands.RunEmergencyRestore();

return CliCommands.Run(args);
