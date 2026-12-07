namespace TouchMyPad;

internal sealed partial class MainForm
{
    private Panel BuildGesturesPage()
    {
        var three = new GestureEditor("三指", 3, settings.Three);
        var four = new GestureEditor("四指", 4, settings.Four);
        var editors = Columns(-1, 14, -1);
        editors.Controls.Add(three.View, 0, 0);
        editors.Controls.Add(four.View, 2, 0);

        var preset = ButtonOf("载入 macOS 方案");
        preset.Click += (_, _) =>
        {
            three.Load(AppSettings.Defaults.Three);
            four.Load(AppSettings.MacFour);
            SetStatus("已载入 macOS 手势。检查映射后，点击「保存并启用」。");
        };
        var guide = ButtonOf("查看手势图解");
        guide.Click += (_, _) => ShowPage(3);
        var help = ButtonOf("Windows 三指设置");
        help.Click += (_, _) => ShowWindowsGestureHelp();
        var toolbar = Columns(150, 9, 140, -1, 150);
        toolbar.Controls.Add(preset, 0, 0);
        toolbar.Controls.Add(guide, 2, 0);
        toolbar.Controls.Add(help, 4, 0);

        var extras = new CheckBox
        {
            Text = "补充两指手势（双击、翻页、旋转、右缘滑动）", Checked = settings.MacExtras,
            Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        var save = ButtonOf("保存并启用", primary: true);
        save.Click += (_, _) =>
        {
            if (!three.TryRead(out var threeBindings, out var error) || !four.TryRead(out var fourBindings, out error))
            {
                SetStatus(error!);
                return;
            }

            ApplySettings(settings with { Three = threeBindings, Four = fourBindings, MacExtras = extras.Checked, Enabled = true },
                "手势已保存并启用。用「设备诊断」试拖文字或观察触点。");
        };
        var bottom = Columns(-1, 12, 140);
        bottom.Controls.Add(extras, 0, 0);
        bottom.Controls.Add(save, 2, 0);

        var page = Rows(43, 12, 392, 8, 48, 31);
        page.Controls.Add(toolbar, 0, 0);
        page.Controls.Add(editors, 0, 2);
        page.Controls.Add(bottom, 0, 4);
        page.Controls.Add(LabelOf("三指触发 Windows 动作时，打开「Windows 三指设置」。两指补充手势可能与系统动作重叠。", 9, color: Muted), 0, 5);
        return Page(page, 534);
    }

    private sealed class GestureEditor
    {
        private static readonly ActionItem[] Actions =
        [
            new(GestureAction.None, "无"), new(GestureAction.TaskView, "任务视图"),
            new(GestureAction.AppWindows, "当前应用窗口"), new(GestureAction.DesktopPrevious, "上一个桌面"),
            new(GestureAction.DesktopNext, "下一个桌面"), new(GestureAction.ShowDesktop, "显示桌面"),
            new(GestureAction.OpenApps, "打开开始菜单"), new(GestureAction.Notifications, "通知中心"),
            new(GestureAction.HistoryBack, "后退"), new(GestureAction.HistoryForward, "前进"),
            new(GestureAction.SmartZoom, "智能缩放"), new(GestureAction.RotateClockwise, "顺时针旋转"),
            new(GestureAction.RotateCounterclockwise, "逆时针旋转"), new(GestureAction.Shortcut, "自定义快捷键")
        ];
        private static readonly string[] Labels = ["轻点", "上划", "下划", "左划", "右划", "捏合", "张开"];
        private readonly string name;
        private readonly CheckBox drag = new() { Text = "按住左键拖动", Dock = DockStyle.Fill, Margin = Padding.Empty };
        private readonly BindingField[] fields;
        private readonly Label note = LabelOf("", 9, color: Muted);

        internal Panel View { get; }

        internal GestureEditor(string name, int count, FingerBindings bindings)
        {
            this.name = name;
            fields = new BindingField[count == 4 ? 7 : 5];
            var contents = Rows(33, 65, 30, 32, 32, 32, 32, 32, 32, 32, -1);
            contents.Controls.Add(LabelOf(name, 16, bold: true), 0, 0);
            var diagram = new GestureDiagram(count, count == 3 ? Motion.Drag : Motion.Up, $"{name}手势示意");
            contents.Controls.Add(diagram, 0, 1);
            drag.AccessibleName = $"{name}按住左键拖动";
            contents.Controls.Add(drag, 0, 2);
            for (var i = 0; i < fields.Length; i++)
            {
                fields[i] = new BindingField(name + Labels[i]);
                var row = Columns(43, -1);
                row.Controls.Add(LabelOf(Labels[i], 10), 0, 0);
                row.Controls.Add(fields[i].View, 1, 0);
                contents.Controls.Add(row, 0, i + 3);
            }
            if (count == 3)
            {
                contents.RowStyles[8].Height = 0;
                contents.RowStyles[9].Height = 0;
            }
            contents.Controls.Add(note, 0, 10);
            View = Card(contents);
            drag.CheckedChanged += (_, _) => UpdateDragMode();
            Load(bindings);
        }

        internal void Load(FingerBindings bindings)
        {
            drag.Checked = bindings.Drag.Action == GestureAction.LeftDrag;
            GestureBinding?[] existing = [bindings.Tap, bindings.Up, bindings.Down, bindings.Left, bindings.Right,
                bindings.PinchIn, bindings.PinchOut];
            for (var i = 0; i < fields.Length; i++)
                fields[i].Load(existing[i]);
            UpdateDragMode();
        }

        private void UpdateDragMode()
        {
            foreach (var field in fields.Skip(1))
                field.View.Enabled = !drag.Checked;
            note.Text = drag.Checked ? "拖动开启时，移动手指会带动鼠标指针。" : "轻点或移动达到阈值时触发动作。";
        }

        internal bool TryRead(out FingerBindings bindings, out string? error)
        {
            bindings = null!;
            error = null;
            GestureBinding?[] values = new GestureBinding?[7];
            for (var i = 0; i < fields.Length; i++)
            {
                if (fields[i].TryRead(out values[i]))
                    continue;
                error = $"{name}{Labels[i]}的快捷键格式无效。可输入 Ctrl+C、Win+Tab 或 F5。";
                return false;
            }

            bindings = new(new(drag.Checked ? GestureAction.LeftDrag : GestureAction.None),
                values[0]!, values[1]!, values[2]!, values[3]!, values[4]!, values[5], values[6]);
            return true;
        }

        private sealed class BindingField
        {
            private readonly ComboBox action = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
            private readonly TextBox keys = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(4, 0, 0, 0), PlaceholderText = "如 Ctrl+C", MaxLength = 90 };

            internal TableLayoutPanel View { get; } = Columns(-1, 0);

            internal BindingField(string label)
            {
                action.AccessibleName = label + "动作";
                keys.AccessibleName = label + "快捷键";
                action.Items.AddRange(Actions);
                View.Controls.Add(action, 0, 0);
                View.Controls.Add(keys, 1, 0);
                action.SelectedIndexChanged += (_, _) =>
                {
                    var show = ((ActionItem?)action.SelectedItem)?.Action == GestureAction.Shortcut;
                    keys.Visible = show;
                    View.ColumnStyles[1].Width = show ? View.LogicalToDeviceUnits(103) : 0;
                };
            }

            internal void Load(GestureBinding? binding)
            {
                var index = Array.FindIndex(Actions, item => item.Action == binding?.Action);
                action.SelectedIndex = Math.Max(index, 0);
                keys.Text = binding is null ? "" : Shortcuts.Format(binding);
            }

            internal bool TryRead(out GestureBinding? binding)
            {
                var value = ((ActionItem?)action.SelectedItem)?.Action ?? GestureAction.None;
                binding = new GestureBinding(value);
                if (value != GestureAction.Shortcut)
                    return true;
                if (Shortcuts.TryParse(keys.Text, out var result) && result.Action == GestureAction.Shortcut)
                {
                    binding = result;
                    return true;
                }
                if (!View.Enabled)
                {
                    binding = new GestureBinding(GestureAction.None);
                    return true;
                }
                keys.Focus();
                return false;
            }
        }

        private sealed record ActionItem(GestureAction Action, string Label)
        {
            public override string ToString() => Label;
        }
    }
}
