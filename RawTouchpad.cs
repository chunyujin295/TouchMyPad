using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TouchMyPad;

internal sealed unsafe class RawTouchpad : IDisposable
{
    private const int WmInput = 0x00FF;
    private const int WmInputDeviceChange = 0x00FE;
    private const uint RimTypeKeyboard = 1;
    private const uint RimTypeHid = 2;
    private const uint RidInput = 0x10000003;
    private const uint RidiPreparsedData = 0x20000005;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RidiDeviceInfo = 0x2000000B;
    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevDeviceNotify = 0x00002000;
    private const ushort Digitizers = 0x0D;
    private const ushort Touchpad = 0x05;
    private const uint Failure = uint.MaxValue;
    private const int HidSuccess = 0x00110000;
    private const int HidInput = 0;

    private readonly nint windowHandle;
    private readonly RawShortcutProbe shortcutProbe;
    private readonly Dictionary<nint, DeviceState> deviceStates = new();
    private byte[] packet = new byte[512];
    private nint anonymousInputDevice;
    private nint probeTarget;
    private bool registered;
    private bool disposed;

    internal RawTouchpad(nint windowHandle)
    {
        this.windowHandle = windowHandle;
        shortcutProbe = new RawShortcutProbe();
        RefreshDevices();
    }

    internal IReadOnlyList<TouchpadDevice> Devices { get; private set; } = [];
    internal string? Error { get; private set; }
    internal long UnattributedReportCount { get; private set; }
    internal event Action<TouchFrame>? FrameReceived;
    internal event Action? DevicesChanged;

    internal ShortcutProbeReading ShortcutProbe => shortcutProbe.Reading;

    internal bool TryArmShortcutProbe(nint touchpadHandle, out string? error)
    {
        if (disposed)
        {
            error = "触控板输入监听已关闭。";
            return false;
        }

        StopShortcutProbe();
        if (!deviceStates.TryGetValue(touchpadHandle, out var state) || !TryReadDeviceList(out var entries))
        {
            error = "无法读取所选触控板的 Windows 设备接口。";
            return false;
        }

        var candidates = entries.Where(entry => entry.Type == RimTypeKeyboard ||
            (entry.Type == RimTypeHid && ReadHidInfo(entry.Handle) is { UsagePage: 0x0C, Usage: 0x01 }))
            .Select(entry => (entry.Handle, ReadDevicePath(entry.Handle), entry.Type == RimTypeKeyboard));
        if (!shortcutProbe.TryArm(state.Device.Path, candidates, out error))
            return false;
        probeTarget = touchpadHandle;
        return true;
    }

    internal void StopShortcutProbe()
    {
        probeTarget = 0;
        if (!disposed)
            shortcutProbe.Stop();
    }

    internal HidReportMeasurement GetReportMeasurement(nint device) => deviceStates.TryGetValue(device, out var state)
        ? state.Reports.GetMeasurement(Stopwatch.GetTimestamp()) : default;

    internal void ClearReportSample(nint device)
    {
        if (deviceStates.TryGetValue(device, out var state))
            state.Reports.Clear();
    }

    internal void RefreshDevices()
    {
        if (disposed)
            return;

        Error = null;
        if (!registered)
        {
            var registration = new RawInputRegistration
            {
                UsagePage = Digitizers,
                Usage = Touchpad,
                Flags = RidevInputSink | RidevDeviceNotify,
                Window = windowHandle
            };
            registered = RegisterRawInputDevices(&registration, 1, (uint)sizeof(RawInputRegistration));
            if (!registered)
                Error = $"无法监听触控板输入：{new Win32Exception().Message}";
        }

        if (TryReadDeviceList(out var entries))
        {
            ReplaceDevices(entries);
            return;
        }

        Error ??= $"无法读取触控板列表：{new Win32Exception().Message}";
        DevicesChanged?.Invoke();
    }

