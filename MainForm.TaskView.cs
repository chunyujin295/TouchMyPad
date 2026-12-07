using System.Diagnostics;

namespace TouchMyPad;

internal sealed partial class MainForm
{
    private TaskViewTestDialog? taskViewTest;
    private int taskViewActions;
    private DateTime? lastTaskViewAction;

    private void OnGestureAction(GestureAction action)
    {
        if (action != GestureAction.TaskView)
            return;
        taskViewActions++;
        lastTaskViewAction = DateTime.Now;
    }

    private void ShowTaskViewTest()
    {
        if (taskViewTest is not null)
        {
            taskViewTest.Activate();
            return;
        }
        using var dialog = new TaskViewTestDialog(this);
        taskViewTest = dialog;
        try
        {
            dialog.ShowDialog(this);
        }
        finally
        {
            taskViewTest = null;
        }
    }

    private sealed class TaskViewTestDialog : Form
    {
        private const int DurationSeconds = 45;
        private readonly MainForm main;
        private readonly System.Windows.Forms.Timer refresh = new() { Interval = 150 };
        private readonly Label applicationResult = LabelOf("", 10, bold: true);
        private readonly Label deviceResult = LabelOf("", 10);
        private readonly Label contactsResult = LabelOf("", 10);
        private readonly Label status = LabelOf("", 9, color: Muted);
        private readonly Button run = ButtonOf("开始 45 秒排查", primary: true);
        private readonly CheckBox pauseAppTaskView = new()
        {
            Text = "本轮暂停 TouchMyPad 的任务视图动作", Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        private RawTouchpad? probeInput;
        private nint touchpadHandle;
        private int appBaseline;
        private int finalAppActions;
        private int peakContacts;
        private long? startedAt;
        private bool tested;
        private bool previousPause;
        private string? probeError;

        internal TaskViewTestDialog(MainForm main)
        {
            this.main = main;
            Text = "TouchMyPad · 任务视图排查";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(620, 423);
            MinimumSize = new Size(600, 455);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = main.Font;
            BackColor = Paper;
            ForeColor = Ink;
            ShowInTaskbar = false;
            Icon = main.Icon;

            var layout = Rows(40, 45, 39, 32, 32, 32, 54, 52, 44);
            layout.Padding = new Padding(20, 9, 20, 9);
            layout.Controls.Add(LabelOf("追踪是谁打开了任务视图", 16, bold: true), 0, 0);
            layout.Controls.Add(LabelOf("开始后在触控板上重复平时的三指拖动。弹窗出现后回到这里查看计数。", 10, color: Muted), 0, 1);
            layout.Controls.Add(pauseAppTaskView, 0, 2);
            layout.Controls.Add(applicationResult, 0, 3);
            layout.Controls.Add(deviceResult, 0, 4);
            layout.Controls.Add(contactsResult, 0, 5);
            layout.Controls.Add(status, 0, 6);
            layout.Controls.Add(new TextBox
            {
                AccessibleName = "任务视图排查拖动试验区", Dock = DockStyle.Fill, Multiline = true,
                ReadOnly = true, Text = "用三指拖动选中这段文字。可以向上、向下，各多试几次。",
                BackColor = Color.White, Margin = new Padding(0, 3, 0, 6)
            }, 0, 7);

            var buttons = Columns(155, 10, 142, 10, 105, -1);
            var close = ButtonOf("关闭");
            var fourFingerSettings = ButtonOf("Windows 四指设置");
            close.Click += (_, _) => Close();
            fourFingerSettings.Click += (_, _) => WindowsGestureHelp.ShowFourFingerSwipe(this);
            run.Click += (_, _) => { if (startedAt.HasValue) StopTest(); else StartTest(); };
            buttons.Controls.Add(run, 0, 0);
            buttons.Controls.Add(fourFingerSettings, 2, 0);
            buttons.Controls.Add(close, 4, 0);
            layout.Controls.Add(buttons, 0, 8);
            Controls.Add(layout);
            refresh.Tick += (_, _) => RefreshResults();
            refresh.Start();
            RefreshResults();
        }

        internal void Observe(TouchFrame frame)
        {
            if (startedAt.HasValue && frame.DeviceHandle == touchpadHandle)
                peakContacts = Math.Max(peakContacts, frame.Contacts.Count);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopTest();
            refresh.Dispose();
            base.OnFormClosed(e);
        }

        private void StartTest()
        {
            peakContacts = 0;
            appBaseline = main.taskViewActions;
            touchpadHandle = main.SelectedDevice?.Handle ?? 0;
            probeInput = main.input;
            probeError = null;
            if (touchpadHandle == 0 || probeInput is null)
                probeError = "本轮仅能计数软件动作。请选择可读取的触控板以检测设备输入。";
            else
                probeInput.TryArmShortcutProbe(touchpadHandle, out probeError);

            previousPause = main.engine.PauseTaskView;
            main.engine.PauseTaskView = pauseAppTaskView.Checked;
            pauseAppTaskView.Enabled = false;
            startedAt = Stopwatch.GetTimestamp();
            tested = true;
            RefreshResults();
        }

        private void StopTest()
        {
            if (!startedAt.HasValue)
                return;
            probeInput?.StopShortcutProbe();
            main.engine.PauseTaskView = previousPause;
            finalAppActions = main.taskViewActions - appBaseline;
            pauseAppTaskView.Enabled = true;
            startedAt = null;
            RefreshResults();
        }

        private void RefreshResults()
        {
            var elapsed = startedAt is { } started ? Stopwatch.GetElapsedTime(started).TotalSeconds : 0;
            if (startedAt.HasValue && elapsed >= DurationSeconds)
            {
                StopTest();
                return;
            }

            run.Text = startedAt.HasValue ? $"结束排查 · {Math.Ceiling(DurationSeconds - elapsed):0}s" : "开始 45 秒排查";
            var currentAppActions = startedAt.HasValue ? main.taskViewActions - appBaseline : finalAppActions;
            applicationResult.Text = tested
                ? $"TouchMyPad 提交任务视图  {currentAppActions} 次"
                : $"TouchMyPad 本次运行提交任务视图  {main.taskViewActions} 次" +
                  (main.lastTaskViewAction is { } last ? $" · 最近 {last:HH:mm:ss}" : "");
            var probe = probeInput?.ShortcutProbe;
            deviceResult.Text = tested && probeError is null && probe is { KeyboardInterfaces: > 0 } reading
                ? $"触控板附带键盘接口发出 Win+Tab  {reading.HardwareWinTabCount} 次"
                : "触控板附带键盘接口发出 Win+Tab  —";
            contactsResult.Text = tested ? $"本轮最多同时触点  {peakContacts}" : "本轮最多同时触点  —";
            if (tested && probeError is null && probe is { ConsumerInterfaces: > 0 } consumer)
                contactsResult.Text += $"   ·   同设备媒体控制报文  {consumer.ConsumerPacketCount}";
            status.Text = probeError ?? (startedAt.HasValue ? "仅在本轮统计同设备的 Win+Tab 和媒体控制报文。"
                : tested ? "若弹窗出现，但应用计数和 Win+Tab 计数都没增加，可继续排查 Windows 原生手势或其他输入来源。"
                : "需要区分本应用与系统时，可勾选上方复选框做一轮对照。关闭窗口就会结束排查。");
        }
    }
}
