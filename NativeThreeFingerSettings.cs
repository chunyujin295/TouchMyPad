using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace TouchMyPad;

internal sealed record NativeThreeFingerStatus(bool HasBackup, bool ValuesAreDisabled);

internal static class NativeThreeFingerSettings
{
    internal const string TouchpadPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    internal const string BackupPath = @"Software\TouchMyPad\NativeThreeFingerBackup";
    private const string FourFingerBackupPath = @"Software\TouchMyPad\NativeFourFingerSwipeBackup";
    private const string FourFingerTapBackupPath = @"Software\TouchMyPad\NativeFourFingerTapBackup";
    private const string BackupMarker = "OriginalValues";
    private const int BackupVersion = 0x100;
    private const int SlidePresent = 1;
    private const int TapPresent = 2;
    private static readonly object Gate = new();
    private static readonly Entry Zero = new(RegistryValueKind.DWord, 0);
    private static readonly GestureGroup ThreeFingers = new("三指手势", BackupPath,
        "ThreeFingerSlideEnabled", "ThreeFingerTapEnabled");
    private static readonly GestureGroup FourFingerSwipe = new("四指轻扫", FourFingerBackupPath,
        "FourFingerSlideEnabled", null);
    private static readonly GestureGroup FourFingerTap = new("四指轻点", FourFingerTapBackupPath,
        "FourFingerTapEnabled", null);

    internal static bool TryReadStatus([NotNullWhen(true)] out NativeThreeFingerStatus? status,
        [NotNullWhen(false)] out string? error) => TryReadStatus(Registry.CurrentUser, ThreeFingers, out status, out error);

    internal static bool TryDisable([NotNullWhen(false)] out string? error) =>
        TryChange(Registry.CurrentUser, ThreeFingers, restore: false, out error);

    internal static bool TryRestore([NotNullWhen(false)] out string? error) =>
        TryChange(Registry.CurrentUser, ThreeFingers, restore: true, out error);

    internal static bool TryReadFourFingerSwipeStatus([NotNullWhen(true)] out NativeThreeFingerStatus? status,
        [NotNullWhen(false)] out string? error) => TryReadStatus(Registry.CurrentUser, FourFingerSwipe, out status, out error);

    internal static bool TryDisableFourFingerSwipe([NotNullWhen(false)] out string? error) =>
        TryChange(Registry.CurrentUser, FourFingerSwipe, restore: false, out error);

    internal static bool TryRestoreFourFingerSwipe([NotNullWhen(false)] out string? error) =>
        TryChange(Registry.CurrentUser, FourFingerSwipe, restore: true, out error);

    internal static bool TryApplyMode(int fingers, bool useWindows, [NotNullWhen(false)] out string? error)
    {
        var primary = fingers == 3 ? ThreeFingers : FourFingerSwipe;
        if (!TryChange(Registry.CurrentUser, primary, restore: useWindows, out error, allowMissingBackup: true))
            return false;

        return fingers == 3 ||
            TryChange(Registry.CurrentUser, FourFingerTap, restore: useWindows, out error, allowMissingBackup: true);
    }

    // The supplied base key allows exercising the same registry logic in an isolated test location.
    private static bool TryReadStatus(RegistryKey baseKey, GestureGroup group,
        [NotNullWhen(true)] out NativeThreeFingerStatus? status,
        [NotNullWhen(false)] out string? error)
    {
        lock (Gate)
        {
            try
            {
                using var touchpad = baseKey.OpenSubKey(TouchpadPath);
                using var backup = baseKey.OpenSubKey(group.BackupPath);
                status = new NativeThreeFingerStatus(ReadBackup(backup, group) is not null,
                    EqualValues(ReadValues(touchpad, group), group.Disabled));
                error = null;
                return true;
            }
            catch (Exception exception) when (IsRegistryError(exception))
            {
                status = null;
                error = $"无法读取 Windows {group.Name}设置。{exception.Message}";
                return false;
            }
        }
    }

    private static bool TryChange(RegistryKey baseKey, GestureGroup group, bool restore,
        [NotNullWhen(false)] out string? error, bool allowMissingBackup = false)
    {
        lock (Gate)
        {
            try
            {
                using var touchpad = baseKey.OpenSubKey(TouchpadPath);
                GestureValues? original;
                using (var backup = baseKey.OpenSubKey(group.BackupPath))
                    original = ReadBackup(backup, group);
                var current = ReadValues(touchpad, group);
                if (restore && original is null)
                {
                    if (allowMissingBackup)
                    {
                        error = null;
                        return true;
                    }

                    error = $"没有可恢复的 Windows {group.Name}备份。";
                    return false;
                }

                var target = restore ? original! : group.Disabled;
                if (!EqualValues(current, target))
                {
                    if (original is null)
                        SaveBackup(baseKey, group, current);
                    using var destination = baseKey.CreateSubKey(TouchpadPath);
                    ApplyAndVerify(destination, group, target, current);
                }

                if (restore)
                {
                    // Keep the backup available until the original values have been read back successfully.
                    baseKey.DeleteSubKey(group.BackupPath, throwOnMissingSubKey: false);
                }

                error = null;
                return true;
            }
            catch (Exception exception) when (IsRegistryError(exception))
            {
                error = restore ? $"无法恢复 Windows {group.Name}设置。{exception.Message}"
                    : $"无法保存 Windows {group.Name}设置。{exception.Message}";
                return false;
            }
        }
    }

