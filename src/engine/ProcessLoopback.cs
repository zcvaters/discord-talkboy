using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiscordTalkboy
{
    public class ProcessLoopbackCapture : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS { public uint TargetProcessId; public uint ProcessLoopbackMode; }
        [StructLayout(LayoutKind.Sequential)]
        private struct AUDIOCLIENT_ACTIVATION_PARAMS { public uint ActivationType; public AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS ProcessLoopbackParams; }
        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT_BLOB { public ushort vt, r1, r2, r3; public uint cbSize; public IntPtr pBlobData; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

        [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAgileObject { }
        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceAsyncOperation
        {
            [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
        }
        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceCompletionHandler
        {
            [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, ref WAVEFORMATEX pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, ref WAVEFORMATEX pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }
        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        // Owns both the wait handle and native blob lifetime safely even if activation times out
        private class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            private readonly object _gate = new object();
            private ManualResetEvent _done = new ManualResetEvent(false);
            private bool _abandoned = false;
            private bool _completed = false;
            public IntPtr BlobPtr = IntPtr.Zero;
            public int ResultHr;
            public object InterfaceObj;

            public bool Wait(int timeoutMs)
            {
                ManualResetEvent evt;
                lock (_gate) { evt = _done; }
                return evt != null && evt.WaitOne(timeoutMs);
            }

            public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
            {
                int hr = 0;
                object iface = null;
                try { op.GetActivateResult(out hr, out iface); } catch { }

                lock (_gate)
                {
                    _completed = true;
                    if (_abandoned)
                    {
                        if (iface != null) { try { Marshal.ReleaseComObject(iface); } catch { } }
                        FreeNativeLocked();
                        DisposeEventLocked();
                        return 0;
                    }
                    ResultHr = hr;
                    InterfaceObj = iface;
                    if (_done != null) _done.Set();
                }
                return 0;
            }

            public void CleanupAfterWait(bool timedOut)
            {
                lock (_gate)
                {
                    if (timedOut && !_completed)
                    {
                        // Do NOT free BlobPtr until ActivateCompleted fires; mark abandoned so callback cleans up safely
                        _abandoned = true;
                        return;
                    }
                    FreeNativeLocked();
                    DisposeEventLocked();
                }
            }

            private void FreeNativeLocked()
            {
                if (BlobPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(BlobPtr);
                    BlobPtr = IntPtr.Zero;
                }
            }

            private void DisposeEventLocked()
            {
                if (_done != null)
                {
                    try { _done.Dispose(); } catch { }
                    _done = null;
                }
            }
        }

        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath, ref Guid riid, ref PROPVARIANT_BLOB activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation activationOperation);

        private readonly uint _targetPid;
        private readonly Action<float[], int> _onAudio;
        private readonly Action<int> _onSilenceFrames;
        private Thread _thread;
        private volatile bool _stopFlag;
        private volatile bool _startedOk;
        public volatile bool IsRunning;
        public string LastError = "";
        public uint TargetPid { get { return _targetPid; } }

        public ProcessLoopbackCapture(uint targetPid, Action<float[], int> onAudio, Action<int> onSilenceFrames)
        {
            _targetPid = targetPid; _onAudio = onAudio; _onSilenceFrames = onSilenceFrames;
        }

        public bool Start()
        {
            var readyEvt = new ManualResetEvent(false);
            bool readyDisposed = false;
            object readyGate = new object();
            Action signalReady = delegate
            {
                lock (readyGate) { if (!readyDisposed) readyEvt.Set(); }
            };

            _startedOk = false;

            _thread = new Thread(delegate()
            {
                IAudioClient client = null;
                IAudioCaptureClient cap = null;
                IActivateAudioInterfaceAsyncOperation op = null;
                var handler = new CompletionHandler();
                bool activationTimedOut = false;

                try
                {
                    var actParams = new AUDIOCLIENT_ACTIVATION_PARAMS
                    {
                        ActivationType = 1,
                        ProcessLoopbackParams = new AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS { TargetProcessId = _targetPid, ProcessLoopbackMode = 0 }
                    };
                    int sz = Marshal.SizeOf(typeof(AUDIOCLIENT_ACTIVATION_PARAMS));
                    handler.BlobPtr = Marshal.AllocCoTaskMem(sz);
                    Marshal.StructureToPtr(actParams, handler.BlobPtr, false);
                    var pv = new PROPVARIANT_BLOB { vt = 65, cbSize = (uint)sz, pBlobData = handler.BlobPtr };

                    Guid iidAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                    int hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iidAudioClient, ref pv, handler, out op);
                    if (hr != 0) { LastError = "Activate HR=0x" + hr.ToString("X8"); signalReady(); return; }
                    if (!handler.Wait(3000)) { activationTimedOut = true; LastError = "Timeout"; signalReady(); return; }
                    if (handler.ResultHr != 0) { LastError = "Result HR=0x" + handler.ResultHr.ToString("X8"); signalReady(); return; }

                    client = (IAudioClient)handler.InterfaceObj;
                    handler.InterfaceObj = null;
                    var wf = new WAVEFORMATEX { wFormatTag = 3, nChannels = 2, nSamplesPerSec = 48000, wBitsPerSample = 32, nBlockAlign = 8, nAvgBytesPerSec = 48000 * 8, cbSize = 0 };
                    int initHr = client.Initialize(0, 0x00020000, 1000000, 0, ref wf, IntPtr.Zero);
                    if (initHr != 0) { LastError = "Init HR=0x" + initHr.ToString("X8"); signalReady(); return; }

                    Guid iidCap = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                    object capObj;
                    int svcHr = client.GetService(ref iidCap, out capObj);
                    if (svcHr != 0) { LastError = "GetService HR=0x" + svcHr.ToString("X8"); signalReady(); return; }
                    cap = (IAudioCaptureClient)capObj;

                    int startHr = client.Start();
                    if (startHr != 0) { LastError = "Start HR=0x" + startHr.ToString("X8"); signalReady(); return; }

                    // Activation finished cleanly; release op and blob now before capture loop
                    handler.CleanupAfterWait(false);
                    if (op != null) { try { Marshal.ReleaseComObject(op); } catch { } op = null; }

                    IsRunning = true;
                    _startedOk = true;
                    signalReady();

                    float[] tempBuf = new float[16384];
                    Stopwatch sw = Stopwatch.StartNew();
                    long lastAudioMs = sw.ElapsedMilliseconds;

                    while (!_stopFlag)
                    {
                        bool gotPacket = false; uint pkt = 0;
                        if (cap.GetNextPacketSize(out pkt) != 0) break;
                        while (pkt > 0 && !_stopFlag)
                        {
                            gotPacket = true;
                            IntPtr dataPtr; uint frames, flags; ulong devPos, qpcPos;
                            if (cap.GetBuffer(out dataPtr, out frames, out flags, out devPos, out qpcPos) != 0) break;
                            try
                            {
                                if (frames > 0 && !_stopFlag)
                                {
                                    if ((flags & 2) != 0) { if (_onSilenceFrames != null) _onSilenceFrames((int)frames); }
                                    else
                                    {
                                        int floats = (int)(frames * 2);
                                        if (tempBuf.Length < floats) tempBuf = new float[floats];
                                        Marshal.Copy(dataPtr, tempBuf, 0, floats);
                                        if (_onAudio != null) _onAudio(tempBuf, floats);
                                    }
                                }
                            }
                            finally { cap.ReleaseBuffer(frames); }
                            lastAudioMs = sw.ElapsedMilliseconds;
                            if (cap.GetNextPacketSize(out pkt) != 0) break;
                        }
                        if (!gotPacket)
                        {
                            long nowMs = sw.ElapsedMilliseconds;
                            long gapMs = nowMs - lastAudioMs;
                            if (gapMs >= 40 && !_stopFlag)
                            {
                                int silFrames = (int)Math.Min(48000 / 5, gapMs * 48);
                                if (_onSilenceFrames != null) _onSilenceFrames(silFrames);
                                lastAudioMs = nowMs;
                            }
                            Thread.Sleep(10);
                        }
                    }
                }
                catch (Exception ex) { LastError = ex.Message; signalReady(); }
                finally
                {
                    IsRunning = false;
                    handler.CleanupAfterWait(activationTimedOut);
                    try { if (op != null) Marshal.ReleaseComObject(op); } catch { }
                    try { if (client != null) client.Stop(); } catch { }
                    try { if (cap != null) Marshal.ReleaseComObject(cap); } catch { }
                    try { if (client != null) Marshal.ReleaseComObject(client); } catch { }
                }
            });
            _thread.IsBackground = true;
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
            readyEvt.WaitOne(3500);
            lock (readyGate) { readyDisposed = true; readyEvt.Dispose(); }
            return _startedOk;
        }

        public void Dispose()
        {
            _stopFlag = true;
            if (_thread != null && _thread.IsAlive) _thread.Join(1200);
            IsRunning = false;
        }
    }

    public static class ProcessTreeHelper
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);

        public static uint FindDiscordRootPid()
        {
            var discordParents = new Dictionary<uint, uint>();
            IntPtr snap = CreateToolhelp32Snapshot(0x00000002, 0);
            if (snap == IntPtr.Zero || snap.ToInt64() == -1) return 0;
            try
            {
                var pe = new PROCESSENTRY32();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (Process32First(snap, ref pe))
                {
                    do
                    {
                        string name = pe.szExeFile ?? "";
                        if (name.Equals("Discord.exe", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("DiscordPTB.exe", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("DiscordCanary.exe", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Vesktop.exe", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Equibop.exe", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Legcord.exe", StringComparison.OrdinalIgnoreCase))
                            discordParents[pe.th32ProcessID] = pe.th32ParentProcessID;
                    } while (Process32Next(snap, ref pe));
                }
            }
            finally { CloseHandle(snap); }
            if (discordParents.Count == 0) return 0;

            var rootChildCount = new Dictionary<uint, int>();
            foreach (var kv in discordParents)
            {
                uint cur = kv.Key; int guard = 0;
                while (discordParents.ContainsKey(discordParents[cur]) && guard < 16) { cur = discordParents[cur]; guard++; }
                if (!rootChildCount.ContainsKey(cur)) rootChildCount[cur] = 0;
                rootChildCount[cur]++;
            }
            uint bestRoot = 0; int bestCount = -1;
            foreach (var kv in rootChildCount) if (kv.Value > bestCount) { bestCount = kv.Value; bestRoot = kv.Key; }
            return bestRoot;
        }
    }
}
