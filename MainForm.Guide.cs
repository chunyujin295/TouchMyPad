namespace TouchMyPad;

internal sealed partial class MainForm
{
    private Panel BuildGuidePage()
    {
        GestureExample[] examples =
        [
            new("三指拖动", 3, Motion.Drag, "TouchMyPad",
                "把指针先移到目标上，再轻放三根手指并一起移动。可选中文字，也可拖动文件或窗口。"),
            new("四指上划 · 调度中心", 4, Motion.Up, "TouchMyPad · 任务视图",
                "四根手指一起向上滑。Windows 任务视图会显示打开的窗口和虚拟桌面。"),
            new("四指下划 · App Exposé", 4, Motion.Down, "TouchMyPad · 当前应用窗口",
                "四根手指一起向下滑，打开选择器。它会列出当前虚拟桌面上的同一应用窗口。"),
            new("四指左划 · 切换桌面", 4, Motion.Left, "TouchMyPad · 下一个虚拟桌面",
                "四根手指一起向左滑，切换到右侧的 Windows 虚拟桌面。需先在任务视图中创建多个桌面。"),
            new("四指右划 · 切换桌面", 4, Motion.Right, "TouchMyPad · 上一个虚拟桌面",
                "四根手指一起向右滑，切换到左侧的 Windows 虚拟桌面。"),
            new("四指捏合 · 应用列表", 4, Motion.Pinch, "TouchMyPad · Windows 应用列表",
                "四个触点向中间合拢，打开 Windows 开始菜单，从那里进入应用列表。"),
            new("四指张开 · 显示桌面", 4, Motion.Spread, "TouchMyPad · 显示桌面",
                "四个触点从中间向外分开，显示桌面。再次操作可恢复窗口。"),
            new("单指轻点 · 点按", 1, Motion.Tap, "Windows · 单指轻点",
                "轻点一次即可点击。可在「性能调校」或 Windows 触控板设置中打开。"),
            new("两指轻点 · 右键", 2, Motion.Tap, "Windows · 两指轻点",
                "两指同时轻点，打开当前位置的右键菜单。"),
            new("两指滚动", 2, Motion.Scroll, "Windows · 滚动",
                "两指一起移动。使用内容跟手的滚动方向可以获得类似 macOS 的自然滚动。"),
            new("两指捏合 · 缩放", 2, Motion.Pinch, "Windows · 捏合缩放",
                "两指相向移动缩小，反向张开放大。效果取决于前台应用的缩放支持。"),
            new("两指双击 · 智能缩放", 2, Motion.DoubleTap, "TouchMyPad · 可选两指手势",
                "用两指轻点两次放大一级，再做一次回退一级。若先弹出右键菜单，可在性能调校中关闭两指轻点右键。"),
            new("两指左右划 · 翻页", 2, Motion.Right, "TouchMyPad · 可选两指手势",
                "两指一起水平划动，在支持前进和后退的应用中翻页。Windows 也可能识别为水平滚动。"),
            new("两指右缘内划 · 通知", 2, Motion.EdgeLeft, "TouchMyPad · 可选两指手势",
                "从触控板右缘向左划动两根手指，打开 Windows 通知中心。"),
            new("两指旋转", 2, Motion.Rotate, "TouchMyPad · 可选两指手势",
                "让两根手指绕中心转动。当前旋转动作适用于 Edge 或 Chrome 内置的 PDF 阅读器。"),
            new("三指轻点 · 查询", 3, Motion.Tap, "macOS 专有功能",
                "macOS 可识别词义、日期等内容。Windows 没有统一的等效动作；可为三指轻点指定自己的快捷键。"),
            new("单指重按 · Force Touch", 1, Motion.Tap, "取决于硬件与驱动",
                "支持压感的 Mac 触控板可用重按执行查询或预览。普通多指报告不足以识别 Force Touch。")
        ];

        var list = new ListBox
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, IntegralHeight = false, AccessibleName = "手势列表",
            BorderStyle = BorderStyle.None, ForeColor = Ink, BackColor = Color.White,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24
        };
        list.HandleCreated += (_, _) => list.ItemHeight = list.LogicalToDeviceUnits(24);
        list.DpiChangedAfterParent += (_, _) => list.ItemHeight = list.LogicalToDeviceUnits(24);
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0)
                return;
            using var background = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Tint : Color.White);
            e.Graphics.FillRectangle(background, e.Bounds);
            var bounds = e.Bounds;
            bounds.Inflate(-5, 0);
            TextRenderer.DrawText(e.Graphics, examples[e.Index].Title, e.Font ?? list.Font, bounds, Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        };
        list.Items.AddRange(examples.Select(example => example.Title).Cast<object>().ToArray());
        var title = LabelOf("", 16, bold: true);
        var source = LabelOf("", 10, bold: true, color: Accent);
        var body = LabelOf("", 10, color: Muted);
        var stage = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var details = Rows(39, 32, 10, 234, 12, 64, -1);
        details.Controls.Add(title, 0, 0);
        details.Controls.Add(source, 0, 1);
        details.Controls.Add(stage, 0, 3);
        details.Controls.Add(body, 0, 5);

        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0)
                return;
            var example = examples[list.SelectedIndex];
            title.Text = example.Title;
            source.Text = example.Source;
            body.Text = example.Description;
            if (stage.Controls.Count > 0)
            {
                var previous = stage.Controls[0];
                stage.Controls.Remove(previous);
                previous.Dispose();
            }
            stage.Controls.Add(new GestureDiagram(example.Fingers, example.Motion, example.Title, animate: true));
        };
        list.SelectedIndex = 0;

        var contents = Columns(236, 14, -1);
        contents.Controls.Add(Card(list), 0, 0);
        contents.Controls.Add(Card(details), 2, 0);
        return Page(contents, 452);
    }

    private sealed record GestureExample(string Title, int Fingers, Motion Motion, string Source, string Description);
}
