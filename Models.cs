using System.Text.Json;

namespace TouchMyPad;

internal sealed record TouchpadDevice(nint Handle, string Name, string Path,
    int? VendorId, int? ProductId, double? WidthMm, double? HeightMm, bool SupportsContacts = true);
internal readonly record struct TouchContact(int Id, double X, double Y);
internal sealed record TouchFrame(nint DeviceHandle, IReadOnlyList<TouchContact> Contacts, int? ScanTime = null);

internal enum GestureAction
{
    None, LeftDrag, Shortcut, TaskView, AppWindows, DesktopPrevious, DesktopNext, ShowDesktop, OpenApps,
    Notifications, HistoryBack, HistoryForward, SmartZoom, RotateClockwise, RotateCounterclockwise, Search, SwitchApps
}
internal sealed record GestureBinding(GestureAction Action, int[]? Keys = null);
internal sealed record FingerBindings(GestureBinding Drag, GestureBinding Tap,
    GestureBinding Up, GestureBinding Down, GestureBinding Left, GestureBinding Right,
    GestureBinding? PinchIn = null, GestureBinding? PinchOut = null);

internal sealed record AppSettings(FingerBindings Three, FingerBindings Four, double DragSpeed,
    double DragThresholdMm, double SwipeThresholdMm, int ReleaseDelayMs, bool Enabled, bool MacExtras = false,
    bool UseWindowsThree = false, bool UseWindowsFour = false, bool DragAccelerationEnabled = true)
{
    private static readonly FingerBindings NoBindings = CreateBindings(false);

    internal static FingerBindings WindowsThree { get; } = NoBindings with
    {
        Tap = new(GestureAction.Search), Up = new(GestureAction.TaskView), Down = new(GestureAction.ShowDesktop),
        Left = new(GestureAction.SwitchApps), Right = new(GestureAction.SwitchApps)
    };

    internal static FingerBindings WindowsFour { get; } = WindowsThree with
    {
        Tap = new(GestureAction.Notifications),
        Left = new(GestureAction.DesktopPrevious), Right = new(GestureAction.DesktopNext)
    };

    internal static FingerBindings MacThree { get; } = CreateBindings(true);

    internal static AppSettings Defaults { get; } = new(WindowsThree with { Drag = MacThree.Drag }, WindowsFour,
        1.4, 1.2, 8, 120, false, UseWindowsFour: true);

    internal FingerBindings ActiveThree => UseWindowsThree ? NoBindings : Three;
    internal FingerBindings ActiveFour => UseWindowsFour ? NoBindings : Four;

    internal static FingerBindings MacFour { get; } = CreateBindings(false) with
    {
        Up = new(GestureAction.TaskView), Down = new(GestureAction.AppWindows),
        Left = new(GestureAction.DesktopNext), Right = new(GestureAction.DesktopPrevious),
        PinchIn = new(GestureAction.OpenApps), PinchOut = new(GestureAction.ShowDesktop)
    };

    private static FingerBindings CreateBindings(bool drag)
    {
        var none = new GestureBinding(GestureAction.None);
        return new FingerBindings(drag ? new(GestureAction.LeftDrag) : none, none, none, none, none, none);
    }
}

internal static class ProfileStore
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TouchMyPad");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static (AppSettings Settings, string? Error) Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return (AppSettings.Defaults, null);

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options)
                ?? throw new JsonException();
            return (settings with
            {
                Three = Clean(settings.Three, AppSettings.Defaults.Three),
                Four = Clean(settings.Four, AppSettings.Defaults.Four),
                DragSpeed = Math.Clamp(settings.DragSpeed, 0.3, 4),
                DragThresholdMm = Math.Clamp(settings.DragThresholdMm, 0.3, 5),
                SwipeThresholdMm = Math.Clamp(settings.SwipeThresholdMm, 3, 25),
                ReleaseDelayMs = Math.Clamp(settings.ReleaseDelayMs, 0, 500)
            }, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (AppSettings.Defaults, "无法读取已保存的配置，当前使用默认设置。");
        }
    }

    internal static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temporaryPath = FilePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, Options));
        File.Move(temporaryPath, FilePath, overwrite: true);
    }

    private static FingerBindings Clean(FingerBindings? bindings, FingerBindings fallback)
    {
        if (bindings is null)
            return fallback;

        return new FingerBindings(
            new GestureBinding(bindings.Drag?.Action == GestureAction.LeftDrag ? GestureAction.LeftDrag : GestureAction.None),
            CleanAction(bindings.Tap ?? fallback.Tap), CleanAction(bindings.Up ?? fallback.Up),
            CleanAction(bindings.Down ?? fallback.Down), CleanAction(bindings.Left ?? fallback.Left),
            CleanAction(bindings.Right ?? fallback.Right), CleanAction(bindings.PinchIn ?? fallback.PinchIn),
            CleanAction(bindings.PinchOut ?? fallback.PinchOut));
    }

    private static GestureBinding CleanAction(GestureBinding? binding)
    {
        if (binding is { Action: GestureAction.Shortcut, Keys: { Length: >= 1 and <= 5 } keys }
            && keys.All(key => key is > 0 and <= 254))
            return binding;
        if (binding is { Action: >= GestureAction.TaskView and <= GestureAction.SwitchApps })
            return new GestureBinding(binding.Action);
        return new GestureBinding(GestureAction.None);
    }
}