    private static bool TryReadDeviceList(out RawInputDevice[] entries)
    {
        // A device can arrive between querying the list length and filling the buffer.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            uint count = 0;
            if (GetRawInputDeviceList(null, &count, (uint)sizeof(RawInputDevice)) == Failure)
                break;

            entries = new RawInputDevice[count];
            if (entries.Length == 0)
                return true;

            uint read;
            fixed (RawInputDevice* buffer = entries)
                read = GetRawInputDeviceList(buffer, &count, (uint)sizeof(RawInputDevice));
            if (read != Failure)
            {
                if (read != entries.Length)
                    Array.Resize(ref entries, (int)read);
                return true;
            }
        }

        entries = [];
        return false;
    }

    private void ReplaceDevices(ReadOnlySpan<RawInputDevice> entries)
    {
        var active = new HashSet<nint>();
        foreach (var entry in entries)
        {
            if (entry.Type != RimTypeHid)
                continue;

            if (!deviceStates.TryGetValue(entry.Handle, out var state) || state.Parser is null)
            {
                var refreshed = ReadDevice(entry.Handle);
                if (refreshed is null)
                    continue;

                deviceStates[entry.Handle] = state is null ? refreshed : refreshed with { Reports = state.Reports };
            }

            active.Add(entry.Handle);
        }

        foreach (var handle in deviceStates.Keys.Where(handle => !active.Contains(handle)).ToArray())
            deviceStates.Remove(handle);
        if (probeTarget != 0 && !active.Contains(probeTarget))
            StopShortcutProbe();

        Devices = deviceStates.Values.Select(state => state.Device).OrderByDescending(device => device.SupportsContacts)
            .ThenBy(device => device.Name).ThenBy(device => device.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var readableDevices = Devices.Where(device => device.SupportsContacts).ToArray();
        anonymousInputDevice = Devices.Count == 1 ? Devices[0].Handle
            : readableDevices.Length == 1 ? readableDevices[0].Handle : 0;
        if (Devices.Count > 0 && readableDevices.Length == 0)
            Error ??= "找到了触控板，但驱动未提供可读取的多指 HID 报告。";
        DevicesChanged?.Invoke();
    }

    private static DeviceState? ReadDevice(nint handle)
    {
        if (ReadHidInfo(handle) is not { UsagePage: Digitizers, Usage: Touchpad } info)
            return null;

        var path = ReadDevicePath(handle);
        var name = ReadProductName(path) ?? $"精确式触控板 · {info.VendorId:X4}:{info.ProductId:X4}";
        var parser = ReportParser.Create(handle);
        var device = new TouchpadDevice(handle, name, path, (int)info.VendorId, (int)info.ProductId,
            parser?.WidthMm, parser?.HeightMm, parser is not null);
        return new DeviceState(device, parser);
    }

    private static RawHidDeviceInfo? ReadHidInfo(nint handle)
    {
        uint size = (uint)sizeof(RawHidDeviceInfo);
        var info = new RawHidDeviceInfo { Size = size };
        return GetRawInputDeviceInfo(handle, RidiDeviceInfo, &info, &size) != Failure && info.Type == RimTypeHid ? info : null;
    }

    internal static string ReadDevicePath(nint handle)
    {
        uint length = 0;
        if (GetRawInputDeviceInfo(handle, RidiDeviceName, null, &length) == Failure || length == 0)
            return string.Empty;

        // RIDI_DEVICENAME specifies a buffer length in characters.
        var path = new char[length];
        fixed (char* buffer = path)
            return GetRawInputDeviceInfo(handle, RidiDeviceName, buffer, &length) == Failure
                ? string.Empty : new string(path).TrimEnd('\0');
    }

    private static string? ReadProductName(string path)
    {
        if (path.Length == 0)
            return null;

        // Request only a metadata handle, sharing read and write with the system driver.
        using var handle = CreateFile(path, 0, 3, 0, 3, 0, 0);
        if (handle.IsInvalid)
            return null;

        const int capacity = 128;
        var buffer = stackalloc char[capacity];
        if (!HidD_GetProductString(handle, buffer, capacity * sizeof(char)))
            return null;

        var text = new ReadOnlySpan<char>(buffer, capacity);
        var end = text.IndexOf('\0');
        var name = (end < 0 ? text : text[..end]).Trim();
        return name.IsEmpty ? null : name.ToString();
    }

    internal void HandleMessage(int msg, nint wParam, nint lParam)
    {
        if (disposed)
            return;

        if (msg == WmInputDeviceChange)
        {
            if (wParam == 2)
                deviceStates.Remove(lParam);
            RefreshDevices();
        }
        else if (msg == WmInput)
        {
            ReadInput(lParam);
        }
    }

    private void ReadInput(nint input)
    {
        var receivedAt = Stopwatch.GetTimestamp();
        const int hidHeaderSize = 2 * sizeof(uint);
        var headerSize = (uint)sizeof(RawInputHeader);
        var prefixSize = headerSize + hidHeaderSize;
        uint size = 0;
        if (GetRawInputData(input, RidInput, null, &size, headerSize) == Failure || size < prefixSize)
            return;

        if (size > packet.Length)
            packet = new byte[size];

        fixed (byte* data = packet)
        {
            var read = GetRawInputData(input, RidInput, data, &size, headerSize);
            if (read == Failure || read < prefixSize)
                return;

            var header = (RawInputHeader*)data;
            if (header->Type != RimTypeHid)
                return;

            var hid = (uint*)(data + headerSize);
            var reportLength = hid[0];
            var reportCount = hid[1];
            if (reportLength == 0 || reportCount > (read - prefixSize) / reportLength)
                return;

            // A zero handle is also used by touchpad-generated mouse packets, filtered above.
            // A single known collection, or the only readable descriptor, can handle anonymous packets.
            var handle = header->Device == 0 ? anonymousInputDevice : header->Device;
            if (!deviceStates.TryGetValue(handle, out var state))
            {
                UnattributedReportCount += reportCount;
                return;
            }

            state.Reports.Track(reportCount, receivedAt);
            if (state.Parser is null)
                return;

            var report = data + prefixSize;
            for (uint index = 0; index < reportCount; index++, report += reportLength)
            {
                var frame = state.Parser.Read(handle, report, reportLength);
                if (frame is not null)
                    FrameReceived?.Invoke(frame);
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        shortcutProbe.Dispose();
        if (registered)
        {
            var removal = new RawInputRegistration { UsagePage = Digitizers, Usage = Touchpad, Flags = RidevRemove };
            RegisterRawInputDevices(&removal, 1, (uint)sizeof(RawInputRegistration));
        }

        deviceStates.Clear();
        Devices = [];
    }

    private sealed record DeviceState(TouchpadDevice Device, ReportParser? Parser)
    {
        internal HidReportSample Reports { get; init; } = new();
    }

    private sealed class ReportParser
    {
        private const ushort GenericDesktop = 0x01;
        private const ushort Finger = 0x22;
        private const ushort Tip = 0x42;
        private const ushort Confidence = 0x47;
        private const ushort ContactId = 0x51;
        private const ushort ContactCount = 0x54;
        private const ushort ScanTime = 0x56;
        private const ushort X = 0x30;
        private const ushort Y = 0x31;
        private const int NoField = -1;

        private readonly byte[] preparsed;
        private readonly uint reportLength;
        private readonly Dictionary<byte, Report> reports;
        private readonly HidData[] data;
        private readonly uint[] values;
        private readonly byte[] paddedReport;
        private readonly List<TouchContact> contacts = new(5);
        private readonly HashSet<int> contactIds = new(5);
        private int remaining;
        private int? frameTime;
        private long frameStarted;

        private ReportParser(byte[] preparsed, HidCaps caps, Dictionary<byte, Report> reports, uint maxDataLength)
        {
            this.preparsed = preparsed;
            this.reports = reports;
            reportLength = caps.InputReportByteLength;
            data = new HidData[maxDataLength];
            values = new uint[caps.InputDataIndices];
            paddedReport = new byte[reportLength];
            var slots = reports.Values.SelectMany(report => report.Contacts).ToArray();
            WidthMm = slots.Select(slot => slot.X.SizeMm).FirstOrDefault(size => size.HasValue);
            HeightMm = slots.Select(slot => slot.Y.SizeMm).FirstOrDefault(size => size.HasValue);
        }

        internal double? WidthMm { get; }
        internal double? HeightMm { get; }

        internal static ReportParser? Create(nint handle)
        {
            uint size = 0;
            if (GetRawInputDeviceInfo(handle, RidiPreparsedData, null, &size) == Failure || size == 0)
                return null;

            var preparsed = new byte[size];
            fixed (byte* descriptor = preparsed)
            {
                if (GetRawInputDeviceInfo(handle, RidiPreparsedData, descriptor, &size) == Failure ||
                    HidP_GetCaps(descriptor, out var caps) != HidSuccess || caps.InputReportByteLength < 2)
                    return null;

                var values = new ValueCaps[caps.InputValueCaps];
                var buttons = new ButtonCaps[caps.InputButtonCaps];
                var nodes = new LinkNode[caps.LinkCollectionNodes];
                var valueCount = caps.InputValueCaps;
                var buttonCount = caps.InputButtonCaps;
                uint nodeCount = caps.LinkCollectionNodes;
                fixed (ValueCaps* valueBuffer = values)
                fixed (ButtonCaps* buttonBuffer = buttons)
                fixed (LinkNode* nodeBuffer = nodes)
                {
                    if (valueCount == 0 || HidP_GetValueCaps(HidInput, valueBuffer, &valueCount, descriptor) != HidSuccess)
                        return null;
                    if (buttonCount > 0 && HidP_GetButtonCaps(HidInput, buttonBuffer, &buttonCount, descriptor) != HidSuccess)
                        buttonCount = 0;
                    if (nodeCount > 0 && HidP_GetLinkCollectionNodes(nodeBuffer, &nodeCount, descriptor) != HidSuccess)
                        nodes = [];
                }

                var reports = BuildReports(values[..valueCount], buttons[..buttonCount], nodes, caps.InputDataIndices);
                var maxDataLength = HidP_MaxDataListLength(HidInput, descriptor);
                return reports.Count == 0 || maxDataLength == 0 ? null : new ReportParser(preparsed, caps, reports, maxDataLength);
            }
        }

        private static Dictionary<byte, Report> BuildReports(ValueCaps[] values, ButtonCaps[] buttons, LinkNode[] nodes,
            int dataIndices)
        {
            var reports = new Dictionary<byte, Report>();
            foreach (var group in values.Where(value => value.IsAlias == 0).GroupBy(value => value.ReportId))
            {
                var fields = group.ToArray();
                var count = FindValue(fields, Digitizers, ContactCount, dataIndices);
                if (count.Index == NoField)
                    continue;

                var scan = FindValue(fields, Digitizers, ScanTime, dataIndices);
                var slots = new List<FingerSlot>();
                var collections = fields.Where(value => value.UsagePage == Digitizers && value.Contains(ContactId))
                    .Select(value => FingerCollection(value.Collection, nodes)).Distinct();
                foreach (var collection in collections)
                {
                    var fingerFields = fields.Where(value => FingerCollection(value.Collection, nodes) == collection).ToArray();
                    var id = FindValue(fingerFields, Digitizers, ContactId, dataIndices);
                    var x = FindValue(fingerFields, GenericDesktop, X, dataIndices);
                    var y = FindValue(fingerFields, GenericDesktop, Y, dataIndices);
                    var tip = FindFlag(buttons, fingerFields, nodes, group.Key, collection, Tip, dataIndices);
                    var confidence = FindFlag(buttons, fingerFields, nodes, group.Key, collection, Confidence, dataIndices);
                    if (id.Index != NoField && x.IsAxis && y.IsAxis && tip != NoField)
                        slots.Add(new FingerSlot(id.Index, tip, confidence, x, y));
                }

                if (slots.Count > 0)
                    reports[group.Key] = new Report(count.Index, scan.Index, slots.OrderBy(slot => slot.Id).ToArray());
            }

            return reports;
        }

        private static ushort FingerCollection(ushort collection, LinkNode[] nodes)
        {
            // Some descriptors put coordinate usages in a collection beneath the finger collection.
            var index = collection;
            for (var depth = 0; depth < nodes.Length && index > 0 && index < nodes.Length; depth++)
            {
                var node = nodes[index];
                if (node.UsagePage == Digitizers && node.Usage == Finger)
                    return index;
                if (node.Parent == index)
                    break;
                index = node.Parent;
            }

            return collection;
        }

        private static Field FindValue(ValueCaps[] fields, ushort page, ushort usage, int dataIndices)
        {
            foreach (var field in fields)
            {
                if (field.UsagePage != page || !field.Contains(usage))
                    continue;

                var index = field.DataIndex + usage - field.Usage;
                if (index < dataIndices)
                    return new Field(index, field.BitSize, field.LogicalMin, field.LogicalMax, field.PhysicalSizeMm);
            }

            return new Field(NoField, 0, 0, 0, null);
        }

        private static int FindFlag(ButtonCaps[] buttons, ValueCaps[] values, LinkNode[] nodes, byte reportId,
            ushort collection, ushort usage, int dataIndices)
        {
            foreach (var button in buttons)
            {
                if (button.ReportId != reportId || button.IsAlias != 0 || button.UsagePage != Digitizers ||
                    FingerCollection(button.Collection, nodes) != collection || !button.Contains(usage))
                    continue;

                var index = button.DataIndex + usage - button.Usage;
                if (index < dataIndices)
                    return index;
            }

            return FindValue(values, Digitizers, usage, dataIndices).Index;
        }

        internal TouchFrame? Read(nint handle, byte* report, uint length)
        {
            if (length > reportLength || !reports.TryGetValue(report[0], out var layout))
                return null;

            fixed (byte* descriptor = preparsed)
            fixed (HidData* dataBuffer = data)
            fixed (byte* padding = paddedReport)
            {
                if (length < reportLength)
                {
                    new ReadOnlySpan<byte>(report, (int)length).CopyTo(paddedReport);
                    paddedReport.AsSpan((int)length).Clear();
                    report = padding;
                }

                var count = (uint)data.Length;
                if (HidP_GetData(HidInput, dataBuffer, &count, descriptor, report, reportLength) != HidSuccess)
                    return null;

                // HidP_GetData omits buttons that are off.
                Array.Clear(values);
                foreach (var item in data.AsSpan(0, (int)count))
                {
                    if (item.DataIndex < values.Length)
                        values[item.DataIndex] = item.RawValue;
                }
            }

            var contactCount = values[layout.ContactCount];
            if (contactCount > 32)
                return null;

            int? scanTime = layout.ScanTime == NoField ? null : (int)(values[layout.ScanTime] & 0xFFFF);
            // In hybrid mode only the first packet has the total count. Every continuation
            // uses count zero and the same scan time, and contains further contact slots.
            if (contactCount > 0)
            {
                remaining = (int)contactCount;
                frameTime = scanTime;
                frameStarted = Environment.TickCount64;
                contacts.Clear();
                contactIds.Clear();
            }
            else if (remaining == 0 || scanTime != frameTime || Environment.TickCount64 - frameStarted > 100)
            {
                remaining = 0;
                contacts.Clear();
                contactIds.Clear();
                return new TouchFrame(handle, Array.Empty<TouchContact>(), scanTime);
            }

            foreach (var slot in layout.Contacts.AsSpan(0, Math.Min(remaining, layout.Contacts.Length)))
            {
                var id = unchecked((int)values[slot.Id]);
                if ((values[slot.Tip] & 0xFF) != 0 &&
                    (slot.Confidence == NoField || (values[slot.Confidence] & 0xFF) != 0) &&
                    contactIds.Add(id))
                {
                    contacts.Add(new TouchContact(id, slot.X.Normalize(values[slot.X.Index]), slot.Y.Normalize(values[slot.Y.Index])));
                }

                remaining--;
            }

            return remaining == 0 ? new TouchFrame(handle, contacts.ToArray(), frameTime) : null;
        }

        private sealed record Report(int ContactCount, int ScanTime, FingerSlot[] Contacts);
        private readonly record struct FingerSlot(int Id, int Tip, int Confidence, Field X, Field Y);
        private readonly record struct Field(int Index, int Bits, int Min, int Max, double? SizeMm)
        {
            internal bool IsAxis => Index != NoField && Bits is > 0 and <= 32 && Max > Min;

            internal double Normalize(uint raw)
            {
                double value = raw;
                if (Min < 0)
                {
                    var shift = 32 - Bits;
                    value = unchecked((int)(raw << shift)) >> shift;
                }

                return Math.Clamp((value - Min) / (Max - (double)Min), 0, 1);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputRegistration
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public nint Handle;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nuint WParam;
    }

    // RID_DEVICE_INFO includes a union; the mouse and keyboard members reserve 24 bytes.
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    private struct RawHidDeviceInfo
    {
        public uint Size;
        public uint Type;
        public uint VendorId;
        public uint ProductId;
        public uint Version;
        public ushort UsagePage;
        public ushort Usage;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(4)] public ushort InputReportByteLength;
        [FieldOffset(44)] public ushort LinkCollectionNodes;
        [FieldOffset(46)] public ushort InputButtonCaps;
        [FieldOffset(48)] public ushort InputValueCaps;
        [FieldOffset(50)] public ushort InputDataIndices;
    }

    // The union at offset 56 stores both a single usage and a usage range in these layouts.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct ValueCaps
    {
        [FieldOffset(0)] public ushort UsagePage;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte IsAlias;
        [FieldOffset(6)] public ushort Collection;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(32)] public uint UnitExponent;
        [FieldOffset(36)] public uint Unit;
        [FieldOffset(40)] public int LogicalMin;
        [FieldOffset(44)] public int LogicalMax;
        [FieldOffset(48)] public int PhysicalMin;
        [FieldOffset(52)] public int PhysicalMax;
        [FieldOffset(56)] public ushort Usage;
        [FieldOffset(58)] public ushort UsageMax;
        [FieldOffset(68)] public ushort DataIndex;

        public readonly bool Contains(ushort usage) => usage == Usage || (IsRange != 0 && usage > Usage && usage <= UsageMax);

        public readonly double? PhysicalSizeMm
        {
            get
            {
                // HID length units: SI linear centimetres and English linear inches.
                double millimetresPerUnit = Unit switch { 0x11 => 10, 0x13 => 25.4, _ => 0 };
                var exponent = (int)(UnitExponent & 0xF);
                if (exponent >= 8)
                    exponent -= 16;

                var size = (PhysicalMax - (double)PhysicalMin) * millimetresPerUnit * Math.Pow(10, exponent);
                return size > 0 ? size : null;
            }
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct ButtonCaps
    {
        [FieldOffset(0)] public ushort UsagePage;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte IsAlias;
        [FieldOffset(6)] public ushort Collection;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(56)] public ushort Usage;
        [FieldOffset(58)] public ushort UsageMax;
        [FieldOffset(68)] public ushort DataIndex;

        public readonly bool Contains(ushort usage) => usage == Usage || (IsRange != 0 && usage > Usage && usage <= UsageMax);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinkNode
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort Parent;
        public ushort NumberOfChildren;
        public ushort NextSibling;
        public ushort FirstChild;
        public uint Flags;
        public nint UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidData
    {
        public ushort DataIndex;
        public ushort Reserved;
        public uint RawValue;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RawInputRegistration* devices, uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(RawInputDevice* list, uint* count, uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, void* data, uint* size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint input, uint command, void* data, uint* size, uint headerSize);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint access, uint sharing, nint security,
        uint disposition, uint attributes, nint template);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetProductString(SafeFileHandle device, void* buffer, uint size);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(byte* descriptor, out HidCaps capabilities);

    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(int type, ValueCaps* capabilities, ushort* count, byte* descriptor);

    [DllImport("hid.dll")]
    private static extern int HidP_GetButtonCaps(int type, ButtonCaps* capabilities, ushort* count, byte* descriptor);

    [DllImport("hid.dll")]
    private static extern int HidP_GetLinkCollectionNodes(LinkNode* nodes, uint* count, byte* descriptor);

    [DllImport("hid.dll")]
    private static extern uint HidP_MaxDataListLength(int type, byte* descriptor);

    [DllImport("hid.dll")]
    private static extern int HidP_GetData(int type, HidData* data, uint* count, byte* descriptor, byte* report, uint length);
}
