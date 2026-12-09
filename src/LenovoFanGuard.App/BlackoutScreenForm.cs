namespace LenovoFanGuard.App;

/// <summary>
/// 纯黑护屏窗体：覆盖全部虚拟屏的无边框顶层黑底窗口，任意键或鼠标移动关闭。
/// 显示期间隐藏光标（线程级显示计数器，关闭/释放时配平恢复），只做视觉黑屏，
/// 不读硬件、不持有 SleepGuard；阻断 Event 506 由托盘在打开前确保
/// <c>ExecutionStateSleepGuard</c> 处于 ES_DISPLAY_REQUIRED 生效状态。
/// </summary>
internal sealed class BlackoutScreenForm : Form
{
    /// <summary>打开后忽略鼠标移动的时长，避免托盘菜单点击的余波立刻把护屏关掉。</summary>
    private static readonly TimeSpan MouseArmDelay = TimeSpan.FromMilliseconds(300);

    private readonly DateTime _armedAt = DateTime.UtcNow;
    private bool _cursorHidden;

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
        HideCursor();
        Activate();
        BringToFront();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Close 路径：与 Dispose 路径共用幂等恢复，避免漏 Show 或双重 Show。
        ShowCursorIfHidden();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        // 直接 Dispose（未经 Close）也必须恢复；_cursorHidden 保证与 OnFormClosed 配平。
        if (disposing)
        {
            ShowCursorIfHidden();
        }

        base.Dispose(disposing);
    }

    private void HideCursor()
    {
        if (_cursorHidden)
        {
            return;
        }

        System.Windows.Forms.Cursor.Hide();
        _cursorHidden = true;
    }

    private void ShowCursorIfHidden()
    {
        if (!_cursorHidden)
        {
            return;
        }

        System.Windows.Forms.Cursor.Show();
        _cursorHidden = false;
    }

    private void CloseIfArmed()
    {
        if (DateTime.UtcNow - _armedAt > MouseArmDelay)
        {
            Close();
        }
    }
}
