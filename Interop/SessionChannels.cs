using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Soundbar.Shell;

namespace Soundbar.Interop;

/// <summary>
/// A session's per-channel volumes. Windows plays a session at its volume times each channel's,
/// so scaling the channels lowers an app without touching the volume it shows anywhere.
/// NAudio does not expose them; the session object it wraps implements the interface.
/// Audio thread only.
/// </summary>
internal static class SessionChannels
{
    [ComImport, Guid("1c158861-b533-4b30-b1cf-e853e51c59b8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IChannelAudioVolume
    {
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetChannelVolume(uint index, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolume(uint index, out float level);
        [PreserveSig] int SetAllVolumes(uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] levels, ref Guid eventContext);
        [PreserveSig] int GetAllVolumes(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] levels);
    }

    // The COM session object sits in one of AudioSessionControl's private fields.
    private static readonly FieldInfo[] Fields =
        typeof(AudioSessionControl).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(f => !f.FieldType.IsValueType && f.FieldType != typeof(string))
            .ToArray();

    private static bool _reported;

    /// <summary>Sets every channel of the session to <paramref name="level"/> (0..1).</summary>
    public static void SetAll(AudioSessionControl control, float level)
    {
        try
        {
            IChannelAudioVolume? channels = Find(control);
            if (channels == null)
            {
                if (!_reported)
                {
                    _reported = true;
                    Log.Error("Auto-ducking", new NotSupportedException("Session channel volumes are not available."));
                }
                return;
            }
            if (channels.GetChannelCount(out uint count) < 0 || count == 0) return;
            float[] levels = Enumerable.Repeat(Math.Clamp(level, 0f, 1f), (int)count).ToArray();
            Guid context = Guid.Empty;
            channels.SetAllVolumes(count, levels, ref context);
        }
        catch
        {
            // The session ended meanwhile.
        }
    }

    private static IChannelAudioVolume? Find(AudioSessionControl control)
    {
        foreach (FieldInfo field in Fields)
        {
            if (field.GetValue(control) is { } value && Marshal.IsComObject(value) && value is IChannelAudioVolume channels)
                return channels;
        }
        return null;
    }
}
