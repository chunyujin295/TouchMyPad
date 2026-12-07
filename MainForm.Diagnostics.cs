namespace TouchMyPad;

internal sealed partial class MainForm
{
    private readonly Dictionary<nint, TouchpadDevice> devicesByHandle = [];
    private readonly ComboBox deviceSelector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly PadCanvas canvas = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Label deviceInfo = LabelOf("", 10, color: Muted);
    private readonly Label inputCounts = LabelOf("", 9, color: Muted);
    private readonly Label sampleStatus = LabelOf("", 9, color: Muted);
    private readonly Label reportRateMetric = LabelOf("—", 20, bold: true, color: Accent);
    private readonly Label scanRateMetric = LabelOf("—", 20, bold: true, color: Accent);
    private readonly Label frameRateMetric = LabelOf("—", 20, bold: true, color: Accent);
    private readonly Label contactsMetric = LabelOf("—", 20, bold: true, color: Accent);
    private readonly Button resetSample = ButtonOf("清空统计");
    private long unattributedReportBaseline;
    private TouchpadDevice? SelectedDevice => (deviceSelector.SelectedItem as DeviceItem)?.Device;

    private Panel BuildDiagnosticsPage()
    {
        deviceSelector.AccessibleName = "测试设备";
        deviceSelector.Margin = Padding.Empty;
        deviceSelector.SelectedIndexChanged += (_, _) =>
        {
            ClearDiagnosticSample();
            UpdateDeviceInfo();
            RefreshDiagnosticDisplay();
        };
        var toolbar = Columns(-1, 12, 92, 8, 92, 8, 130);
        toolbar.Controls.Add(deviceSelector, 0, 0);
        var refresh = ButtonOf("刷新设备");
        refresh.Click += (_, _) =>
        {
            input?.RefreshDevices();
            ReadWindowsSettings();
            SetStatus(InputStatus());
        };
        toolbar.Controls.Add(refresh, 2, 0);
        resetSample.Click += (_, _) =>
        {
            ClearDiagnosticSample();
            RefreshDiagnosticDisplay();
        };
        toolbar.Controls.Add(resetSample, 4, 0);
        var taskView = ButtonOf("任务视图排查");
        taskView.Click += (_, _) => ShowTaskViewTest();
        toolbar.Controls.Add(taskView, 6, 0);

        var monitor = Columns(-1, 16, -1);
        var map = Rows(31, -1);
        map.Controls.Add(LabelOf("实时触点", 11, bold: true), 0, 0);
        map.Controls.Add(canvas, 0, 1);
        monitor.Controls.Add(Card(map), 0, 0);
        var details = Rows(31, -1, 27, 58);
        details.Controls.Add(LabelOf("设备信息", 11, bold: true), 0, 0);
        deviceInfo.TextAlign = ContentAlignment.TopLeft;
        deviceInfo.Padding = new Padding(0, 5, 0, 0);
        details.Controls.Add(deviceInfo, 0, 1);
        details.Controls.Add(inputCounts, 0, 2);
        details.Controls.Add(sampleStatus, 0, 3);
        monitor.Controls.Add(Card(details), 2, 0);

        var metrics = Columns(-1, 10, -1, 10, -1, 10, -1);
        metrics.Controls.Add(Metric("实测回报率（Hz）", reportRateMetric), 0, 0);
        metrics.Controls.Add(Metric("设备扫描（Hz）", scanRateMetric), 2, 0);
        metrics.Controls.Add(Metric("触控帧率（FPS）", frameRateMetric), 4, 0);
        metrics.Controls.Add(Metric("实测最多触点", contactsMetric), 6, 0);

        var practice = Rows(28, -1);
        practice.Controls.Add(LabelOf("拖动试验区", 11, bold: true), 0, 0);
        practice.Controls.Add(new TextBox
        {
            Text = "开启三指拖动后，把光标放在这句话中间，再用三指滑动，试着选中一段文字。",
            AccessibleName = "拖动试验区", ReadOnly = true, Multiline = true, Dock = DockStyle.Fill,
            BackColor = Paper, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle
        }, 0, 1);
        var page = Rows(43, 12, 214, 12, 82, 32, 91);
        page.Controls.Add(toolbar, 0, 0);
        page.Controls.Add(monitor, 0, 2);
        page.Controls.Add(metrics, 0, 4);
        page.Controls.Add(LabelOf("连续滑动约 1 秒。实测回报率为 Windows 送达的 HID 报告数／秒，松手后保留最近读数。", 9, color: Muted), 0, 5);
        page.Controls.Add(Card(practice), 0, 6);
        return Page(page, 486);
    }

    private static Panel Metric(string title, Label value)
    {
        var content = Rows(22, -1);
        content.Controls.Add(LabelOf(title, 9, color: Muted), 0, 0);
        content.Controls.Add(value, 0, 1);
        return Card(content);
    }

    private void ClearDiagnosticSample()
    {
        sample.Clear();
        if (SelectedDevice is { } device)
            input?.ClearReportSample(device.Handle);
        unattributedReportBaseline = input?.UnattributedReportCount ?? 0;
    }