    private static void SaveBackup(RegistryKey baseKey, GestureGroup group, GestureValues original)
    {
        using var backup = baseKey.CreateSubKey(group.BackupPath);
        WriteValues(backup, group, original);
        backup.Flush();
        var mask = BackupVersion | (original.Slide is null ? 0 : SlidePresent) | (original.Tap is null ? 0 : TapPresent);
        backup.SetValue(BackupMarker, mask, RegistryValueKind.DWord);
        backup.Flush();
        if (ReadBackup(backup, group) is not { } saved || !EqualValues(saved, original))
            throw new IOException("无法确认已保存原始设置。");
    }

    private static GestureValues? ReadBackup(RegistryKey? backup, GestureGroup group)
    {
        var marker = ReadEntry(backup, BackupMarker);
        if (marker is null)
            return null;
        if (marker is not { Kind: RegistryValueKind.DWord, Value: int mask } ||
            (mask & ~(SlidePresent | TapPresent)) != BackupVersion)
        {
            throw new IOException($"{group.Name}备份格式无法识别。");
        }

        var original = ReadValues(backup, group);
        if ((original.Slide is not null) != ((mask & SlidePresent) != 0) ||
            (original.Tap is not null) != ((mask & TapPresent) != 0))
        {
            throw new IOException($"{group.Name}备份缺少原始值。");
        }

        return original;
    }

    private static void ApplyAndVerify(RegistryKey key, GestureGroup group, GestureValues target, GestureValues previous)
    {
        try
        {
            WriteValues(key, group, target);
            key.Flush();
            if (!EqualValues(ReadValues(key, group), target))
                throw new IOException("重新读取时，Windows 返回了不同的设置值。");
        }
        catch (Exception exception) when (IsRegistryError(exception))
        {
            try
            {
                WriteValues(key, group, previous);
                key.Flush();
                if (!EqualValues(ReadValues(key, group), previous))
                    throw new IOException("重新读取时，Windows 返回了不同的设置值。");
            }
            catch (Exception rollbackError) when (IsRegistryError(rollbackError))
            {
                throw new IOException("部分更改可能已写入。原始值仍已备份，可以尝试恢复。", rollbackError);
            }

            throw;
        }
    }

    private static GestureValues ReadValues(RegistryKey? key, GestureGroup group) => new(
        ReadEntry(key, group.SlideName), group.TapName is { } tapName ? ReadEntry(key, tapName) : null);

    private static Entry? ReadEntry(RegistryKey? key, string name)
    {
        if (key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return null;

        var kind = key.GetValueKind(name);
        if (kind is RegistryValueKind.None or RegistryValueKind.Unknown ||
            key.GetValue(name, options: RegistryValueOptions.DoNotExpandEnvironmentNames, defaultValue: null) is not { } value)
        {
            throw new IOException($"无法可靠备份注册表值 {name}。");
        }

        return new Entry(kind, value);
    }

    private static void WriteValues(RegistryKey key, GestureGroup group, GestureValues values)
    {
        WriteEntry(key, group.SlideName, values.Slide);
        if (group.TapName is { } tapName)
            WriteEntry(key, tapName, values.Tap);
    }

    private static void WriteEntry(RegistryKey key, string name, Entry? entry)
    {
        if (entry is null)
            key.DeleteValue(name, throwOnMissingValue: false);
        else
            key.SetValue(name, entry.Value, entry.Kind);
    }

    private static bool EqualValues(GestureValues left, GestureValues right) =>
        EqualEntries(left.Slide, right.Slide) && EqualEntries(left.Tap, right.Tap);

    private static bool EqualEntries(Entry? left, Entry? right) =>
        left is null ? right is null : right is not null && left.Kind == right.Kind &&
            StructuralComparisons.StructuralEqualityComparer.Equals(left.Value, right.Value);

    private static bool IsRegistryError(Exception exception) =>
        exception is IOException or SecurityException or UnauthorizedAccessException or ArgumentException;

    private sealed record Entry(RegistryValueKind Kind, object Value);
    private sealed record GestureValues(Entry? Slide, Entry? Tap);

    private sealed record GestureGroup(string Name, string BackupPath, string SlideName, string? TapName)
    {
        public GestureValues Disabled { get; } = new(Zero, TapName is null ? null : Zero);
    }
}
