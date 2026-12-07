using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace TouchMyPad;

internal sealed record WindowsTouchpadSnapshot(
    int CursorSpeed,
    int Sensitivity,
    int MaxSupportedContacts,
    bool TouchpadPresent,
    bool LegacyTouchpadPresent,
    bool TouchpadEnabled,
    bool TouchpadActive,
    bool CanApply,
    bool IsRegistryFallback,
    WindowsTouchpadGestures? Gestures = null);

internal sealed record WindowsTouchpadGestures(
    bool TapToClick,
    bool TwoFingerTap,
    bool TwoFingerScroll,
    bool PinchToZoom,
    bool NaturalScrolling)
{
    public static WindowsTouchpadGestures MacStyle { get; } = new(
        TapToClick: true, TwoFingerTap: true, TwoFingerScroll: true, PinchToZoom: true, NaturalScrolling: true);
}

internal static class WindowsTouchpadSettings
{
    private const uint GetTouchpadParameters = 0x00AE;
    private const uint SetTouchpadParameters = 0x00AF;
    private const uint TouchpadParametersVersion1 = 1;
    private const uint UpdateUserProfile = 0x0001;
    private const uint BroadcastChange = 0x0002;
    private const string TouchpadRegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";

    private static readonly uint ParametersSize = (uint)Marshal.SizeOf<TouchpadParameters>();

    public static bool TryRead(
        [NotNullWhen(true)] out WindowsTouchpadSnapshot? settings,
        [NotNullWhen(false)] out string? error)
    {
        if (TryReadNative(out var parameters, out var nativeError))
        {
            var precisionTouchpad = parameters.SystemStatus.HasFlag(Status.PrecisionTouchpad);
            settings = new WindowsTouchpadSnapshot(
                (int)parameters.CursorSpeed,
                (int)parameters.Sensitivity,
                (int)parameters.MaxSupportedContacts,
                precisionTouchpad,
                parameters.SystemStatus.HasFlag(Status.LegacyTouchpad),
                parameters.SystemStatus.HasFlag(Status.Enabled),
                parameters.SystemStatus.HasFlag(Status.Active),
                CanApply: precisionTouchpad,
                IsRegistryFallback: false,
                Gestures: precisionTouchpad ? ReadGestures(parameters.UserPreferences) : null);
            error = null;
            return true;
        }

        if (TryReadStoredValues(out settings))
        {
            error = null;
            return true;
        }

        error = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            ? DescribeError("无法读取 Windows 触控板设置", nativeError)
            : "此 Windows 版本未提供触控板设置接口，且没有可读取的用户设置。";
        return false;
    }

    public static bool TryApply(int cursorSpeed, int sensitivity, [NotNullWhen(false)] out string? error) =>
        TryApply(cursorSpeed, sensitivity, gestures: null, out error);

    public static bool TryApply(int? cursorSpeed, int? sensitivity, WindowsTouchpadGestures? gestures,
        [NotNullWhen(false)] out string? error)
    {
        if (cursorSpeed is < 1 or > 20 || sensitivity is < 0 or > 4)
        {
            error = "指针速度须为 1–20，触控板灵敏度须为 0–4。";
            return false;
        }

        if (!TryReadNative(out var parameters, out var nativeError))
        {
            error = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
                ? DescribeError("无法读取 Windows 触控板设置", nativeError)
                : "此 Windows 版本请在系统设置中调整触控板速度和灵敏度。";
            return false;
        }

        if (!parameters.SystemStatus.HasFlag(Status.PrecisionTouchpad))
        {
            error = "Windows 当前未检测到可应用此设置的精确式触控板。";
            return false;
        }

        var updatedSpeed = (uint?)cursorSpeed ?? parameters.CursorSpeed;
        var updatedSensitivity = (uint?)sensitivity ?? parameters.Sensitivity;
        var updatedPreferences = gestures is null
            ? parameters.UserPreferences
            : WriteGestures(parameters.UserPreferences, gestures);
        if (parameters.CursorSpeed == updatedSpeed && parameters.Sensitivity == updatedSensitivity &&
            parameters.UserPreferences == updatedPreferences)
        {
            error = null;
            return true;
        }

        // The API writes the entire structure, so preserve the other settings from the fresh read.
        parameters.Version = TouchpadParametersVersion1;
        parameters.CursorSpeed = updatedSpeed;
        parameters.Sensitivity = updatedSensitivity;
        parameters.UserPreferences = updatedPreferences;
        if (!SystemParametersInfoW(SetTouchpadParameters, ParametersSize, ref parameters,
                UpdateUserProfile | BroadcastChange))
        {
            error = DescribeError("无法应用 Windows 触控板设置", Marshal.GetLastPInvokeError());
            return false;
        }

        error = null;
        return true;
    }

