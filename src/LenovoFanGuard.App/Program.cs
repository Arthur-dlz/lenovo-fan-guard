namespace LenovoFanGuard.App;

/// <summary>
/// WinForms 入口骨架。托盘/仪表盘/护屏的真实交互在 t6–t8 落地。
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new Form { Text = "LenovoFanGuard (skeleton)" });
    }
}
