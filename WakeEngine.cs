// Local offline keyword spotting via sherpa-onnx C-API + Win32 waveIn 16kHz PCM capture.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace VoiceWakeWidget
{
    static class SherpaNative
    {
        const string Dll = "sherpa-onnx-c-api.dll";

        [StructLayout(LayoutKind.Sequential)]
        public struct FeatureConfig
        {
            public int SampleRate;
            public int FeatureDim;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TransducerConfig
        {
            public IntPtr Encoder;
            public IntPtr Decoder;
            public IntPtr Joiner;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ParaformerConfig
        {
            public IntPtr Encoder;
            public IntPtr Decoder;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SingleModelConfig
        {
            public IntPtr Model;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct OnlineModelConfig
        {
            public TransducerConfig Transducer;
            public ParaformerConfig Paraformer;
            public SingleModelConfig Zipformer2Ctc;
            public IntPtr Tokens;
            public int NumThreads;
            public IntPtr Provider;
            public int Debug;
            public IntPtr ModelType;
            public IntPtr ModelingUnit;
            public IntPtr BpeVocab;
            public IntPtr TokensBuf;
            public int TokensBufSize;
            public SingleModelConfig NemoCtc;
            public SingleModelConfig ToneCtc;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KeywordSpotterConfig
        {
            public FeatureConfig FeatConfig;
            public OnlineModelConfig ModelConfig;
            public int MaxActivePaths;
            public int NumTrailingBlanks;
            public float KeywordsScore;
            public float KeywordsThreshold;
            public IntPtr KeywordsFile;
            public IntPtr KeywordsBuf;
            public int KeywordsBufSize;
        }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxCreateKeywordSpotter(ref KeywordSpotterConfig config);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDestroyKeywordSpotter(IntPtr spotter);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxCreateKeywordStream(IntPtr spotter);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDestroyOnlineStream(IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxOnlineStreamAcceptWaveform(IntPtr stream, int sampleRate, float[] samples, int n);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxOnlineStreamInputFinished(IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int SherpaOnnxIsKeywordStreamReady(IntPtr spotter, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDecodeKeywordStream(IntPtr spotter, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxResetKeywordStream(IntPtr spotter, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxGetKeywordResultAsJson(IntPtr spotter, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxFreeKeywordResultJson(IntPtr s);
    }

    static class WinMM
    {
        public const uint CALLBACK_EVENT = 0x00050000;
        public const uint WAVE_MAPPER = 0xFFFFFFFF;
        public const uint WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        public static extern uint waveInOpen(out IntPtr hWaveIn, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")]
        public static extern uint waveInPrepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, uint uSize);
        [DllImport("winmm.dll")]
        public static extern uint waveInUnprepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, uint uSize);
        [DllImport("winmm.dll")]
        public static extern uint waveInAddBuffer(IntPtr hWaveIn, IntPtr lpWaveInHdr, uint uSize);
        [DllImport("winmm.dll")]
        public static extern uint waveInStart(IntPtr hWaveIn);
        [DllImport("winmm.dll")]
        public static extern uint waveInStop(IntPtr hWaveIn);
        [DllImport("winmm.dll")]
        public static extern uint waveInReset(IntPtr hWaveIn);
        [DllImport("winmm.dll")]
        public static extern uint waveInClose(IntPtr hWaveIn);
    }

    public sealed class WakeEngine : IDisposable
    {
        readonly string modelDir;
        readonly string keywordsFile;
        readonly List<IntPtr> nativeStrings = new List<IntPtr>();
        IntPtr spotter;
        IntPtr stream;

        Thread worker;
        volatile bool stopRequested;
        volatile bool captureEnabled;
        DateTime lastTriggerUtc = DateTime.MinValue;
        readonly object stateLock = new object();

        public event Action<string> KeywordDetected;
        public event Action<double> AudioLevelChanged;
        public event Action<string> ErrorOccurred;
        public event Action<string> LogMessage;

        public bool IsLoaded { get { return spotter != IntPtr.Zero; } }
        public string LoadError { get; private set; }

        void Log(string msg)
        {
            var cb = LogMessage;
            if (cb != null) cb(msg);
        }

        public WakeEngine(string modelDir, string keywordsFile, Action<string> logger = null)
        {
            this.modelDir = modelDir;
            this.keywordsFile = keywordsFile;
            if (logger != null) LogMessage += logger;
            InitSpotter();
        }

        IntPtr AllocUtf8(string s)
        {
            if (string.IsNullOrEmpty(s)) return IntPtr.Zero;
            var bytes = Encoding.UTF8.GetBytes(s);
            var ptr = Marshal.AllocHGlobal(bytes.Length + 1);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            Marshal.WriteByte(ptr, bytes.Length, 0);
            nativeStrings.Add(ptr);
            return ptr;
        }

        static string ReadUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return "";
            var buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        void InitSpotter()
        {
            try
            {
                string encoder = Path.Combine(modelDir, "encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx");
                if (!File.Exists(encoder)) encoder = Path.Combine(modelDir, "encoder-epoch-12-avg-2-chunk-16-left-64.onnx");
                string decoder = Path.Combine(modelDir, "decoder-epoch-12-avg-2-chunk-16-left-64.onnx");
                string joiner = Path.Combine(modelDir, "joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx");
                if (!File.Exists(joiner)) joiner = Path.Combine(modelDir, "joiner-epoch-12-avg-2-chunk-16-left-64.onnx");
                string tokens = Path.Combine(modelDir, "tokens.txt");

                if (!File.Exists(encoder) || !File.Exists(decoder) || !File.Exists(joiner) || !File.Exists(tokens))
                {
                    LoadError = "KWS 모델 파일이 없습니다 (" + modelDir + ")";
                    return;
                }
                if (!File.Exists(keywordsFile))
                {
                    LoadError = "keywords.txt 파일이 없습니다.";
                    return;
                }

                var cfg = new SherpaNative.KeywordSpotterConfig();
                cfg.FeatConfig.SampleRate = 16000;
                cfg.FeatConfig.FeatureDim = 80;
                cfg.ModelConfig.Transducer.Encoder = AllocUtf8(encoder);
                cfg.ModelConfig.Transducer.Decoder = AllocUtf8(decoder);
                cfg.ModelConfig.Transducer.Joiner = AllocUtf8(joiner);
                cfg.ModelConfig.Tokens = AllocUtf8(tokens);
                cfg.ModelConfig.NumThreads = 1;
                cfg.ModelConfig.Provider = AllocUtf8("cpu");
                cfg.ModelConfig.Debug = 0;
                cfg.MaxActivePaths = 4;
                cfg.NumTrailingBlanks = 1;
                cfg.KeywordsScore = 1.5f;
                cfg.KeywordsThreshold = 0.25f;
                cfg.KeywordsFile = AllocUtf8(keywordsFile);

                spotter = SherpaNative.SherpaOnnxCreateKeywordSpotter(ref cfg);
                if (spotter == IntPtr.Zero)
                {
                    LoadError = "SherpaOnnxCreateKeywordSpotter 초기화 실패";
                    return;
                }
                stream = SherpaNative.SherpaOnnxCreateKeywordStream(spotter);
                if (stream == IntPtr.Zero)
                {
                    LoadError = "SherpaOnnxCreateKeywordStream 생성 실패";
                    Log("ERROR: " + LoadError);
                }
                else
                {
                    Log("KWS engine loaded (" + Path.GetFileName(encoder) + ", keywords=" + Path.GetFileName(keywordsFile) + ")");
                }
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                Log("ERROR InitSpotter: " + ex.Message);
            }
        }

        /// <summary>Offline test on a 16kHz 16-bit mono WAV file. Returns detected keywords.</summary>
        public List<string> TestWav(string wavPath)
        {
            var found = new List<string>();
            if (!IsLoaded) return found;
            var raw = File.ReadAllBytes(wavPath);
            // Find "data" chunk
            int pos = 12;
            int dataOffset = 44;
            int dataSize = raw.Length - 44;
            while (pos + 8 <= raw.Length)
            {
                string id = Encoding.ASCII.GetString(raw, pos, 4);
                int sz = BitConverter.ToInt32(raw, pos + 4);
                if (id == "data") { dataOffset = pos + 8; dataSize = Math.Min(sz, raw.Length - dataOffset); break; }
                pos += 8 + sz;
            }
            int sampleCount = dataSize / 2;
            var samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
                samples[i] = BitConverter.ToInt16(raw, dataOffset + i * 2) / 32768f;

            var s = SherpaNative.SherpaOnnxCreateKeywordStream(spotter);
            try
            {
                int chunk = 1600;
                var ser = new JavaScriptSerializer();
                for (int off = 0; off < samples.Length; off += chunk)
                {
                    int n = Math.Min(chunk, samples.Length - off);
                    var slice = new float[n];
                    Array.Copy(samples, off, slice, 0, n);
                    SherpaNative.SherpaOnnxOnlineStreamAcceptWaveform(s, 16000, slice, n);
                    while (SherpaNative.SherpaOnnxIsKeywordStreamReady(spotter, s) != 0)
                    {
                        SherpaNative.SherpaOnnxDecodeKeywordStream(spotter, s);
                        string kw = ReadKeyword(s, ser);
                        if (!string.IsNullOrEmpty(kw))
                        {
                            found.Add(kw);
                            SherpaNative.SherpaOnnxResetKeywordStream(spotter, s);
                        }
                    }
                }
                SherpaNative.SherpaOnnxOnlineStreamInputFinished(s);
                while (SherpaNative.SherpaOnnxIsKeywordStreamReady(spotter, s) != 0)
                {
                    SherpaNative.SherpaOnnxDecodeKeywordStream(spotter, s);
                    string kw = ReadKeyword(s, ser);
                    if (!string.IsNullOrEmpty(kw))
                    {
                        found.Add(kw);
                        SherpaNative.SherpaOnnxResetKeywordStream(spotter, s);
                    }
                }
            }
            finally
            {
                SherpaNative.SherpaOnnxDestroyOnlineStream(s);
            }
            return found;
        }

        string ReadKeyword(IntPtr st, JavaScriptSerializer ser)
        {
            IntPtr jp = SherpaNative.SherpaOnnxGetKeywordResultAsJson(spotter, st);
            if (jp == IntPtr.Zero) return null;
            try
            {
                string json = ReadUtf8(jp);
                if (string.IsNullOrEmpty(json)) return null;
                var d = ser.Deserialize<Dictionary<string, object>>(json);
                object kw;
                if (d != null && d.TryGetValue("keyword", out kw) && kw != null)
                {
                    string k = kw.ToString().Trim();
                    return k.Length > 0 ? k : null;
                }
            }
            catch { }
            finally
            {
                SherpaNative.SherpaOnnxFreeKeywordResultJson(jp);
            }
            return null;
        }

        public void SetCapturing(bool enable)
        {
            lock (stateLock)
            {
                captureEnabled = enable;
                if (enable && IsLoaded && worker == null && !stopRequested)
                {
                    worker = new Thread(CaptureLoop) { IsBackground = true, Name = "WakeCapture" };
                    worker.Start();
                }
            }
        }

        void CaptureLoop()
        {
            var ser = new JavaScriptSerializer();
            while (!stopRequested)
            {
                if (!captureEnabled)
                {
                    var lvl = AudioLevelChanged;
                    if (lvl != null) lvl(0);
                    Thread.Sleep(200);
                    continue;
                }

                RunWaveInSession(ser);
                if (!stopRequested && captureEnabled) Thread.Sleep(500);
            }
        }

        void RunWaveInSession(JavaScriptSerializer ser)
        {
            const int sampleRate = 16000;
            const int chunkSamples = 1600; // 100ms
            const int chunkBytes = chunkSamples * 2;
            const int bufCount = 4;

            var ev = new AutoResetEvent(false);
            IntPtr hWaveIn = IntPtr.Zero;
            var hdrPtrs = new IntPtr[bufCount];
            var dataPtrs = new IntPtr[bufCount];
            int hdrSize = Marshal.SizeOf(typeof(WinMM.WAVEHDR));

            try
            {
                var fmt = new WinMM.WAVEFORMATEX
                {
                    wFormatTag = 1, // PCM
                    nChannels = 1,
                    nSamplesPerSec = sampleRate,
                    wBitsPerSample = 16,
                    nBlockAlign = 2,
                    nAvgBytesPerSec = sampleRate * 2,
                    cbSize = 0
                };

                uint rc = WinMM.waveInOpen(out hWaveIn, WinMM.WAVE_MAPPER, ref fmt, ev.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, WinMM.CALLBACK_EVENT);
                if (rc != 0)
                {
                    string m = "마이크를 열 수 없습니다 (code " + rc + ")";
                    Log("ERROR: " + m);
                    var err = ErrorOccurred;
                    if (err != null) err(m);
                    Thread.Sleep(2000);
                    return;
                }
                Log("Mic capture started (16kHz mono)");

                for (int i = 0; i < bufCount; i++)
                {
                    dataPtrs[i] = Marshal.AllocHGlobal(chunkBytes);
                    hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                    var h = new WinMM.WAVEHDR
                    {
                        lpData = dataPtrs[i],
                        dwBufferLength = chunkBytes
                    };
                    Marshal.StructureToPtr(h, hdrPtrs[i], false);
                    WinMM.waveInPrepareHeader(hWaveIn, hdrPtrs[i], (uint)hdrSize);
                    WinMM.waveInAddBuffer(hWaveIn, hdrPtrs[i], (uint)hdrSize);
                }

                SherpaNative.SherpaOnnxResetKeywordStream(spotter, stream);
                WinMM.waveInStart(hWaveIn);

                var pcm = new short[chunkSamples];
                var flt = new float[chunkSamples];
                double peakRms = 0;
                var lastStatUtc = DateTime.UtcNow;

                while (!stopRequested && captureEnabled)
                {
                    ev.WaitOne(150);
                    if (stopRequested || !captureEnabled) break;

                    for (int i = 0; i < bufCount; i++)
                    {
                        var h = (WinMM.WAVEHDR)Marshal.PtrToStructure(hdrPtrs[i], typeof(WinMM.WAVEHDR));
                        if ((h.dwFlags & WinMM.WHDR_DONE) == 0) continue;

                        int nSamples = (int)(h.dwBytesRecorded / 2);
                        if (nSamples > 0)
                        {
                            if (nSamples > chunkSamples) nSamples = chunkSamples;
                            Marshal.Copy(h.lpData, pcm, 0, nSamples);
                            double sumSq = 0;
                            for (int k = 0; k < nSamples; k++)
                            {
                                float f = pcm[k] / 32768f;
                                flt[k] = f;
                                sumSq += f * f;
                            }
                            double rms = Math.Sqrt(sumSq / nSamples);
                            if (rms > peakRms) peakRms = rms;
                            var lvl = AudioLevelChanged;
                            if (lvl != null) lvl(Math.Min(1.0, rms * 8.0));

                            if ((DateTime.UtcNow - lastStatUtc).TotalSeconds >= 10.0)
                            {
                                Log(string.Format("Listening heartbeat | peak_rms={0:F4}", peakRms));
                                peakRms = 0;
                                lastStatUtc = DateTime.UtcNow;
                            }

                            SherpaNative.SherpaOnnxOnlineStreamAcceptWaveform(stream, sampleRate, flt, nSamples);
                            while (SherpaNative.SherpaOnnxIsKeywordStreamReady(spotter, stream) != 0)
                            {
                                SherpaNative.SherpaOnnxDecodeKeywordStream(spotter, stream);
                                string kw = ReadKeyword(stream, ser);
                                if (!string.IsNullOrEmpty(kw))
                                {
                                    SherpaNative.SherpaOnnxResetKeywordStream(spotter, stream);
                                    Log("DETECTED keyword: " + kw);
                                    if ((DateTime.UtcNow - lastTriggerUtc).TotalSeconds >= 4.0)
                                    {
                                        lastTriggerUtc = DateTime.UtcNow;
                                        var det = KeywordDetected;
                                        if (det != null) det(kw);
                                    }
                                }
                            }
                        }

                        // Re-queue buffer
                        h.dwFlags &= ~WinMM.WHDR_DONE;
                        h.dwBytesRecorded = 0;
                        Marshal.StructureToPtr(h, hdrPtrs[i], false);
                        WinMM.waveInAddBuffer(hWaveIn, hdrPtrs[i], (uint)hdrSize);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("ERROR Capture: " + ex.Message);
                var err = ErrorOccurred;
                if (err != null) err(ex.Message);
            }
            finally
            {
                if (hWaveIn != IntPtr.Zero)
                {
                    Log("Mic capture stopped");
                    try { WinMM.waveInStop(hWaveIn); } catch { }
                    try { WinMM.waveInReset(hWaveIn); } catch { }
                    for (int i = 0; i < bufCount; i++)
                    {
                        if (hdrPtrs[i] != IntPtr.Zero)
                        {
                            try { WinMM.waveInUnprepareHeader(hWaveIn, hdrPtrs[i], (uint)hdrSize); } catch { }
                        }
                    }
                    try { WinMM.waveInClose(hWaveIn); } catch { }
                }
                for (int i = 0; i < bufCount; i++)
                {
                    if (hdrPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(hdrPtrs[i]);
                    if (dataPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(dataPtrs[i]);
                }
                ev.Dispose();
                var lvl = AudioLevelChanged;
                if (lvl != null) lvl(0);
            }
        }

        public void Dispose()
        {
            stopRequested = true;
            captureEnabled = false;
            try { if (worker != null && worker.IsAlive) worker.Join(1500); } catch { }
            if (stream != IntPtr.Zero) { SherpaNative.SherpaOnnxDestroyOnlineStream(stream); stream = IntPtr.Zero; }
            if (spotter != IntPtr.Zero) { SherpaNative.SherpaOnnxDestroyKeywordSpotter(spotter); spotter = IntPtr.Zero; }
            foreach (var p in nativeStrings) Marshal.FreeHGlobal(p);
            nativeStrings.Clear();
        }
    }
}
