// Antigravity Voice Wake Widget — BWUI desktop widget with local offline wake-word detection
// ("자비스" / "헤이 자비스" / "안티그래비티") and automatic Discord/call mic suppression.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Bwui;
using IOPath = System.IO.Path;

namespace VoiceWakeWidget
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args != null && args.Length >= 2 && args[0] == "--test-wav")
            {
                RunWavTest(args[1], args.Length >= 3 ? args[2] : null);
                return;
            }
            if (args != null && args.Length >= 1 && args[0] == "--check-audio-guard")
            {
                string active = AudioGuard.ActiveMicOwner(true);
                Console.WriteLine("ActiveMicOwner(any)=" + (active ?? "<none>"));
                string voice = AudioGuard.ActiveMicOwner(false);
                Console.WriteLine("ActiveMicOwner(voice)=" + (voice ?? "<none>"));
                return;
            }

            App.Run("VoiceWakeWidget", args, () => new VoiceWakeWindow());
        }

        static void RunWavTest(string wavPath, string kwOverride)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string modelDir = IOPath.Combine(baseDir, "model");
            string kwFile = string.IsNullOrEmpty(kwOverride) ? IOPath.Combine(baseDir, "keywords.txt") : kwOverride;
            using (var eng = new WakeEngine(modelDir, kwFile))
            {
                if (!eng.IsLoaded)
                {
                    Console.WriteLine("LOAD_FAILED: " + eng.LoadError);
                    Environment.ExitCode = 1;
                    return;
                }
                var hits = eng.TestWav(wavPath);
                Console.WriteLine("LOADED_OK | WAV=" + IOPath.GetFileName(wavPath) + " | HITS=" + (hits.Count == 0 ? "(none)" : string.Join(", ", hits.ToArray())));
            }
        }
    }

    sealed class VoiceWakeWindow : BwuiWindow
    {
        static readonly Color AccentLight = Palette.Hex("#2F6FEB");
        static readonly Color AccentDark = Palette.Hex("#6CB6FF");
        static readonly Color ListenLight = Palette.Hex("#0F7B0F");
        static readonly Color ListenDark = Palette.Hex("#6CCB5F");

        const string GlyphMicOn = "\uE720";
        const string GlyphMicOff = "\uEC54";
        const string GlyphWave = "\uE7F6";

        readonly DispatcherTimer guardTimer;
        readonly string keywordsFile;
        readonly string logFile;
        readonly string modelDir;
        readonly ImageSource agyIcon;
        readonly object logLock = new object();
        FileSystemWatcher kwWatcher;

        WakeEngine engine;
        bool wakeEnabled = true;
        bool pauseOnCall = true;
        bool pauseOnAnyMic = false;
        string targetMode = "app"; // "app" or "cli"
        string pausedByApp;
        string statusBanner;
        DateTime bannerUntilUtc = DateTime.MinValue;
        volatile bool launching;
        double micLevel;
        Border levelFill;

        protected override UpdateSource Updates
        {
            get { return new UpdateSource("byeonggwan", "windows-voice-wake-widget", "VoiceWakeWidget.exe"); }
        }

        public VoiceWakeWindow() : base("VoiceWakeWidget", "Antigravity Voice")
        {
            AnchorRight = true;
            AnchorBottom = false;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            modelDir = IOPath.Combine(baseDir, "model");
            keywordsFile = IOPath.Combine(Settings.Dir, "keywords.txt");
            logFile = IOPath.Combine(Settings.Dir, "wake.log");
            EnsureKeywordsFile(baseDir);

            wakeEnabled = Settings.Get("wake_enabled", "1") != "0";
            pauseOnCall = Settings.Get("pause_on_call", "1") != "0";
            pauseOnAnyMic = Settings.Get("pause_on_any_mic", "0") == "1";
            targetMode = Settings.Get("target_mode", "app");

            agyIcon = ExtractExeIcon(VoiceLauncher.AntigravityExe);

            guardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            guardTimer.Tick += (s, e) => PollAudioGuard();

            if (!App.IsSnapshot)
            {
                Loaded += (s, e) => StartEngine();
                Closed += (s, e) => StopEngine();
            }

            Render();
        }

        void EnsureKeywordsFile(string baseDir)
        {
            try
            {
                if (!File.Exists(keywordsFile))
                {
                    string src = IOPath.Combine(baseDir, "keywords.txt");
                    if (File.Exists(src)) File.Copy(src, keywordsFile, false);
                }
            }
            catch { }
        }

        static ImageSource ExtractExeIcon(string exePath)
        {
            try
            {
                if (!File.Exists(exePath)) return null;
                IntPtr hIcon = ExtractIcon(IntPtr.Zero, exePath, 0);
                if (hIcon == IntPtr.Zero || hIcon == new IntPtr(1)) return null;
                try
                {
                    var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                finally { DestroyIcon(hIcon); }
            }
            catch { return null; }
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr hIcon);

        void WriteLog(string msg)
        {
            try
            {
                lock (logLock)
                {
                    Directory.CreateDirectory(Settings.Dir);
                    if (File.Exists(logFile) && new FileInfo(logFile).Length > 262144)
                    {
                        var lines = File.ReadAllLines(logFile);
                        int skip = Math.Max(0, lines.Length - 200);
                        var keep = new string[lines.Length - skip];
                        Array.Copy(lines, skip, keep, 0, keep.Length);
                        File.WriteAllLines(logFile, keep, System.Text.Encoding.UTF8);
                    }
                    File.AppendAllText(logFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine, System.Text.Encoding.UTF8);
                }
            }
            catch { }
        }

        void StartEngine()
        {
            WriteLog("Widget started (v" + AppInfo.Version + ", wake=" + wakeEnabled + ", pauseOnCall=" + pauseOnCall + ", target=" + targetMode + ")");
            ReloadEngine();
            try
            {
                kwWatcher = new FileSystemWatcher(Settings.Dir, "keywords.txt")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
                };
                kwWatcher.Changed += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    WriteLog("keywords.txt changed; reloading engine...");
                    ReloadEngine();
                }));
                kwWatcher.EnableRaisingEvents = true;
            }
            catch { }
            guardTimer.Start();
            Render();
        }

        void ReloadEngine()
        {
            if (engine != null) { engine.Dispose(); engine = null; }
            engine = new WakeEngine(modelDir, keywordsFile, WriteLog);
            engine.KeywordDetected += OnKeywordDetected;
            engine.AudioLevelChanged += OnAudioLevelChanged;
            engine.ErrorOccurred += msg =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    statusBanner = msg;
                    bannerUntilUtc = DateTime.UtcNow.AddSeconds(6);
                    Render();
                }));
            };
            PollAudioGuard();
            Render();
        }

        void StopEngine()
        {
            guardTimer.Stop();
            if (kwWatcher != null) { kwWatcher.Dispose(); kwWatcher = null; }
            if (engine != null) { engine.Dispose(); engine = null; }
            WriteLog("Widget stopped");
        }

        void PollAudioGuard()
        {
            if (launching) return;
            string conflict = pauseOnCall ? AudioGuard.ActiveMicOwner(pauseOnAnyMic) : null;
            bool shouldCapture = wakeEnabled && string.IsNullOrEmpty(conflict);
            bool changed = (conflict != pausedByApp);
            if (changed)
            {
                WriteLog(string.IsNullOrEmpty(conflict) ? "AudioGuard resumed (no active voice app)" : "AudioGuard paused by: " + conflict);
            }
            pausedByApp = conflict;
            if (engine != null) engine.SetCapturing(shouldCapture);
            if (statusBanner != null && DateTime.UtcNow >= bannerUntilUtc)
            {
                statusBanner = null;
                changed = true;
            }
            if (changed) Render();
        }

        void OnKeywordDetected(string keyword)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                statusBanner = "\"" + keyword + "\" 감지됨 · 음성 모드 실행 중";
                bannerUntilUtc = DateTime.UtcNow.AddSeconds(5);
                Render();
                TriggerVoiceMode();
            }));
        }

        void OnAudioLevelChanged(double lvl)
        {
            micLevel = lvl;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (levelFill != null)
                {
                    double maxW = Math.Max(40, ContentWidth);
                    levelFill.Width = Math.Max(0, Math.Min(maxW, maxW * micLevel));
                }
            }));
        }

        void TriggerVoiceMode()
        {
            if (launching) return;
            launching = true;
            string mode = targetMode;
            WriteLog("TriggerVoiceMode (mode=" + mode + ")");
            if (engine != null) engine.SetCapturing(false);
            new Thread(() =>
            {
                string msg = VoiceLauncher.Launch(mode);
                WriteLog("Launch result: " + msg);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    launching = false;
                    statusBanner = msg;
                    bannerUntilUtc = DateTime.UtcNow.AddSeconds(5);
                    PollAudioGuard();
                    Render();
                }));
            }) { IsBackground = true }.Start();
        }

        protected override UIElement Build()
        {
            var p = Theme.Current;
            var accent = p.Accent(AccentLight, AccentDark);
            var listenCol = p.Accent(ListenLight, ListenDark);

            var body = new StackPanel { Width = ContentWidth };
            levelFill = null;

            // Header: Antigravity icon + title + mic toggle button
            var micBtn = Ui.IconButton(
                Ui.Glyph(wakeEnabled ? GlyphMicOn : GlyphMicOff, Tokens.GlyphSize, wakeEnabled ? listenCol : p.TextSecondary),
                wakeEnabled ? "음성 호출 끄기" : "음성 호출 켜기",
                () =>
                {
                    wakeEnabled = !wakeEnabled;
                    Settings.Set("wake_enabled", wakeEnabled ? "1" : "0");
                    PollAudioGuard();
                    Render();
                });

            var icon = Ui.Icon(agyIcon, accent, GlyphWave);
            body.Children.Add(Ui.Header(icon, "Antigravity Voice", micBtn));

            // Primary action button: Start Voice mode immediately
            var startBtn = new Border
            {
                Height = 36,
                Margin = new Thickness(0, Tokens.Space3, 0, 0),
                CornerRadius = new CornerRadius(12),
                Background = Ui.Br(accent),
                Cursor = Cursors.Hand,
                ToolTip = "클릭해서 Antigravity 음성 모드 바로 시작"
            };
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Color btnFg = p.IsHighContrast ? SystemColors.HighlightTextColor
                : (Palette.Contrast(Colors.White, accent) >= 3 ? Colors.White : p.Surface);
            var wg = Ui.Glyph(GlyphWave, 14, btnFg);
            wg.Margin = new Thickness(0, 0, 6, 0);
            btnRow.Children.Add(wg);
            btnRow.Children.Add(Ui.Text("음성 모드 시작", TextStyle.Title, btnFg));
            startBtn.Child = btnRow;
            startBtn.MouseEnter += (s, e) => startBtn.Opacity = 0.90;
            startBtn.MouseLeave += (s, e) => startBtn.Opacity = 1.0;
            startBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            startBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; TriggerVoiceMode(); };
            body.Children.Add(startBtn);

            // Status row: dot + state label
            Color dotCol;
            string stateText;
            string subText;

            if (engine != null && !engine.IsLoaded)
            {
                dotCol = p.Critical;
                stateText = "음성 엔진 오류";
                subText = engine.LoadError ?? "모델을 불러오지 못했어요";
            }
            else if (!string.IsNullOrEmpty(statusBanner))
            {
                dotCol = accent;
                stateText = statusBanner;
                subText = targetMode == "cli" ? "대상: Antigravity CLI (백그라운드)" : "대상: Antigravity 앱";
            }
            else if (!wakeEnabled)
            {
                dotCol = p.TextTertiary;
                stateText = "음성 호출 꺼짐";
                subText = "위 버튼을 눌러 바로 시작할 수 있어요";
            }
            else if (!string.IsNullOrEmpty(pausedByApp))
            {
                dotCol = p.Caution;
                stateText = pausedByApp + " 사용 중 · 자동 일시정지";
                subText = "음성 대화가 끝나면 자동으로 다시 대기해요";
            }
            else
            {
                dotCol = listenCol;
                stateText = "대기 중 · \"헤이 안티\"";
                subText = (pauseOnCall ? "통화 시 자동 일시정지 켜짐 · " : "") + (targetMode == "cli" ? "CLI 모드" : "앱 모드");
            }

            var statusRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, Tokens.Space3, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Ui.Br(dotCol),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            statusRow.Children.Add(Ui.Text(stateText, TextStyle.Label, p.TextPrimary));
            body.Children.Add(statusRow);

            var sub = Ui.Text(subText, TextStyle.Caption, p.TextTertiary);
            sub.Margin = new Thickness(14, 2, 0, 0);
            body.Children.Add(sub);

            // Subtle live mic activity bar when listening
            var track = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = Ui.Br(p.Track),
                Margin = new Thickness(0, Tokens.Space2, 0, 0),
                ClipToBounds = true
            };
            levelFill = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = Ui.Br(wakeEnabled && string.IsNullOrEmpty(pausedByApp) ? listenCol : p.Track),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = App.IsSnapshot ? ContentWidth * 0.28 : 0
            };
            track.Child = levelFill;
            body.Children.Add(track);
            return body;
        }

        protected override void AddMenuItems(ContextMenu m)
        {
            m.Items.Add(Item("음성 모드 바로 시작", TriggerVoiceMode));
            m.Items.Add(Check("음성 호출 대기 (\"헤이 안티\")", wakeEnabled, on =>
            {
                wakeEnabled = on;
                Settings.Set("wake_enabled", on ? "1" : "0");
                WriteLog("wake_enabled=" + on);
                PollAudioGuard();
                Render();
            }));
            m.Items.Add(Check("디스코드·통화 중 자동 일시정지", pauseOnCall, on =>
            {
                pauseOnCall = on;
                Settings.Set("pause_on_call", on ? "1" : "0");
                PollAudioGuard();
                Render();
            }));
            m.Items.Add(Check("다른 모든 앱 마이크 사용 시 일시정지", pauseOnAnyMic, on =>
            {
                pauseOnAnyMic = on;
                Settings.Set("pause_on_any_mic", on ? "1" : "0");
                PollAudioGuard();
                Render();
            }));

            m.Items.Add(new Separator());
            m.Items.Add(Check("실행 대상: Antigravity 앱", targetMode == "app", on =>
            {
                targetMode = "app";
                Settings.Set("target_mode", targetMode);
                Render();
            }));
            m.Items.Add(Check("실행 대상: Antigravity CLI (게임용 백그라운드)", targetMode == "cli", on =>
            {
                targetMode = "cli";
                Settings.Set("target_mode", targetMode);
                Render();
            }));

            m.Items.Add(new Separator());
            m.Items.Add(Item("호출어 파일 열기 (keywords.txt)", () =>
            {
                try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + keywordsFile + "\"") { UseShellExecute = true }); }
                catch { }
            }));
            m.Items.Add(Item("로그 파일 열기 (wake.log)", () =>
            {
                try
                {
                    if (!File.Exists(logFile)) WriteLog("Log opened");
                    Process.Start(new ProcessStartInfo("notepad.exe", "\"" + logFile + "\"") { UseShellExecute = true });
                }
                catch { }
            }));
        }
    }
}