    public static bool TryOpenSettings([NotNullWhen(false)] out string? error)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ms-settings:devices-touchpad")
            {
                UseShellExecute = true
            });
            error = null;
            return true;
        }
        catch (Win32Exception exception)
        {
            error = DescribeError("无法打开 Windows 触控板设置", exception.NativeErrorCode);
            return false;
        }
    }

    private static bool TryReadNative(out TouchpadParameters parameters, out int error)
    {
        parameters = new TouchpadParameters { Version = TouchpadParametersVersion1 };
        var succeeded = SystemParametersInfoW(GetTouchpadParameters, ParametersSize, ref parameters, 0);
        error = succeeded ? 0 : Marshal.GetLastPInvokeError();
        return succeeded;
    }

    private static WindowsTouchpadGestures ReadGestures(Preferences preferences) => new(
        preferences.HasFlag(Preferences.TapToClick),
        preferences.HasFlag(Preferences.TwoFingerTap),
        preferences.HasFlag(Preferences.TwoFingerScroll),
        preferences.HasFlag(Preferences.PinchToZoom),
        !preferences.HasFlag(Preferences.ReverseScrolling));

    private static Preferences WriteGestures(Preferences preferences, WindowsTouchpadGestures gestures)
    {
        const Preferences mask = Preferences.TapToClick | Preferences.TwoFingerTap | Preferences.TwoFingerScroll |
            Preferences.PinchToZoom | Preferences.ReverseScrolling;
        return (preferences & ~mask)
            | (gestures.TapToClick ? Preferences.TapToClick : 0)
            | (gestures.TwoFingerTap ? Preferences.TwoFingerTap : 0)
            | (gestures.TwoFingerScroll ? Preferences.TwoFingerScroll : 0)
            | (gestures.PinchToZoom ? Preferences.PinchToZoom : 0)
            | (gestures.NaturalScrolling ? 0 : Preferences.ReverseScrolling);
    }

    private static bool TryReadStoredValues([NotNullWhen(true)] out WindowsTouchpadSnapshot? settings)
    {
        settings = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(TouchpadRegistryPath);
            if (key?.GetValue("CursorSpeed") is not int speed || speed is < 1 or > 20 ||
                key.GetValue("AAPThreshold") is not int sensitivity || sensitivity is < 0 or > 4)
            {
                return false;
            }

            settings = new WindowsTouchpadSnapshot(speed, sensitivity, MaxSupportedContacts: 0,
                TouchpadPresent: false, LegacyTouchpadPresent: false, TouchpadEnabled: false,
                TouchpadActive: false, CanApply: false, IsRegistryFallback: true);
            return true;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static string DescribeError(string message, int error) =>
        error == 0 ? $"{message}。" : $"{message}（Windows 错误 {error}：{new Win32Exception(error).Message}）。";

    [Flags]
    private enum Status : uint
    {
        PrecisionTouchpad = 1 << 0,
        LegacyTouchpad = 1 << 1,
        Enabled = 1 << 3,
        Active = 1 << 4
    }

    [Flags]
    private enum Preferences : uint
    {
        TapToClick = 1 << 2,
        TwoFingerTap = 1 << 4,
        TwoFingerScroll = 1 << 7,
        PinchToZoom = 1 << 8,
        ReverseScrolling = 1 << 9
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchpadParameters
    {
        public uint Version;
        public uint MaxSupportedContacts;
        public uint LegacyTouchpadFeatures;
        // The native structure packs each group of BOOL bitfields into a single 32-bit value.
        public Status SystemStatus;
        public Preferences UserPreferences;
        public uint Sensitivity;
        public uint CursorSpeed;
        public uint FeedbackIntensity;
        public uint ClickForceSensitivity;
        public uint RightClickZoneWidth;
        public uint RightClickZoneHeight;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint size, ref TouchpadParameters parameters,
        uint flags);
}