    private void OnDevicesChanged()
    {
        var previous = SelectedDevice?.Handle;
        devicesByHandle.Clear();
        engine.Reset();
        deviceSelector.BeginUpdate();
        deviceSelector.Items.Clear();
        var index = 0;
        var selected = 0;
        foreach (var device in input?.Devices ?? [])
        {
            devicesByHandle[device.Handle] = device;
            deviceSelector.Items.Add(new DeviceItem(device, index + 1));
            if (device.Handle == previous)
                selected = index;
            index++;
        }
        if (index > 0)
            deviceSelector.SelectedIndex = selected;
        else
            deviceSelector.Items.Add("未检测到可读取的触控板");
        if (deviceSelector.SelectedIndex < 0)
            deviceSelector.SelectedIndex = 0;
        deviceSelector.EndUpdate();
        UpdateDeviceInfo();
        RefreshDiagnosticDisplay();
        SetStatus(InputStatus());
    }

    private void UpdateDeviceInfo()
    {
        if (SelectedDevice is not { } device)
        {
            deviceInfo.Text = "请连接支持 Windows 精确式触控板的设备，再刷新列表。";
            canvas.Aspect = 1.6;
            return;
        }

        var ids = device.VendorId is { } vendor && device.ProductId is { } product ? $"{vendor:X4}:{product:X4}" : "未提供";
        var width = device.WidthMm;
        var height = device.HeightMm;
        var dimensions = width is > 0 && height is > 0 ? $"{width:0.#} × {height:0.#} mm" : "未提供";
        canvas.Aspect = width is > 0 && height is > 0 ? Math.Clamp(width.Value / height.Value, 0.5, 4) : 1.6;
        var connection = UsesUsbInterface(device) ? "USB" : "HID";
        deviceInfo.Text = $"{device.Name}\r\n{connection} 接口  {ids}\r\n触控面积  {dimensions}";
    }

    private void RefreshTouchCanvas()
    {
        var frame = sample.Latest;
        if (canvas.Frame != frame)
        {
            canvas.Frame = frame;
            canvas.Invalidate();
        }
    }

    private void RefreshDiagnosticDisplay()
    {
        RefreshTouchCanvas();
        var device = SelectedDevice;
        var reports = device is null ? default : input?.GetReportMeasurement(device.Handle) ?? default;
        var unattributed = Math.Max(0, (input?.UnattributedReportCount ?? 0) - unattributedReportBaseline);
        var measurement = sample.Measurement;
        resetSample.Enabled = device is not null;
        reportRateMetric.Text = FormatRate(reports.Hertz);
        scanRateMetric.Text = FormatRate(measurement?.ScanHertz);
        frameRateMetric.Text = FormatRate(measurement?.DecodedFramesPerSecond);
        contactsMetric.Text = sample.ContactFrameCount > 0 ? sample.MaxContacts.ToString() : "—";
        inputCounts.Text = device is null ? "" : $"触控帧 {CompactCount(sample.ContactFrameCount)} · HID 报告 {CompactCount(reports.Count)}";
        sampleStatus.Text = device switch
        {
            null => "等待触控板连接。",
            { SupportsContacts: false } when reports.Count > 0 => "此接口已收到 HID 报告，驱动未提供可读的触点。",
            { SupportsContacts: false } => "此接口未提供可读触点。也可滑动以检查是否有 HID 报告。",
            _ when sample.Latest?.Contacts.Count > 0 => $"当前 {sample.Latest.Contacts.Count} 个触点，持续滑动可稳定读数。",
            _ when reports.Hertz is not null && !reports.Live => "已保留最近读数。继续滑动可刷新回报率。",
            _ when sample.ContactFrameCount > 0 => "已收到触点。请连续滑动片刻以测量回报率。",
            _ when sample.DecodedFrameCount > 0 => "已解析报告，等待有效触点。请用指尖在触控板中央滑动。",
            _ when reports.Count > 0 => "已收到 HID 报告，当前驱动的报告尚未解析出触点。",
            _ when unattributed > 0 => "Windows 发来 HID 报告，但未标明属于哪块触控板。",
            { } known when UsesUsbInterface(known) => "等待此 USB 接口送达报告。若在用蓝牙，请确认驱动提供精确式触控板接口。",
            _ => "等待 Windows 送达 HID 报告。请在当前设备上滑动，读数会自动更新。"
        };
    }

    private static string FormatRate(double? hertz) => hertz is { } rate ? $"{rate:0.#}" : "—";

    private static string CompactCount(long count) => count >= 10_000 ? $"{count / 1000.0:0.#}k" : count.ToString();

    // The USB composite enumerator adds MI_<interface> to the device's hardware ID.
    private static bool UsesUsbInterface(TouchpadDevice device) => device.Path.Contains("&MI_", StringComparison.OrdinalIgnoreCase);

    private sealed record DeviceItem(TouchpadDevice Device, int Index)
    {
        public override string ToString() => $"{Index}. {Device.Name}{(UsesUsbInterface(Device) ? " · USB" : "")}{(Device.SupportsContacts ? "" : "（不可读取）")}";
    }
}
