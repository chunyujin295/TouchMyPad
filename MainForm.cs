using System.Diagnostics;

namespace TouchMyPad;

internal sealed partial class MainForm : Form
{
    private static readonly Color Ink = Color.FromArgb(26, 38, 63);
    private static readonly Color Muted = Color.FromArgb(76, 92, 118);
    private static readonly Color Accent = Color.FromArgb(55, 77, 188);
    private static readonly Color Paper = Color.FromArgb(245, 248, 253);
    private static readonly Color Sidebar = Color.FromArgb(231, 237, 248);
    private static readonly Color Tint = Color.FromArgb(224, 231, 255);
    private readonly GestureEngine engine = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 25 };
    private readonly Panel pageHost = new() { Dock = DockStyle.Fill };
    private readonly Label pageTitle = LabelOf("", 23, bold: true);
    private readonly Label pageDescription = LabelOf("", 10, color: Muted);
    private readonly Label appStatus = LabelOf("", 10, color: Muted);
    private readonly Button toggle = ButtonOf("启动手势", primary: true);
    private readonly ToolStripMenuItem trayToggle = new("启动手势");
    private readonly CheckBox startup = new()
    {
        Text = "随 Windows 登录启动", AutoCheck = false, Dock = DockStyle.Fill, Margin = Padding.Empty
    };
    private readonly ToolStripMenuItem trayStartup = new("随 Windows 登录启动");
    private readonly NotifyIcon tray;
    private readonly Icon trayIcon;
    private readonly Panel[] pages;
    private readonly Button[] navigation;
    private readonly PadSample sample = new();
    private AppSettings settings;
    private RawTouchpad? input;
    private long lastRefresh;
    private bool stopping;
    private bool restoreRawInput;

    internal MainForm()
    {
        var (profile, error) = ProfileStore.Load();
        settings = profile;
        SuspendLayout();
        Text = "TouchMyPad · 触控板工作台";
        BackColor = Paper;
        ForeColor = Ink;
        Font = new Font("Microsoft YaHei UI", 10);
        MinimumSize = new Size(860, 630);
        Size = new Size(1050, 795);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Program.AppIcon;

        pages = [BuildGesturesPage(), BuildDiagnosticsPage(), BuildTuningPage(), BuildGuidePage()];
        navigation = [ButtonOf("手势设置"), ButtonOf("设备诊断"), ButtonOf("性能调校"), ButtonOf("手势图解")];
        BuildShell();
        ShowPage(0);
        toggle.Click += (_, _) => ToggleGestures();
        trayToggle.Click += (_, _) => ToggleGestures();
        startup.Click += (_, _) => ToggleStartup();
        trayStartup.Click += (_, _) => ToggleStartup();
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 TouchMyPad", null, (_, _) => ShowFromTray());
        menu.Items.Add(trayToggle);
        menu.Items.Add(trayStartup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => { stopping = true; Close(); });
        menu.Opening += (_, _) => ReadStartupPreference();
        trayIcon = new Icon(Program.AppIcon, SystemInformation.SmallIconSize);
        tray = new NotifyIcon { Icon = trayIcon, Text = "TouchMyPad", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowFromTray();
        engine.StatusChanged += SetStatus;
        engine.ActionTriggered += OnGestureAction;

        ConnectRawInput();
        ReadWindowsSettings();
        ReadStartupPreference();
        UpdateToggle();
        SetStatus(error ?? InputStatus());
        timer.Tick += (_, _) => OnTick();
        timer.Start();
        ResumeLayout(true);
    }

    protected override void WndProc(ref Message message)
    {
        input?.HandleMessage(message.Msg, message.WParam, message.LParam);
        if (message.Msg == 0x0218) // WM_POWERBROADCAST
            engine?.Reset();
        base.WndProc(ref message);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        restoreRawInput = RecreatingHandle && input is not null;
        if (restoreRawInput)
        {
            engine.Reset();
            input?.Dispose();
            input = null;
        }
        base.OnHandleDestroyed(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (restoreRawInput)
        {
            restoreRawInput = false;
            ConnectRawInput();
        }
    }

    private void ConnectRawInput()
    {
        input = new RawTouchpad(Handle);
        input.FrameReceived += OnFrame;
        input.DevicesChanged += OnDevicesChanged;
        OnDevicesChanged();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!stopping && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            timer.Stop();
            engine.Dispose();
            input?.Dispose();
            input = null;
            tray.Dispose();
            trayIcon.Dispose();
            timer.Dispose();
        }
        base.OnFormClosing(e);
    }

    private void BuildShell()
    {
        var shell = Columns(194, -1);
        var sidebar = Rows(98, 49, 49, 49, 49, 20, 48, 40, -1, 51);
        sidebar.BackColor = Sidebar;
        sidebar.Padding = new Padding(18, 16, 18, 12);
        var brand = Rows(34, 25);
        brand.Margin = new Padding(9, 12, 0, 0);
        brand.Controls.Add(LabelOf("TouchMyPad", 15, bold: true), 0, 0);
        brand.Controls.Add(LabelOf("触控板工具", 9, color: Muted), 0, 1);
        sidebar.Controls.Add(brand, 0, 0);
        for (var i = 0; i < navigation.Length; i++)
        {
            var index = i;
            var button = navigation[i];
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Padding = new Padding(11, 0, 0, 0);
            button.Margin = new Padding(0, 4, 0, 4);
            button.Click += (_, _) => ShowPage(index);
            sidebar.Controls.Add(button, 0, i + 1);
        }

        var windows = ButtonOf("Windows 设置");
        windows.AccessibleName = "打开 Windows 触控板设置";
        windows.Click += (_, _) => OpenWindowsSettings();
        sidebar.Controls.Add(windows, 0, 6);
        sidebar.Controls.Add(startup, 0, 7);
        sidebar.Controls.Add(toggle, 0, 9);

        var body = Rows(98, -1, 43);
        var header = Rows(44, 30);
        header.Padding = new Padding(26, 15, 24, 0);
        header.Controls.Add(pageTitle, 0, 0);
        header.Controls.Add(pageDescription, 0, 1);
        body.Controls.Add(header, 0, 0);
        body.Controls.Add(pageHost, 0, 1);
        appStatus.Padding = new Padding(27, 0, 14, 0);
        appStatus.BackColor = Sidebar;
        body.Controls.Add(appStatus, 0, 2);
        shell.Controls.Add(sidebar, 0, 0);
        shell.Controls.Add(body, 1, 0);
        Controls.Add(shell);
        foreach (var page in pages)
            pageHost.Controls.Add(page);
    }

    private void ShowPage(int page)
    {
        for (var i = 0; i < pages.Length; i++)
        {
            pages[i].Visible = i == page;
            navigation[i].BackColor = i == page ? Tint : Sidebar;
            navigation[i].ForeColor = i == page ? Accent : Ink;
        }
        (pageTitle.Text, pageDescription.Text) = page switch
        {
            0 => ("手势设置", "载入 macOS 方案，或逐项自定义三指和四指动作。"),
            1 => ("设备诊断", "滑动触控板即可查看实时触点和输入帧率。"),
            2 => ("性能调校", "调整拖动手感，读取和应用 Windows 的触控板参数。"),
            _ => ("手势图解", "选择手势，看手指位置、移动方向和 Windows 对应动作。")
        };
        if (page == 2 && input is not null)
            ReadWindowsSettings();
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ToggleGestures()
    {
        if (settings.Enabled)
        {
            settings = settings with { Enabled = false };
            engine.Reset();
            if (!ApplySettings(settings, "应用手势已暂停。"))
            {
                UpdateToggle();
                SetStatus("本次运行已暂停手势，但无法保存暂停状态。");
            }
        }
        else
            ApplySettings(settings with { Enabled = true }, "应用手势已启动。");
    }

    private void ReadStartupPreference()
    {
        startup.Enabled = trayStartup.Enabled = WindowsStartup.TryRead(out var enabled, out var error);
        startup.Checked = trayStartup.Checked = enabled;
        startup.AccessibleDescription = error;
        trayStartup.ToolTipText = error ?? "";
    }

    private void ToggleStartup()
    {
        var enable = !startup.Checked;
        if (!WindowsStartup.TrySet(enable, out var error))
        {
            if (Visible)
                SetStatus(error);
            else
                MessageBox.Show(error, "TouchMyPad", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReadStartupPreference();
        SetStatus(enable ? "已启用登录启动。" : "已关闭登录启动。");
    }

    private void UpdateToggle()
    {
        toggle.Text = settings.Enabled ? "暂停手势" : "启动手势";
        trayToggle.Text = toggle.Text;
    }

    private bool ApplySettings(AppSettings replacement, string message)
    {
        try
        {
            ProfileStore.Save(replacement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("无法保存配置，请检查本地应用数据目录的写入权限。");
            return false;
        }
        engine.Reset();
        settings = replacement;
        UpdateToggle();
        SetStatus(message);
        return true;
    }

    private void OpenWindowsSettings()
    {
        if (!WindowsTouchpadSettings.TryOpenSettings(out var error))
            SetStatus(error ?? "无法打开 Windows 触控板设置。");
    }

    private void ShowWindowsGestureHelp() => WindowsGestureHelp.Show(this);

    private void OnFrame(TouchFrame frame)
    {
        if (SelectedDevice?.Handle == frame.DeviceHandle)
            sample.Track(frame);
        taskViewTest?.Observe(frame);
        if (settings.Enabled && devicesByHandle.TryGetValue(frame.DeviceHandle, out var device))
            engine.Process(frame, device, settings);
    }

    private void OnTick()
    {
        engine.Tick();
        sample.Tick();
        if (!pages[1].Visible)
            return;
        if (lastRefresh != 0 && Stopwatch.GetElapsedTime(lastRefresh).TotalMilliseconds < 95)
        {
            RefreshTouchCanvas();
            return;
        }
        lastRefresh = Stopwatch.GetTimestamp();
        RefreshDiagnosticDisplay();
    }

    private void SetStatus(string text) => appStatus.Text = text;

    private string InputStatus()
    {
        if (input?.Error is { } error)
            return error;
        var readable = input?.Devices.Count(device => device.SupportsContacts) ?? 0;
        return readable > 0 ? $"发现 {readable} 个支持多指报告的接口。可在「设备诊断」确认是否有实时输入。"
            : "等待精确式触控板。连接设备后可在「设备诊断」刷新列表。";
    }

    private static TableLayoutPanel Rows(params int[] heights)
    {
        var table = NewTable(1, heights.Length);
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in heights)
            table.RowStyles.Add(height < 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        return table;
    }

    private static TableLayoutPanel Columns(params int[] widths)
    {
        var table = NewTable(widths.Length, 1);
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var width in widths)
            table.ColumnStyles.Add(width < 0 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, width));
        return table;
    }

    private static TableLayoutPanel NewTable(int columns, int rows) => new()
    {
        RowCount = rows, ColumnCount = columns, Dock = DockStyle.Fill,
        Margin = Padding.Empty, Padding = Padding.Empty
    };

    private static Panel Page(Control content, int height)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(26, 0, 26, 14) };
        content.Dock = DockStyle.Top;
        content.Height = height;
        scroll.Controls.Add(content);
        return scroll;
    }

    private static Panel Card(Control content, Padding? margin = null)
    {
        var panel = new Panel
        {
            BackColor = Color.White, Dock = DockStyle.Fill, Padding = new Padding(17, 10, 17, 10),
            Margin = margin ?? Padding.Empty
        };
        panel.Controls.Add(content);
        return panel;
    }

    private static Label LabelOf(string text, float size, bool bold = false, Color? color = null) => new()
    {
        Text = text, Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        ForeColor = color ?? Ink, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Margin = Padding.Empty, UseMnemonic = false, AutoEllipsis = true
    };

    private static Button ButtonOf(string text, bool primary = false) => new()
    {
        Text = text, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3),
        BackColor = primary ? Accent : Sidebar, ForeColor = primary ? Color.White : Ink,
        FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderSize = 0 }, Cursor = Cursors.Hand
    };
}
