namespace LenovoFanGuard.App;

/// <summary>
/// 纯黑护屏窗体：覆盖全部虚拟屏的无边框顶层黑底窗口，任意键或鼠标移动关闭。
/// 只做视觉黑屏，不读硬件、不持有 SleepGuard；阻断 Event 506 由托盘在打开前
/// 确保 <c>ExecutionStateSleepGuard</c> 处于 ES_DISPLAY_REQUIRED 生效状态。
/// </summary>
internal sealed class BlackoutScreenForm : Form
{
    /// <summary>打开后忽略鼠标移动的时长，避免托盘菜单点击的余波立刻把护屏关掉。</summary>
    private static readonly TimeSpan MouseArmDelay = TimeSpan.FromMilliseconds(300);

    private readonly DateTime _armedAt = DateTime.UtcNow;

    public BlackoutScreenForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen;
        BackColor = Color.Black;
        TopMost = true;
        ShowInTaskbar = false;
        KeyPreview = true;
        Cursor = Cursors.Default;

        KeyDown += (_, _) => Close();
        MouseMove += (_, _) => CloseIfArmed();
        // 他窗抢前台后 KeyDown 收不到、原地点击只有 MouseDown/Up 没有 MouseMove：
        // 这两类场景也必须能退出，否则用户会被锁死在全黑屏。
        MouseDown += (_, _) => CloseIfArmed();
        MouseWheel += (_, _) => CloseIfArmed();
        Deactivate += (_, _) => CloseIfArmed();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        BringToFront();
    }

    private void CloseIfArmed()
    {
        if (DateTime.UtcNow - _armedAt > MouseArmDelay)
        {
            Close();
        }
    }
}
