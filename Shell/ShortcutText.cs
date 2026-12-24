using System.Windows.Input;
using Soundbar.Interop;

namespace Soundbar.Shell;

/// <summary>How shortcuts are written out, like "Ctrl + Alt + M".</summary>
internal static class ShortcutText
{
    /// <summary>The MOD_* flags RegisterHotKey takes.</summary>
    public const int Alt = 1, Control = 2, Shift = 4, Win = 8;

    public static string Describe(int modifiers, int key) => Modifiers(modifiers) + KeyName(key);

    /// <summary>
    /// An app's shortcuts on one line, or null when it has none. Volume down and up are usually
    /// a pair on the same modifiers, so those are written once: "Alt + Vol up / down".
    /// </summary>
    public static string? Describe(AppPref? pref)
    {
        if (pref is not { HasShortcuts: true }) return null;
        var parts = new List<string>();
        if (pref.DownKey != 0 && pref.UpKey != 0 && pref.DownModifiers == pref.UpModifiers)
        {
            bool volumeKeys = KeyInterop.KeyFromVirtualKey(pref.UpKey) == Key.VolumeUp
                              && KeyInterop.KeyFromVirtualKey(pref.DownKey) == Key.VolumeDown;
            parts.Add(Modifiers(pref.UpModifiers)
                      + (volumeKeys ? "Vol up / down" : $"{KeyName(pref.UpKey)} / {KeyName(pref.DownKey)}"));
        }
        else
        {
            if (pref.UpKey != 0) parts.Add("Up: " + Describe(pref.UpModifiers, pref.UpKey));
            if (pref.DownKey != 0) parts.Add("Down: " + Describe(pref.DownModifiers, pref.DownKey));
        }
        if (pref.MuteKey != 0) parts.Add("Mute: " + Describe(pref.MuteModifiers, pref.MuteKey));
        // Kept short: it shares a line with the device name in the mixer.
        return string.Join(" · ", parts).Replace("Volume ", "Vol ");
    }

    private static string Modifiers(int modifiers)
    {
        string text = "";
        if ((modifiers & Control) != 0) text += "Ctrl + ";
        if ((modifiers & Alt) != 0) text += "Alt + ";
        if ((modifiers & Shift) != 0) text += "Shift + ";
        if ((modifiers & Win) != 0) text += "Win + ";
        return text;
    }

    /// <summary>What a key is called on the shortcut button: "1" rather than "D1", ";" rather than "Oem1".</summary>
    private static string KeyName(int virtualKey)
    {
        Key key = KeyInterop.KeyFromVirtualKey(virtualKey);
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "Num " + (key - Key.NumPad0);
        if (key.ToString().StartsWith("Oem", StringComparison.Ordinal))
        {
            // The character this key types on the current keyboard layout.
            const uint virtualKeyToChar = 2;
            uint character = Native.MapVirtualKey((uint)virtualKey, virtualKeyToChar) & 0xFFFF;
            if (character > ' ') return char.ToUpperInvariant((char)character).ToString();
        }
        // These share a value with an older name, and which of the two ToString picks is not defined.
        return key switch
        {
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Enter => "Enter",
            Key.CapsLock => "CapsLock",
            Key.PrintScreen => "PrintScreen",
            Key.Back => "Backspace",
            Key.VolumeUp => "Volume up",
            Key.VolumeDown => "Volume down",
            Key.VolumeMute => "Volume mute",
            _ => key.ToString(),
        };
    }
}
