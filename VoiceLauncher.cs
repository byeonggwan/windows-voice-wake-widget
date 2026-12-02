// Launches Antigravity Voice Mode via either the Antigravity Desktop App (UI Automation)
// or the Antigravity CLI (`agy -c -i "/voice live"`), which can run minimized during games.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace VoiceWakeWidget
{
    static class VoiceLauncher
    {
        public static string AntigravityExe
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "antigravity", "Antigravity.exe");
            }
        }

        public static string FindAgyExe()
        {
            string p1 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "bin", "agy.exe");
            if (File.Exists(p1)) return p1;
            string wingetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            try
            {
                if (Directory.Exists(wingetDir))
                {
                    foreach (var d in Directory.GetDirectories(wingetDir, "Google.AntigravityCLI*"))
                    {
                        string cand = Path.Combine(d, "agy.exe");
                        if (File.Exists(cand)) return cand;
                    }
                }
            }
            catch { }
            return "agy.exe";
        }

        /// <summary>Starts Antigravity Live Voice Mode. Returns a short Korean status message.</summary>
        public static string Launch(string targetMode)
        {
            if (string.Equals(targetMode, "cli", StringComparison.OrdinalIgnoreCase))
                return LaunchCli();
            return LaunchApp();
        }

        static string LaunchCli()
        {
            try
            {
                string agy = FindAgyExe();
                var psi = new ProcessStartInfo
                {
                    FileName = agy,
                    Arguments = "-c -i \"/voice live\"",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Minimized
                };
                Process.Start(psi);
                return "Antigravity CLI 음성 모드 시작됨";
            }
            catch (Exception ex)
            {
                return "CLI 실행 실패: " + ex.Message;
            }
        }

        static string LaunchApp()
        {
            try
            {
                bool coldStart = false;
                IntPtr hwnd = FindAntigravityWindow();
                if (hwnd == IntPtr.Zero)
                {
                    coldStart = true;
                    if (File.Exists(AntigravityExe))
                    {
                        Process.Start(new ProcessStartInfo(AntigravityExe) { UseShellExecute = true });
                        for (int i = 0; i < 40 && hwnd == IntPtr.Zero; i++)
                        {
                            Thread.Sleep(300);
                            hwnd = FindAntigravityWindow();
                        }
                    }
                    else
                    {
                        return "Antigravity 앱을 찾을 수 없어요";
                    }
                }

                if (hwnd == IntPtr.Zero) return "Antigravity 창을 열지 못했어요";

                if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                SetForegroundWindow(hwnd);

                // Cold-starting Electron (or restoring from tray) takes a few seconds before the chat UI
                // and Start Voice mode button render. Poll until the button appears and can be invoked.
                int maxAttempts = coldStart ? 30 : 12;
                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    Thread.Sleep(attempt == 0 ? 300 : 500);
                    IntPtr cur = FindAntigravityWindow();
                    if (cur != IntPtr.Zero)
                    {
                        hwnd = cur;
                        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                        if (attempt == 0 || attempt == 4) SetForegroundWindow(hwnd);
                    }
                    if (TryClickVoiceButton(hwnd))
                        return "Antigravity 앱 음성 모드 시작됨";
                }

                return "Antigravity 창 활성화됨 (음성 버튼을 찾지 못했어요)";
            }
            catch (Exception ex)
            {
                return "앱 실행 실패: " + ex.Message;
            }
        }

        static IntPtr FindAntigravityWindow()
        {
            foreach (var p in Process.GetProcessesByName("Antigravity"))
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
                }
                catch { }
            }
            return IntPtr.Zero;
        }

        static bool TryClickVoiceButton(IntPtr hwnd)
        {
            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return false;
                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                var buttons = root.FindAll(TreeScope.Descendants, cond);
                foreach (AutomationElement btn in buttons)
                {
                    string name = "";
                    try { name = btn.Current.Name ?? ""; } catch { }
                    if (string.IsNullOrEmpty(name)) continue;
                    string l = name.ToLowerInvariant();
                    if (l.Contains("start voice mode") || l.Contains("voice mode") || name.Contains("음성 모드"))
                    {
                        object pat;
                        if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out pat))
                        {
                            ((InvokePattern)pat).Invoke();
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        const int SW_RESTORE = 9;
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
