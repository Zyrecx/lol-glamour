using System.Diagnostics;
using System.Runtime.InteropServices;
using Glamour.Core;

namespace Glamour.Host;

/// <summary>The client's sessions in the Windows volume mixer (Core Audio), on every active output.</summary>
public sealed class ClientMixer : IClientMixer
{
    private static readonly HashSet<string> Names = new(["LeagueClient", "LeagueClientUx", "LeagueClientUxRender"], StringComparer.OrdinalIgnoreCase);

    public (int Found, int Changed) SetMuted(bool muted)
    {
        if (!OperatingSystem.IsWindows()) return (0, 0);
        int found = 0, changed = 0;
        var pids = Names.SelectMany(Process.GetProcessesByName).Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        if (pids.Count == 0) return (0, 0);
        var devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        Check(devices.EnumAudioEndpoints(0, 1, out var list)); // render, active
        Check(list.GetCount(out var n));
        for (uint i = 0; i < n; i++)
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            if (list.Item(i, out var device) != 0 || device.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) continue; // an output that just went away
            if (((IAudioSessionManager2)o).GetSessionEnumerator(out var sessions) != 0 || sessions.GetCount(out var count) != 0) continue;
            for (var s = 0; s < count; s++)
            {
                if (sessions.GetSession(s, out var session) != 0 || ((IAudioSessionControl2)session).GetProcessId(out var pid) < 0 || !pids.Contains(pid)) continue;
                var volume = (ISimpleAudioVolume)session;
                Check(volume.GetMute(out var was));
                found++;
                if (was == muted) continue;
                var none = Guid.Empty;
                Check(volume.SetMute(muted, ref none));
                changed++;
            }
        }
        return (found, changed);
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices); }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint n); [PreserveSig] int Item(uint i, out IMMDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int context, IntPtr args, [MarshalAs(UnmanagedType.IUnknown)] out object o); }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2 { void Skip1(); void Skip2(); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions); }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object session); }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void S1(); void S2(); void S3(); void S4(); void S5(); void S6(); void S7(); void S8(); void S9(); // IAudioSessionControl
        void S10(); void S11(); // the session's identifiers
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void S1(); void S2();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
