namespace TouchMyPad;

internal static class WindowsGestureHelp
{
    internal static void Show(Form owner) => ShowSettings(owner,
        "Windows 三指设置", "关闭 Windows 原生三指动作", "关闭系统三指",
        "对当前 Windows 账户写入三指划动和轻点的关闭值，并保存原设置供恢复。",
        "如果系统显示「触摸板」页，可在「三指手势」中将「滑动」与「点击」均设为「无」。" +
        "如果只显示「触控」，那是触摸屏设置。\n\n" +
        "关闭设置并重新登录后仍有动作时，请在 TouchMyPad 暂停手势，去「设备诊断」观察三指滑动是否有触点。" +
        "如果动作发生时没有多指报告，设备可能在直接发送键盘或媒体快捷键，需要从连接模式或厂商工具排查。",
        NativeThreeFingerSettings.TryReadStatus, NativeThreeFingerSettings.TryDisable, NativeThreeFingerSettings.TryRestore);

    internal static void ShowFourFingerSwipe(Form owner) => ShowSettings(owner,
        "Windows 四指设置", "关闭 Windows 原生四指划动", "关闭系统四指划动",
        "对当前 Windows 账户写入四指划动的关闭值，并保存原设置供恢复。TouchMyPad 的四指映射仍可使用。",
        "若 Windows 提供「高级手势」，可只将四指「向上轻扫」设为「无」。" +
        "关闭原生四指整组划动后，可用 TouchMyPad 的四指映射执行所需动作。",
        NativeThreeFingerSettings.TryReadFourFingerSwipeStatus, NativeThreeFingerSettings.TryDisableFourFingerSwipe,
        NativeThreeFingerSettings.TryRestoreFourFingerSwipe);

    private delegate bool ReadSetting(out NativeThreeFingerStatus? status, out string? error);
    private delegate bool ChangeSetting(out string? error);

    private static void ShowSettings(Form owner, string title, string heading, string disableLabel,
        string explanation, string help, ReadSetting readSetting, ChangeSetting writeDisable, ChangeSetting writeRestore)
    {
        var disable = new TaskDialogButton(disableLabel) { AllowCloseDialog = false };
        var restore = new TaskDialogButton("恢复原设置") { AllowCloseDialog = false };
        var openSettings = new TaskDialogButton("打开 Windows 设置");
        var page = new TaskDialogPage
        {
            Caption = $"TouchMyPad · {title}",
            Heading = heading,
            Expander = new TaskDialogExpander
            {
                CollapsedButtonText = "查看手势仍然触发时的处理方法",
                ExpandedButtonText = "收起排查方法",
                Text = help
            }
        };
        void RefreshStatus(string? message = null)
        {
            var read = readSetting(out var status, out var error);
            disable.Enabled = read && status?.ValuesAreDisabled == false;
            restore.Enabled = read && status?.HasBackup == true;
            var current = !read ? error ?? "无法读取当前 Windows 设置。"
                : status?.ValuesAreDisabled == true ? "已读到关闭值。实际手势是否停用需用触控板确认。"
                : "当前未读到完整的关闭设置。";
            page.Text = explanation + "部分 Windows 版本或厂商驱动可能忽略这些值。\n\n" + current +
                (message is null ? "" : "\n\n" + message);
        }

        disable.Click += (_, _) =>
        {
            var changed = writeDisable(out var error);
            RefreshStatus(changed ? "已保存。若动作仍触发，保存其他工作后重新登录 Windows。" : error);
        };
        restore.Click += (_, _) =>
        {
            var changed = writeRestore(out var error);
            RefreshStatus(changed ? "已恢复关闭前的设置。" : error);
        };
        RefreshStatus();
        page.Buttons.Add(disable);
        page.Buttons.Add(restore);
        page.Buttons.Add(openSettings);
        page.Buttons.Add(TaskDialogButton.Close);
        if (TaskDialog.ShowDialog(owner, page) == openSettings &&
            !WindowsTouchpadSettings.TryOpenSettings(out var error))
        {
            MessageBox.Show(owner, error, page.Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
