using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TouchMyPad;

internal readonly record struct ShortcutProbeReading(bool Armed, int RemainingSeconds,
    int KeyboardInterfaces, int HardwareWinTabCount, int ConsumerPacketCount, int ConsumerInterfaces);

internal sealed unsafe class RawShortcutProbe : NativeWindow, IDisposable
{
    private const int DurationSeconds = 45;
    private const int WmInput = 0x00FF;
    private const uint RawKeyboardType = 1;
    private const uint RawHidType = 2;
    private const uint RawInput = 0x10000003;
    private const uint RawHeader = 0x10000005;
    private const uint InputSink = 0x00000100;
    private const uint Remove = 0x00000001;
    private const int InsufficientBuffer = 122;
    private const uint GuidPropertyType = 0x0000000D;
    private static readonly Guid ComputerContainer = new("00000000-0000-0000-ffff-ffffffffffff");
    private static readonly DevicePropertyKey ContainerIdKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

    private readonly Dictionary<nint, KeyboardState> keyboards = [];
    private readonly Dictionary<nint, string> consumerPaths = [];
    private readonly System.Windows.Forms.Timer timer = new();
    private long expiresAt;
    private bool registeredKeyboard;
    private bool registeredConsumer;
    private int matchedKeyboards;
    private int matchedConsumers;
    private int hardwareWinTabCount;
    private int consumerPacketCount;

    internal RawShortcutProbe() => timer.Tick += (_, _) => Stop();

    internal ShortcutProbeReading Reading
    {
        get
        {
            var remaining = Math.Max(0, expiresAt - Environment.TickCount64);
            if (remaining == 0 && expiresAt != 0)
                Stop();
            return new ShortcutProbeReading(remaining != 0, (int)((remaining + 999) / 1000),
                matchedKeyboards, hardwareWinTabCount, consumerPacketCount, matchedConsumers);
        }
    }

