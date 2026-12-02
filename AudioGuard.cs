// Detects when Discord, Antigravity, or other voice chat apps are actively capturing the microphone
// via Windows Core Audio IAudioSessionManager2 on eCapture devices.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VoiceWakeWidget
{
    static class AudioGuard
    {
        static readonly int SelfPid = Process.GetCurrentProcess().Id;

        // Apps that should pause wake-word listening whenever they actively capture audio.
        static readonly string[] VoiceAppNames = new[]
        {
            "discord", "antigravity", "agy", "teams", "ms-teams", "zoom",
            "kakaotalk", "skype", "slack", "webex", "obs64", "ts3client_win64"
        };

        /// <summary>
        /// Returns the friendly name of another app currently capturing audio (e.g. "Discord", "Antigravity"),
        /// or null if no conflicting app is actively using the microphone.
        /// If anyOtherApp is true, pauses whenever ANY other process actively captures audio.
        /// </summary>
        public static string ActiveMicOwner(bool anyOtherApp = false)
        {
            IMMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                // Check both Console (1) and Communications (2) capture endpoints
                foreach (int role in new[] { 0, 2 })
                {
                    IMMDevice device = null;
                    try
                    {
                        if (enumerator.GetDefaultAudioEndpoint(1 /* eCapture */, role, out device) != 0 || device == null)
                            continue;
                        Guid iidMgr = typeof(IAudioSessionManager2).GUID;
                        object mgrObj;
                        if (device.Activate(ref iidMgr, 23 /* CLSCTX_ALL */, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null)
                            continue;
                        var mgr = (IAudioSessionManager2)mgrObj;
                        IAudioSessionEnumerator sessions;
                        if (mgr.GetSessionEnumerator(out sessions) != 0 || sessions == null)
                        {
                            Marshal.ReleaseComObject(mgr);
                            continue;
                        }
                        try
                        {
                            int count;
                            sessions.GetCount(out count);
                            for (int i = 0; i < count; i++)
                            {
                                IAudioSessionControl ctl;
                                if (sessions.GetSession(i, out ctl) != 0 || ctl == null) continue;
                                try
                                {
                                    int state;
                                    if (ctl.GetState(out state) != 0 || state != 1 /* Active */) continue;
                                    var ctl2 = ctl as IAudioSessionControl2;
                                    if (ctl2 == null) continue;
                                    uint pid;
                                    if (ctl2.GetProcessId(out pid) != 0 || pid == 0 || (int)pid == SelfPid) continue;
                                    string procName = null;
                                    try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }
                                    if (string.IsNullOrEmpty(procName)) continue;

                                    if (anyOtherApp) return FriendlyName(procName);
                                    string lower = procName.ToLowerInvariant();
                                    foreach (var v in VoiceAppNames)
                                    {
                                        if (lower == v || lower.Contains(v)) return FriendlyName(procName);
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctl); }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(sessions);
                            Marshal.ReleaseComObject(mgr);
                        }
                    }
                    finally { if (device != null) Marshal.ReleaseComObject(device); }
                }
            }
            catch { }
            finally { if (enumerator != null) Marshal.ReleaseComObject(enumerator); }
            return null;
        }

        static string FriendlyName(string procName)
        {
            string l = procName.ToLowerInvariant();
            if (l.Contains("discord")) return "Discord";
            if (l.Contains("antigravity") || l == "agy") return "Antigravity";
            if (l.Contains("teams")) return "Teams";
            if (l.Contains("zoom")) return "Zoom";
            if (l.Contains("kakao")) return "KakaoTalk";
            return procName;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumeratorComObject { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int NotImpl1();
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            int NotImpl1();
            int NotImpl2();
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int SessionCount);
            [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int pRetVal);
        }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int pRetVal);
            int GetDisplayName(out IntPtr pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetIconPath(out IntPtr pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            int GetSessionIdentifier(out IntPtr pRetVal);
            int GetSessionInstanceIdentifier(out IntPtr pRetVal);
            [PreserveSig] int GetProcessId(out uint pRetVal);
        }
    }
}
