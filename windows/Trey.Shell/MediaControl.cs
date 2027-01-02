using System.Runtime.InteropServices;

namespace Trey.Shell;

/// <summary>What this laptop plays, its sound, its battery, and what can be done to them. From any thread, better not from the UI's.</summary>
public static partial class MediaControl
{
    /// <summary>Louder than this something plays.</summary>
    public const float Silence = 0.002f;

    /// <summary>Charge in percent, null without a battery, and whether it is plugged in.</summary>
    public static (int? Battery, bool Charging) Power() =>
        GetSystemPowerStatus(out var power) ? (power.Percent <= 100 && (power.Battery & 128) == 0 ? power.Percent : null, power.Line == 1) : (null, false);

    /// <summary>How loud it is right now, 0 to 1. 0 without a sound device.</summary>
    public static float Peak() => With<IAudioMeterInformation, float>(meter => meter.GetPeakValue(out var peak) < 0 ? 0 : peak);

    /// <summary>Looks for a quarter of a second: music has short silences.</summary>
    public static bool IsPlaying()
    {
        for (var look = 0; look < 5; look++)
        {
            if (Peak() > Silence) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    public static bool IsMuted() => With<IAudioEndpointVolume, bool>(volume => volume.GetMute(out var muted) >= 0 && muted);

    public static void ToggleMute() => With<IAudioEndpointVolume, bool>(volume => volume.GetMute(out var muted) >= 0 && volume.SetMute(!muted, 0) >= 0);

    public static void PlayPause() => Press(0xB3 /* VK_MEDIA_PLAY_PAUSE */);
    public static void Next() => Press(0xB0 /* VK_MEDIA_NEXT_TRACK */);
    public static void Lock() => LockWorkStation();

    /// <summary>Returns when the laptop is awake again.</summary>
    public static void Sleep() => SetSuspendState(false, false, false);

    private static T? With<TPart, T>(Func<TPart, T> use) where TPart : class
    {
        object? devices = null, device = null, part = null;
        try
        {
            devices = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!);
            if (((IMMDeviceEnumerator)devices!).GetDefaultAudioEndpoint(0 /* output */, 1 /* multimedia */, out var output) < 0) return default;
            device = output;
            var iid = typeof(TPart).GUID;
            if (output.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out part) < 0) return default;
            return use((TPart)part);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return default; /* no sound service */ }
        finally
        {
            foreach (var one in new[] { part, device, devices })
                if (one is not null) Marshal.ReleaseComObject(one);
        }
    }

    internal static unsafe void Paste()
    {
        // A Ctrl that is held stays down: letting go of it here would break the next V of the owner.
        var held = GetAsyncKeyState(17) < 0;
        Input* keys = stackalloc Input[4];
        keys[0] = new Input { Type = 1, Key = 17 };  // Ctrl down
        keys[1] = new Input { Type = 1, Key = 86 };  // V down
        keys[2] = keys[1] with { Flags = 2 };        // V up
        keys[3] = keys[0] with { Flags = 2 };        // Ctrl up
        if (held) SendInput(2, keys + 1, sizeof(Input));
        else SendInput(4, keys, sizeof(Input));
    }

    private static unsafe void Press(ushort key)
    {
        Input* keys = stackalloc Input[2];
        keys[0] = new Input { Type = 1 /* keyboard */, Key = key, Flags = 1 /* extended */ };
        keys[1] = keys[0] with { Flags = 3 /* extended, up */ };
        SendInput(2, keys, sizeof(Input));
    }

    // INPUT of a 64-bit process: the union is as large as its mouse part
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte Line, Battery, Percent, Saver; public int Left, Full; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object part);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    // vtable order matters; only the last two are called
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar();
        void GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar();
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetSystemPowerStatus(out PowerStatus status);
    [LibraryImport("user32")] private static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32")] private static unsafe partial uint SendInput(uint count, Input* inputs, int size);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool LockWorkStation();
    [LibraryImport("powrprof")] [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool noWake);
}