    internal bool TryArm(string touchpadPath, IEnumerable<(nint Handle, string Path, bool Keyboard)> candidates, out string? error)
    {
        Stop();
        matchedKeyboards = matchedConsumers = hardwareWinTabCount = consumerPacketCount = 0;
        if (registeredKeyboard || registeredConsumer)
        {
            error = "上一轮快捷键来源测试尚未解除，请稍后重试。";
            return false;
        }
        if (FindContainer(touchpadPath) is not { } container)
        {
            error = "Windows 未提供可验证的触控板设备容器。";
            return false;
        }

        foreach (var (handle, path, keyboard) in candidates)
        {
            if (handle == 0 || FindContainer(path) != container)
                continue;
            if (keyboard)
                keyboards.TryAdd(handle, new KeyboardState(path));
            else
                consumerPaths.TryAdd(handle, path);
        }
        matchedKeyboards = keyboards.Count;
        matchedConsumers = consumerPaths.Count;
        if (matchedKeyboards == 0 && matchedConsumers == 0)
        {
            error = "此触控板没有可验证的同设备键盘或消费控制接口。";
            return false;
        }

        try
        {
            // Separate destination keeps consumer packets out of the touchpad listener, even with no device handle.
            CreateHandle(new CreateParams { Parent = new nint(-3) }); // HWND_MESSAGE
        }
        catch (Win32Exception ex)
        {
            Stop();
            error = $"无法创建快捷键诊断窗口：{ex.Message}";
            return false;
        }

        registeredKeyboard = matchedKeyboards != 0;
        registeredConsumer = matchedConsumers != 0;
        if (!SetRegistration(InputSink, Handle))
        {
            error = $"无法开始快捷键来源测试：{new Win32Exception().Message}";
            Stop();
            return false;
        }

        expiresAt = Environment.TickCount64 + DurationSeconds * 1000;
        timer.Interval = DurationSeconds * 1000;
        timer.Start();
        error = null;
        return true;
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmInput && expiresAt != 0 && Environment.TickCount64 < expiresAt)
            ReadInput(message.LParam);
        base.WndProc(ref message);
    }

    private void ReadInput(nint input)
    {
        var headerSize = (uint)sizeof(InputHeader);
        var size = headerSize;
        InputHeader header;
        if (GetRawInputData(input, RawHeader, &header, &size, headerSize) != headerSize || header.Device == 0)
            return;

        if (header.Type == RawHidType && consumerPaths.TryGetValue(header.Device, out var path) && IsSamePath(header.Device, path))
            ObserveConsumerPacket();
        else if (header.Type == RawKeyboardType && keyboards.TryGetValue(header.Device, out var keyboard) && IsSamePath(header.Device, keyboard.Path))
            ReadKeyboard(input, header.Device, headerSize);
    }

    private static bool IsSamePath(nint device, string path) =>
        string.Equals(path, RawTouchpad.ReadDevicePath(device), StringComparison.OrdinalIgnoreCase);

    private void ReadKeyboard(nint input, nint device, uint headerSize)
    {
        // Unmatched devices never reach this read. The stack buffer is scoped to this single keyboard message.
        const uint capacity = 64;
        var bytes = stackalloc byte[(int)capacity];
        var size = capacity;
        var read = GetRawInputData(input, RawInput, bytes, &size, headerSize);
        if (read == uint.MaxValue || read < headerSize + sizeof(KeyboardInput))
            return;

        var keyboard = (KeyboardInput*)(bytes + headerSize);
        const ushort breakFlag = 0x01;
        if (keyboard->MakeCode != 0xFF)
            ObserveKey(device, keyboard->VirtualKey, (keyboard->Flags & breakFlag) != 0);
    }

    internal void ObserveKey(nint handle, ushort virtualKey, bool released)
    {
        if (keyboards.TryGetValue(handle, out var keyboard) && keyboard.Observe(virtualKey, released))
            hardwareWinTabCount++;
    }

    internal void ObserveConsumerPacket() => consumerPacketCount++;

    internal void Stop()
    {
        expiresAt = 0;
        keyboards.Clear();
        consumerPaths.Clear();
        timer.Stop();
        if (registeredKeyboard || registeredConsumer)
        {
            if (!SetRegistration(Remove, 0))
            {
                // Stop inspecting input immediately and retry unregistering if the OS rejected the call.
                timer.Interval = 1000;
                timer.Start();
                return;
            }
            registeredKeyboard = registeredConsumer = false;
        }
        if (Handle != 0)
            DestroyHandle();
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
        if (Handle != 0)
            DestroyHandle();
    }

    private bool SetRegistration(uint flags, nint target)
    {
        var entries = stackalloc RawRegistration[2];
        uint count = 0;
        if (registeredKeyboard)
            entries[count++] = new RawRegistration(0x01, 0x06, flags, target); // Generic Desktop / Keyboard
        if (registeredConsumer)
            entries[count++] = new RawRegistration(0x0C, 0x01, flags, target); // Consumer / Consumer Control
        return RegisterRawInputDevices(entries, count, (uint)sizeof(RawRegistration));
    }

    private static Guid? FindContainer(string path)
    {
        if (path.Length == 0)
            return null;

        var set = SetupDiCreateDeviceInfoList(0, 0);
        if (set == new nint(-1))
            return null;
        try
        {
            var deviceInterface = new DeviceInterface { Size = (uint)sizeof(DeviceInterface) };
            if (!SetupDiOpenDeviceInterface(set, path, 0, &deviceInterface))
                return null;

            // SetupAPI returns the device node even when no path string buffer is supplied.
            var device = new DeviceInfo { Size = (uint)sizeof(DeviceInfo) };
            if (!SetupDiGetDeviceInterfaceDetail(set, &deviceInterface, 0, 0, 0, &device) &&
                Marshal.GetLastPInvokeError() != InsufficientBuffer)
                return null;

            var key = ContainerIdKey;
            Guid id;
            var size = (uint)sizeof(Guid);
            if (!SetupDiGetDeviceProperty(set, &device, &key, out var type, &id, size, out var written, 0) ||
                type != GuidPropertyType || written != size || id == Guid.Empty || id == ComputerContainer)
                return null;
            return id;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private sealed class KeyboardState(string path)
    {
        private bool leftWindows;
        private bool rightWindows;
        private bool tabHeld;

        internal string Path { get; } = path;

        internal bool Observe(ushort key, bool released)
        {
            switch (key)
            {
                case 0x5B: // VK_LWIN
                    leftWindows = !released;
                    break;
                case 0x5C: // VK_RWIN
                    rightWindows = !released;
                    break;
                case 0x09: // VK_TAB
                    var chord = !released && !tabHeld && (leftWindows || rightWindows);
                    tabHeld = !released;
                    return chord;
            }
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawRegistration(ushort UsagePage, ushort Usage, uint Flags, nint Target);

    [StructLayout(LayoutKind.Sequential)]
    private struct InputHeader
    {
        internal uint Type;
        internal uint Size;
        internal nint Device;
        internal nuint Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort MakeCode;
        internal ushort Flags;
        internal ushort Reserved;
        internal ushort VirtualKey;
        internal uint Message;
        internal uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DevicePropertyKey(Guid Format, uint PropertyId);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterface
    {
        internal uint Size;
        internal Guid ClassId;
        internal uint Flags;
        internal nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        internal uint Size;
        internal Guid ClassId;
        internal uint DevInst;
        internal nuint Reserved;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RawRegistration* devices, uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint input, uint command, void* data, uint* size, uint headerSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern nint SetupDiCreateDeviceInfoList(nint classId, nint parent);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiOpenDeviceInterfaceW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInterface(nint set, string path, uint flags, DeviceInterface* data);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(nint set, DeviceInterface* data, nint detail, uint size,
        nint requiredSize, DeviceInfo* device);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceProperty(nint set, DeviceInfo* device, DevicePropertyKey* key, out uint type,
        Guid* propertyBuffer, uint size, out uint written, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
}
