using System.Diagnostics.CodeAnalysis;
using System.Security;
using Microsoft.Win32;

namespace TouchMyPad;

internal static class WindowsStartup
{
    internal const string StartupArgument = "--startup";
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "TouchMyPad";
    private const int MaximumCommandLength = 260;

    internal static bool TryRead(out bool enabled, [NotNullWhen(false)] out string? error)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunPath);
            enabled = key?.GetValue(EntryName) is string { Length: > 0 };
            error = null;
            return true;
        }
        catch (Exception exception) when (IsRegistryError(exception))
        {
            enabled = false;
            error = $"无法读取登录启动设置。{exception.Message}";
            return false;
        }
    }

    internal static bool TrySet(bool enabled, [NotNullWhen(false)] out string? error)
    {
        try
        {
            if (enabled)
            {
                if (!TryGetCommand(out var command, out error))
                    return false;

                using var key = Registry.CurrentUser.CreateSubKey(RunPath);
                key.SetValue(EntryName, command, RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunPath, writable: true);
                key?.DeleteValue(EntryName, throwOnMissingValue: false);
            }

            error = null;
            return true;
        }
        catch (Exception exception) when (IsRegistryError(exception))
        {
            error = $"无法保存登录启动设置。{exception.Message}";
            return false;
        }
    }

    private static bool TryGetCommand([NotNullWhen(true)] out string? command, [NotNullWhen(false)] out string? error)
    {
        command = null;
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            error = "无法确定当前 TouchMyPad 的可执行文件位置。";
            return false;
        }

        var target = $"\"{executable}\"";
        if (string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var assembly = Path.GetFullPath(Environment.GetCommandLineArgs()[0]);
            if (!File.Exists(assembly))
            {
                error = "无法确定当前 TouchMyPad 的程序集位置。";
                return false;
            }

            target += $" \"{assembly}\"";
        }

        var candidate = $"{target} {StartupArgument}";
        if (candidate.Length > MaximumCommandLength)
        {
            error = "登录启动路径过长。请将 TouchMyPad 移到更短的路径后重试。";
            return false;
        }

        command = candidate;
        error = null;
        return true;
    }

    private static bool IsRegistryError(Exception exception) =>
        exception is IOException or SecurityException or UnauthorizedAccessException;
}
