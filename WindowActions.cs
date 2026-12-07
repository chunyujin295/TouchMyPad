using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TouchMyPad;

internal static class WindowActions
{
    internal static nint ForegroundWindow => Native.GetForegroundWindow();

    internal static bool SupportsPdfRotation(nint window)
    {
        var image = ImagePath(ProcessId(window));
        var name = Path.GetFileName(image);
        return string.Equals(name, "msedge.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "chrome.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static List<AppWindow> GetAppWindows(nint foreground)
    {
        var images = new Dictionary<uint, string?>();
        var activeProcess = ResolveProcess(foreground);
        var activeImage = FindImage(activeProcess);
        var results = new List<AppWindow>();
        Native.EnumWindows((window, _) =>
        {
            if (!IsTaskWindow(window))
                return true;

            var process = ResolveProcess(window);
            if (window == foreground || (activeProcess != 0 && process == activeProcess) ||
                (activeImage is not null && string.Equals(FindImage(process), activeImage, StringComparison.OrdinalIgnoreCase)))
            {
                var title = new StringBuilder(512);
                if (Native.GetWindowText(window, title, title.Capacity) > 0)
                    results.Add(new AppWindow(window, title.ToString(), window == foreground));
            }

            return true;
        }, 0);
        return results;

        string? FindImage(uint process)
        {
            if (!images.TryGetValue(process, out var image))
                images.Add(process, image = ImagePath(process));
            return image;
        }

        uint ResolveProcess(nint window)
        {
            var process = ProcessId(window);
            if (!string.Equals(Path.GetFileName(FindImage(process)), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                return process;

            // Packaged apps can share ApplicationFrameHost. Find the process providing this window's content.
            var contentProcess = 0u;
            Native.EnumChildWindows(window, (child, _) =>
            {
                var candidate = ProcessId(child);
                if (candidate == 0 || candidate == process)
                    return true;
                contentProcess = candidate;
                return false;
            }, 0);
            return contentProcess;
        }
    }

    internal static bool Activate(nint window)
    {
        if (Native.IsIconic(window))
            Native.ShowWindowAsync(window, 9); // SW_RESTORE
        return Native.SetForegroundWindow(window) || Native.GetForegroundWindow() == window;
    }

    private static bool IsTaskWindow(nint window)
    {
        const int extendedStyleIndex = -20;
        const int toolWindowStyle = 0x80;
        const int applicationWindowStyle = 0x40000;
        const uint ownerWindow = 4;
        const uint cloakedAttribute = 14;
        if (!Native.IsWindowVisible(window))
            return false;

        var style = Native.GetWindowLong(window, extendedStyleIndex);
        return ((style & applicationWindowStyle) != 0 ||
                ((style & toolWindowStyle) == 0 && Native.GetWindow(window, ownerWindow) == 0)) &&
            (Native.DwmGetWindowAttribute(window, cloakedAttribute, out var cloaked, sizeof(int)) != 0 || cloaked == 0);
    }

    private static uint ProcessId(nint window)
    {
        Native.GetWindowThreadProcessId(window, out var processId);
        return processId;
    }

    private static string? ImagePath(uint processId)
    {
        if (processId == 0)
            return null;

        using var process = Native.OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
        var image = new StringBuilder(2048);
        var length = image.Capacity;
        return !process.IsInvalid && Native.QueryFullProcessImageName(process, 0, image, ref length) ? image.ToString() : null;
    }

    internal sealed record AppWindow(nint Handle, string Title, bool Current)
    {
        public override string ToString() => Current ? $"{Title}（当前）" : Title;
    }

    private static class Native
    {
        internal delegate bool EnumWindow(nint window, nint parameter);

        [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint window, int command);
        [DllImport("user32.dll")] internal static extern bool IsIconic(nint window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")] internal static extern nint GetWindow(nint window, uint command);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowLong(nint window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(nint window, StringBuilder title, int length);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindow callback, nint parameter);
        [DllImport("user32.dll")] internal static extern bool EnumChildWindows(nint window, EnumWindow callback, nint parameter);
        [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
        [DllImport("kernel32.dll")] internal static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder filename, ref int length);
    }
}

internal sealed class AppWindowSwitcher
{
    private Form? _picker;

    internal string Open()
    {
        if (_picker is not null)
        {
            Close();
            return "已关闭应用窗口列表";
        }

        var foreground = WindowActions.ForegroundWindow;
        if (foreground == 0)
            return "未找到当前应用窗口";

        var windows = WindowActions.GetAppWindows(foreground);
        if (windows.Count == 0)
            return "当前应用没有可列出的窗口";

        var picker = new Form
        {
            Text = "当前应用的窗口", Font = SystemFonts.MessageBoxFont,
            Icon = Program.AppIcon,
            FormBorderStyle = FormBorderStyle.FixedToolWindow, ShowInTaskbar = false, TopMost = true,
            StartPosition = FormStartPosition.Manual, ClientSize = new Size(435, 245), AutoScaleMode = AutoScaleMode.Dpi
        };
        var screen = Screen.FromHandle(foreground).WorkingArea;
        picker.Location = new Point(screen.Left + (screen.Width - picker.Width) / 2,
            screen.Top + (screen.Height - picker.Height) / 2);
        var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false, AccessibleName = "当前应用的窗口" };
        list.Items.AddRange(windows.Cast<object>().ToArray());
        list.SelectedIndex = Math.Max(0, windows.FindIndex(window => !window.Current));
        var close = new Button { Text = "关闭", Width = 74, Height = 31 };
        var activate = new Button { Text = "切换", Width = 74, Height = 31 };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 41, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close);
        buttons.Controls.Add(activate);
        picker.Padding = new Padding(12);
        picker.Controls.Add(list);
        picker.Controls.Add(buttons);
        picker.AcceptButton = activate;
        picker.CancelButton = close;
        close.Click += (_, _) => picker.Close();
        activate.Click += (_, _) => ActivateSelected();
        list.DoubleClick += (_, _) => ActivateSelected();
        picker.FormClosed += (_, _) => _picker = null;
        _picker = picker;
        picker.Show();
        picker.Activate();
        list.Focus();
        return "已显示当前应用的窗口";

        void ActivateSelected()
        {
            if (list.SelectedItem is not WindowActions.AppWindow window)
                return;

            if (WindowActions.Activate(window.Handle))
                picker.Close();
            else
                picker.Text = "当前应用的窗口 · 切换失败";
        }
    }

    internal void Close() => _picker?.Close();
}
