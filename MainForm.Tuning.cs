namespace TouchMyPad;

internal sealed partial class MainForm
{
    private readonly NumericUpDown pointerSpeed = Number(1, 20, 10);
    private readonly ComboBox pointerSensitivity = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right,
        AccessibleName = "Windows 触控灵敏度", Margin = Padding.Empty
    };
    private readonly Label windowsStatus = LabelOf("", 9, color: Muted);
    private readonly Button applyWindows = ButtonOf("应用到 Windows", primary: true);
    private readonly CheckBox[] nativeGestures =
    [
        NativeGesture("单指轻点点击"), NativeGesture("两指轻点右键"), NativeGesture("两指滚动"),
        NativeGesture("双指捏合缩放"), NativeGesture("自然滚动")
    ];
    private readonly Button applyNativePreset = ButtonOf("填入 Mac 滚动与点按");

    private Panel BuildTuningPage()
    {
        var gain = Number(0.3m, 4, (decimal)settings.DragSpeed, 1, 0.1m);
        var acceleration = new CheckBox
        {
            Text = "启用", Checked = settings.DragAccelerationEnabled, Anchor = AnchorStyles.Left,
            Margin = Padding.Empty
        };
        var dragThreshold = Number(0.3m, 5, (decimal)settings.DragThresholdMm, 1, 0.1m);
        var swipeThreshold = Number(3, 25, (decimal)settings.SwipeThresholdMm, 1, 0.5m);
        var delay = Number(0, 500, settings.ReleaseDelayMs, increment: 10);
        var gestureTuning = Rows(35, 37, 37, 37, 37, 37, 48, -1);
        gestureTuning.Controls.Add(LabelOf("应用手势", 15, bold: true), 0, 0);
        AddSetting(gestureTuning, 1, "拖动速度倍率", gain, "设置三指或四指拖动的基础速度。");
        AddSetting(gestureTuning, 2, "拖动加速度", acceleration, "快划时增加指针移动距离，慢拖时使用基础倍率。");
        AddSetting(gestureTuning, 3, "拖动启动距离（mm）", dragThreshold, "决定移动多远才开始按住左键。");
        AddSetting(gestureTuning, 4, "划动触发距离（mm）", swipeThreshold, "影响已绑定动作的方向划动。");
        AddSetting(gestureTuning, 5, "松开延迟（ms）", delay, "抬指后短暂保持左键，以便重新放置手指。设为 0 则立即松开。");
        var save = ButtonOf("保存手势参数", primary: true);
        save.Click += (_, _) => ApplySettings(settings with
        {
            DragSpeed = (double)gain.Value, DragAccelerationEnabled = acceleration.Checked,
            DragThresholdMm = (double)dragThreshold.Value,
            SwipeThresholdMm = (double)swipeThreshold.Value, ReleaseDelayMs = (int)delay.Value
        }, settings.Enabled ? "手势参数已保存，下次手势立即使用新值。" : "手势参数已保存，启动手势后生效。");
        var restore = ButtonOf("还原默认设置");
        restore.Click += (_, _) =>
        {
            var defaults = AppSettings.Defaults;
            if (!ApplySettings(settings with
            {
                DragSpeed = defaults.DragSpeed,
                DragAccelerationEnabled = defaults.DragAccelerationEnabled,
                DragThresholdMm = defaults.DragThresholdMm,
                SwipeThresholdMm = defaults.SwipeThresholdMm,
                ReleaseDelayMs = defaults.ReleaseDelayMs
            }, settings.Enabled ? "已恢复应用手势默认参数。" : "已恢复默认参数，启动手势后生效。"))
                return;

            gain.Value = (decimal)settings.DragSpeed;
            acceleration.Checked = settings.DragAccelerationEnabled;
            dragThreshold.Value = (decimal)settings.DragThresholdMm;
            swipeThreshold.Value = (decimal)settings.SwipeThresholdMm;
            delay.Value = settings.ReleaseDelayMs;
        };
        var gestureActions = Columns(130, 10, 130, -1);
        gestureActions.Controls.Add(save, 0, 0);
        gestureActions.Controls.Add(restore, 2, 0);
        gestureTuning.Controls.Add(gestureActions, 0, 6);

        pointerSensitivity.Items.AddRange(["最高", "高", "中（默认）", "低", "最低"]);
        var systemTuning = Rows(35, 37, 37, 34, 32, 32, 32, 40);
        systemTuning.Controls.Add(LabelOf("Windows 触控板", 15, bold: true), 0, 0);
        AddSetting(systemTuning, 1, "系统指针速度", pointerSpeed, "Windows 的触控板指针速度，范围 1–20。");
        AddSetting(systemTuning, 2, "触控灵敏度", pointerSensitivity, "调节打字后对触控板输入的抑制程度。");
        systemTuning.Controls.Add(windowsStatus, 0, 3);
        for (var i = 0; i < 3; i++)
        {
            var row = Columns(-1, -1);
            row.Controls.Add(nativeGestures[i * 2], 0, 0);
            if (i * 2 + 1 < nativeGestures.Length)
                row.Controls.Add(nativeGestures[i * 2 + 1], 1, 0);
            systemTuning.Controls.Add(row, 0, i + 4);
        }
        var reload = ButtonOf("重新读取");
        reload.Click += (_, _) => ReadWindowsSettings();
        applyWindows.Click += (_, _) =>
        {
            var gestures = nativeGestures[0].Enabled ? new WindowsTouchpadGestures(nativeGestures[0].Checked,
                nativeGestures[1].Checked, nativeGestures[2].Checked, nativeGestures[3].Checked, nativeGestures[4].Checked) : null;
            if (WindowsTouchpadSettings.TryApply((int)pointerSpeed.Value, pointerSensitivity.SelectedIndex, gestures, out var error))
            {
                ReadWindowsSettings();
                SetStatus("Windows 触控板参数已应用。");
            }
            else
            {
                SetStatus(error ?? "Windows 未能应用参数。");
            }
        };
        applyNativePreset.Click += (_, _) => FillNativeGestures(WindowsTouchpadGestures.MacStyle);
        var systemActions = Columns(125, 10, 100, 10, 172, -1);
        systemActions.Controls.Add(applyWindows, 0, 0);
        systemActions.Controls.Add(reload, 2, 0);
        systemActions.Controls.Add(applyNativePreset, 4, 0);
        systemTuning.Controls.Add(systemActions, 0, 7);

        var page = Rows(293, 13, 301);
        page.Controls.Add(Card(gestureTuning), 0, 0);
        page.Controls.Add(Card(systemTuning), 0, 2);
        return Page(page, 607);
    }

    private void ReadWindowsSettings()
    {
        if (!WindowsTouchpadSettings.TryRead(out var snapshot, out var error) || snapshot is null)
        {
            SetNativeControls(false);
            pointerSpeed.Enabled = pointerSensitivity.Enabled = applyWindows.Enabled = false;
            pointerSensitivity.SelectedIndex = -1;
            windowsStatus.Text = error ?? "当前 Windows 未提供触控板参数。";
            return;
        }

        pointerSpeed.Value = Math.Clamp(snapshot.CursorSpeed, 1, 20);
        pointerSensitivity.SelectedIndex = Math.Clamp(snapshot.Sensitivity, 0, 4);
        pointerSpeed.Enabled = pointerSensitivity.Enabled = applyWindows.Enabled = snapshot.CanApply;
        SetNativeControls(snapshot.CanApply && snapshot.Gestures is not null);
        if (snapshot.Gestures is { } gestures)
            FillNativeGestures(gestures);
        if (snapshot.IsRegistryFallback)
            windowsStatus.Text = "已读取保存的系统值。请使用左侧入口打开 Windows 设置以修改。";
        else if (snapshot.TouchpadPresent)
        {
            var state = snapshot.TouchpadActive ? "已激活" : snapshot.TouchpadEnabled ? "已启用 · 未激活" : "已禁用";
            windowsStatus.Text = snapshot.MaxSupportedContacts > 0
                ? $"{state} · Windows 报告最多 {snapshot.MaxSupportedContacts} 个触点" : state;
        }
        else
            windowsStatus.Text = "Windows 未报告精确式触控板。";
    }

    private void SetNativeControls(bool enabled)
    {
        applyNativePreset.Enabled = enabled;
        foreach (var option in nativeGestures)
            option.Enabled = enabled;
    }

    private void FillNativeGestures(WindowsTouchpadGestures options)
    {
        nativeGestures[0].Checked = options.TapToClick;
        nativeGestures[1].Checked = options.TwoFingerTap;
        nativeGestures[2].Checked = options.TwoFingerScroll;
        nativeGestures[3].Checked = options.PinchToZoom;
        nativeGestures[4].Checked = options.NaturalScrolling;
    }

    private static CheckBox NativeGesture(string text) => new()
    {
        Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty
    };

    private static NumericUpDown Number(decimal min, decimal max, decimal value, int places = 0, decimal increment = 1) => new()
    {
        Minimum = min, Maximum = max, Value = value, Increment = increment, DecimalPlaces = places,
        Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty, TextAlign = HorizontalAlignment.Center
    };

    private static void AddSetting(TableLayoutPanel card, int index, string title, Control control, string description)
    {
        var row = Columns(155, 106, 11, -1);
        row.Controls.Add(LabelOf(title, 10), 0, 0);
        control.AccessibleName ??= title;
        row.Controls.Add(control, 1, 0);
        row.Controls.Add(LabelOf(description, 9, color: Muted), 3, 0);
        card.Controls.Add(row, 0, index);
    }
}
