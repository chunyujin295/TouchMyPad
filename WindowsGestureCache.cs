using System.Runtime.InteropServices;

namespace TouchMyPad;

internal static class WindowsGestureCache
{
    private static readonly Guid ImmersiveShell = new("c2f03a33-21f5-47fa-b4bb-156362a2f239");
    private static readonly Guid SettingsCacheService = new("53660488-8855-460b-a9ab-5cfc6b5012ca");

    internal static bool TryRefresh(int fingers, bool verifyDisabled)
    {
        // Explorer's private setting IDs vary by build.
        // https://github.com/nvaccess/nvda/discussions/19841#discussioncomment-16320967
        var (slide, tap) = Environment.OSVersion.Version.Build switch
        {
            22000 => (0x10, 0x0E),
            22621 or 22631 or 26100 or 26200 or 26300 => (0x11, 0x0F),
            _ => (0, 0)
        };
        if (slide == 0)
            return false;

        if (fingers == 4)
        {
            slide++;
            tap++;
        }

        object? shell = null;
        ISettingsCache? cache = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromCLSID(ImmersiveShell, throwOnError: true)!);
            if (shell is not IShellServiceProvider provider ||
                provider.QueryService(SettingsCacheService, typeof(ISettingsCache).GUID, out cache) != 0 ||
                cache is null)
            {
                return false;
            }

            var slideResult = cache.OnSettingChanged(slide);
            var tapResult = cache.OnSettingChanged(tap);
            return slideResult == 0 && tapResult == 0 &&
                (!verifyDisabled || (IsDisabled(cache, slide) && IsDisabled(cache, tap)));
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            if (cache is not null)
                Marshal.ReleaseComObject(cache);
            if (shell is not null)
                Marshal.ReleaseComObject(shell);
        }
    }

    private static bool IsDisabled(ISettingsCache cache, int setting) =>
        cache.GetDword(setting, out var value) == 0 && value == 0;

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    {
        [PreserveSig]
        int QueryService(in Guid service, in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out ISettingsCache? cache);
    }

    [ComImport, Guid("4214f6fa-eb36-4e2f-9ca2-23fdc1832df7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISettingsCache
    {
        [PreserveSig]
        int OnSettingChanged(int setting);

        [PreserveSig]
        int GetBool(int setting, out int value);

        [PreserveSig]
        int GetDword(int setting, out uint value);
    }
}
