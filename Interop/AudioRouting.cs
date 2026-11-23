using System.Runtime.InteropServices;

namespace Soundbar.Interop;

/// <summary>
/// Per-app output device routing through the undocumented AudioPolicyConfig WinRT factory,
/// the same one the Windows "App volume and device preferences" page uses.
/// </summary>
internal static unsafe class AppAudioRouting
{
    private const string ClassName = "Windows.Media.Internal.AudioPolicyConfig";
    private const string DevicePrefix = @"\\?\SWD#MMDEVAPI#";
    private const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    // IUnknown (3) + IInspectable (3) + 19 unrelated members precede these.
    private const int SetPersistedDefaultAudioEndpointSlot = 25;
    private const int GetPersistedDefaultAudioEndpointSlot = 26;

    private const int Render = 0, Console = 0, Multimedia = 1;

    private static readonly Guid[] FactoryIids =
    {
        new("ab3d4648-e242-459f-b02f-541c70306324"), // Windows 10 21H2 and later, Windows 11
        new("2a59116d-6c4f-45e0-a74f-707e3fef9258"), // earlier Windows 10
    };

    private static IntPtr GetFactory()
    {
        if (Native.WindowsCreateString(ClassName, ClassName.Length, out IntPtr classId) < 0) return IntPtr.Zero;
        try
        {
            foreach (Guid candidate in FactoryIids)
            {
                Guid iid = candidate;
                if (Native.RoGetActivationFactory(classId, ref iid, out IntPtr factory) >= 0 && factory != IntPtr.Zero)
                    return factory;
            }
        }
        finally
        {
            Native.WindowsDeleteString(classId);
        }
        return IntPtr.Zero;
    }

    /// <summary>Routes a process to a device. A null device id restores "follow the default device".</summary>
    public static bool SetDevice(uint processId, string? deviceId)
    {
        IntPtr factory = GetFactory();
        if (factory == IntPtr.Zero) return false;
        IntPtr hstring = IntPtr.Zero;
        try
        {
            if (!string.IsNullOrEmpty(deviceId))
            {
                string packed = DevicePrefix + deviceId + RenderSuffix;
                if (Native.WindowsCreateString(packed, packed.Length, out hstring) < 0) return false;
            }
            void** vtable = *(void***)factory;
            var set = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr, int>)vtable[SetPersistedDefaultAudioEndpointSlot];
            int multimedia = set(factory, processId, Render, Multimedia, hstring);
            int console = set(factory, processId, Render, Console, hstring);
            return multimedia >= 0 && console >= 0;
        }
        finally
        {
            if (hstring != IntPtr.Zero) Native.WindowsDeleteString(hstring);
            Marshal.Release(factory);
        }
    }

    /// <summary>Returns the device a process is pinned to, or null when it follows the default.</summary>
    public static string? GetDevice(uint processId)
    {
        IntPtr factory = GetFactory();
        if (factory == IntPtr.Zero) return null;
        IntPtr hstring = IntPtr.Zero;
        try
        {
            void** vtable = *(void***)factory;
            var get = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr*, int>)vtable[GetPersistedDefaultAudioEndpointSlot];
            if (get(factory, processId, Render, Multimedia, &hstring) < 0 || hstring == IntPtr.Zero) return null;
            IntPtr buffer = Native.WindowsGetStringRawBuffer(hstring, out uint length);
            string packed = Marshal.PtrToStringUni(buffer, (int)length) ?? "";
            if (packed.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase)) packed = packed[DevicePrefix.Length..];
            if (packed.EndsWith(RenderSuffix, StringComparison.OrdinalIgnoreCase)) packed = packed[..^RenderSuffix.Length];
            return packed.Length == 0 ? null : packed;
        }
        finally
        {
            if (hstring != IntPtr.Zero) Native.WindowsDeleteString(hstring);
            Marshal.Release(factory);
        }
    }
}

/// <summary>Changes the system default playback device (undocumented but long-stable IPolicyConfig).</summary>
internal static class DefaultDevice
{
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient
    {
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }

    private const int Console = 0, Multimedia = 1, Communications = 2;

    public static bool Set(string deviceId) => Apply(deviceId, Console, Multimedia);

    public static bool SetCommunications(string deviceId) => Apply(deviceId, Communications);

    private static bool Apply(string deviceId, params int[] roles)
    {
        try
        {
            var config = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                bool ok = true;
                foreach (int role in roles) ok &= config.SetDefaultEndpoint(deviceId, role) >= 0;
                return ok;
            }
            finally
            {
                Marshal.ReleaseComObject(config);
            }
        }
        catch
        {
            return false;
        }
    }
}
