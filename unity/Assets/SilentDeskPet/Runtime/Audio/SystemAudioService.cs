using System;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using SilentDeskPet.Core;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN || SILENTDESKPET_AUDIO_TESTS
using NAudio.CoreAudioApi;
using NAudio.Wave;
#endif

namespace SilentDeskPet.Audio
{
    public sealed class SystemAudioService : IDisposable
    {
        private readonly object gate = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly BeatAnalyzer analyzer = new BeatAnalyzer();
        private AudioFeatures latest;
        private bool enabled = true, started, disposed;
        private volatile bool available;
        private volatile string status = "System audio stopped";
        private volatile string captureFailure;
        private double timeOffset, nextAttempt, nextDeviceCheck;
        private int generation, failedAttempts;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN || SILENTDESKPET_AUDIO_TESTS
        private static readonly Guid MediaSubtypePcm = new Guid("00000001-0000-0010-8000-00aa00389b71");
        private static readonly Guid MediaSubtypeIeeeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
        private enum CaptureEncoding { Float32, Pcm16, Pcm24, Pcm32 }

        private AudioClient capture;
        private AudioCaptureClient reader;
        private Thread captureThread;
        private string deviceId, preferredDeviceId;
        private int captureSampleRate, captureChannels;
        private CaptureEncoding captureEncoding;
        private double lastActiveAudio;
        private float[] scratch = new float[0];
        private byte[] byteScratch = new byte[0];
#endif

        public AudioFeatures Latest { get { lock (gate) return latest; } }
        public int Session => generation;
        public bool Available { get { return available; } }
        public string Status { get { return status; } }

        // Lifecycle methods and this setter belong on the Unity/main thread.
        // The capture worker only publishes aggregate features under gate.
        public bool Enabled
        {
            get { return enabled; }
            set
            {
                if (enabled == value || disposed) return;
                enabled = value;
                if (!value) { CloseCapture(); status = "System audio off"; }
                else { nextAttempt = 0; failedAttempts = 0; status = "System audio waiting"; }
            }
        }

        public void Configure(float sensitivity)
        { lock (gate) analyzer.Configure(sensitivity); }

        public void Start()
        {
            if (disposed) throw new ObjectDisposedException(nameof(SystemAudioService));
            if (started) return;
            started = true;
            nextAttempt = 0;
            Tick(clock.Elapsed.TotalSeconds);
        }

        public void Tick(double now)
        {
            if (disposed) return;
            double internalNow = clock.Elapsed.TotalSeconds;
            lock (gate)
            {
                timeOffset = now - internalNow;
                latest = analyzer.Advance(internalNow);
                latest.Timestamp = now;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN || SILENTDESKPET_AUDIO_TESTS
                if (latest.Rms > .0015f) lastActiveAudio = internalNow;
#endif
            }
            if (!started) return;
            if (!enabled) { status = "System audio off"; return; }
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN || SILENTDESKPET_AUDIO_TESTS
            if (captureFailure != null)
            {
                string reason = captureFailure;
                CloseCapture();
                ScheduleRetry(internalNow, reason);
            }
            if (capture != null && internalNow >= nextDeviceCheck)
            {
                nextDeviceCheck = internalNow + 1;
                try
                {
                    CheckDevice(internalNow);
                }
                catch (Exception e)
                {
                    CloseCapture();
                    ScheduleRetry(internalNow, e.GetType().Name);
                }
            }
            if (capture == null && internalNow >= nextAttempt) OpenCapture(internalNow);
#else
            status = "System audio requires Windows";
#endif
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN || SILENTDESKPET_AUDIO_TESTS
        private static bool TryClassifyFormat(WaveFormat format, out CaptureEncoding encoding)
        {
            encoding = default(CaptureEncoding);
            if (format.Channels < 1 || format.SampleRate < 8000) return false;
            bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                (format is WaveFormatExtensible extF && extF.SubFormat == MediaSubtypeIeeeFloat);
            bool isPcm = format.Encoding == WaveFormatEncoding.Pcm ||
                (format is WaveFormatExtensible extP && extP.SubFormat == MediaSubtypePcm);
            if (isFloat && format.BitsPerSample == 32) { encoding = CaptureEncoding.Float32; return true; }
            if (!isPcm) return false;
            switch (format.BitsPerSample)
            {
                case 16: encoding = CaptureEncoding.Pcm16; return true;
                case 24: encoding = CaptureEncoding.Pcm24; return true;
                case 32: encoding = CaptureEncoding.Pcm32; return true;
                default: return false;
            }
        }

        private static float TryGetPeak(MMDevice device)
        {
            try { return device.AudioMeterInformation.MasterPeakValue; }
            catch { return 0f; }
        }

        private static MMDevice TryGetDevice(MMDeviceEnumerator enumerator, string id)
        {
            try { return enumerator.GetDevice(id); }
            catch (COMException) { return null; }
        }

        private static MMDevice TryGetDefaultDevice(MMDeviceEnumerator enumerator)
        {
            try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
            catch (COMException) { return null; }
        }

        // The caller owns the returned endpoint. Dispose every other enumerated endpoint.
        private static MMDevice FindLoudestDevice(MMDeviceEnumerator enumerator, string excludedId, out float peak)
        {
            peak = 0;
            MMDevice best = null;
            try
            {
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    bool retained = false;
                    try
                    {
                        if (excludedId != null && device.ID == excludedId) continue;
                        float candidatePeak = TryGetPeak(device);
                        if (best != null && candidatePeak <= peak) continue;
                        best?.Dispose();
                        best = device;
                        peak = candidatePeak;
                        retained = true;
                    }
                    finally
                    {
                        if (!retained) device.Dispose();
                    }
                }
                var selected = best;
                best = null;
                return selected;
            }
            finally { best?.Dispose(); }
        }

        private static MMDevice SelectTargetDevice(MMDeviceEnumerator enumerator, string preferredId)
        {
            if (!string.IsNullOrEmpty(preferredId))
            {
                var preferred = TryGetDevice(enumerator, preferredId);
                bool selected = false;
                try
                {
                    selected = preferred != null && preferred.State == DeviceState.Active && preferred.DataFlow == DataFlow.Render;
                    if (selected) return preferred;
                }
                finally { if (!selected) preferred?.Dispose(); }
            }

            MMDevice fallback = TryGetDefaultDevice(enumerator);
            MMDevice loudest = null;
            try
            {
                if (fallback == null || TryGetPeak(fallback) < .0015f)
                {
                    loudest = FindLoudestDevice(enumerator, null, out float peak);
                    if (peak >= .002f || fallback == null)
                    {
                        var selected = loudest;
                        loudest = null;
                        return selected;
                    }
                }
                var defaultDevice = fallback;
                fallback = null;
                return defaultDevice;
            }
            finally
            {
                loudest?.Dispose();
                fallback?.Dispose();
            }
        }

        private void CheckDevice(double now)
        {
            using (var enumerator = new MMDeviceEnumerator())
            using (var current = TryGetDevice(enumerator, deviceId))
            {
                if (current == null || current.State != DeviceState.Active)
                {
                    Reconnect(now, null);
                    return;
                }

                using (var defaultDevice = TryGetDefaultDevice(enumerator))
                {
                    string defaultId = defaultDevice?.ID;
                    bool differentDefault = defaultId != null && defaultId != deviceId;
                    if (differentDefault && TryGetPeak(defaultDevice) >= .002f)
                    {
                        Reconnect(now, defaultId);
                        return;
                    }

                    if (now - lastActiveAudio < 2.0 || TryGetPeak(current) >= .0015f) return;
                    using (var other = FindLoudestDevice(enumerator, deviceId, out float peak))
                    {
                        if (other != null && peak >= .002f) Reconnect(now, other.ID);
                        else if (differentDefault) Reconnect(now, defaultId);
                    }
                }
            }
        }

        private void Reconnect(double now, string targetId)
        {
            preferredDeviceId = targetId;
            CloseCapture();
            nextAttempt = now;
            failedAttempts = 0;
        }

        private void OpenCapture(double now)
        {
            try
            {
                int session = Interlocked.Increment(ref generation);
                using (var enumerator = new MMDeviceEnumerator())
                using (var device = SelectTargetDevice(enumerator, preferredDeviceId))
                {
                    if (device == null) throw new InvalidOperationException("No active render endpoint");
                    deviceId = device.ID;
                    string deviceName;
                    try { deviceName = device.FriendlyName; }
                    catch { deviceName = "default"; }
                    capture = device.AudioClient;
                    WaveFormat format = capture.MixFormat;
                    bool initialized = false;
                    if (TryClassifyFormat(format, out var encoding))
                    {
                        try
                        {
                            capture.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback,
                                1000000, 0, format, Guid.Empty);
                            initialized = true;
                        }
                        catch
                        {
                            capture.Dispose();
                            capture = null;
                            capture = device.AudioClient;
                        }
                    }
                    if (!initialized)
                    {
                        format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
                        encoding = CaptureEncoding.Float32;
                        capture.Initialize(AudioClientShareMode.Shared,
                            AudioClientStreamFlags.Loopback | AudioClientStreamFlags.AutoConvertPcm |
                            AudioClientStreamFlags.SrcDefaultQuality, 1000000, 0, format, Guid.Empty);
                    }
                    captureSampleRate = format.SampleRate;
                    captureChannels = format.Channels;
                    captureEncoding = encoding;
                    reader = capture.AudioCaptureClient;
                    capture.Start();
                    var packetReader = reader;
                    int channels = captureChannels, sampleRate = captureSampleRate;
                    CaptureEncoding packetEncoding = captureEncoding;
                    captureThread = new Thread(() => CaptureLoop(packetReader, session, channels, sampleRate, packetEncoding))
                    { IsBackground = true, Name = "SilentDeskPet system audio" };
                    status = "Listening to system audio (" + deviceName + ", " + captureSampleRate + "Hz " + captureChannels + "ch)";
                    available = true;
                    captureThread.Start();
                }
                preferredDeviceId = null;
                lastActiveAudio = now;
                nextDeviceCheck = now + 1;
                failedAttempts = 0;
            }
            catch (Exception e)
            {
                CloseCapture();
                ScheduleRetry(now, e.GetType().Name);
            }
        }

        private void CaptureLoop(AudioCaptureClient packetReader, int session, int channels, int sampleRate, CaptureEncoding encoding)
        {
            try
            {
                while (session == Volatile.Read(ref generation))
                {
                    while (session == Volatile.Read(ref generation) && packetReader.GetNextPacketSize() > 0)
                    {
                        int frames;
                        AudioClientBufferFlags flags;
                        IntPtr buffer = packetReader.GetBuffer(out frames, out flags);
                        int sampleCount = 0, byteCount = 0;
                        try
                        {
                            if (frames <= 0) continue;
                            sampleCount = checked(frames * channels);
                            lock (gate)
                            {
                                if (session != Volatile.Read(ref generation)) continue;
                                if (scratch.Length < sampleCount) scratch = new float[sampleCount];
                                if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(scratch, 0, sampleCount);
                                else if (encoding == CaptureEncoding.Float32) Marshal.Copy(buffer, scratch, 0, sampleCount);
                                else
                                {
                                    int bytesPerSample = encoding == CaptureEncoding.Pcm16 ? 2 : encoding == CaptureEncoding.Pcm24 ? 3 : 4;
                                    byteCount = checked(sampleCount * bytesPerSample);
                                    if (byteScratch.Length < byteCount) byteScratch = new byte[byteCount];
                                    Marshal.Copy(buffer, byteScratch, 0, byteCount);
                                    DecodePcm(sampleCount, bytesPerSample);
                                }
                                double now = clock.Elapsed.TotalSeconds;
                                latest = analyzer.Process(scratch, sampleCount, channels, sampleRate, now);
                                latest.Timestamp = now + timeOffset;
                            }
                        }
                        finally
                        {
                            if (scratch.Length >= sampleCount) Array.Clear(scratch, 0, sampleCount);
                            if (byteCount > 0 && byteScratch.Length >= byteCount) Array.Clear(byteScratch, 0, byteCount);
                            packetReader.ReleaseBuffer(frames);
                        }
                    }
                    Thread.Sleep(10);
                }
            }
            catch (Exception e)
            {
                if (session == Volatile.Read(ref generation))
                { available = false; captureFailure = e.GetType().Name; }
            }
            // Stop/Dispose run on the owner thread, inside exception guards. A disconnected
            // device must never throw from an unguarded background-thread finally block.
        }

        private void DecodePcm(int sampleCount, int bytesPerSample)
        {
            for (int i = 0, o = 0; i < sampleCount; i++, o += bytesPerSample)
            {
                if (bytesPerSample == 2)
                {
                    short value = unchecked((short)(byteScratch[o] | (byteScratch[o + 1] << 8)));
                    scratch[i] = value / 32768f;
                }
                else
                {
                    int value = bytesPerSample == 3
                        ? (byteScratch[o] << 8) | (byteScratch[o + 1] << 16) | (byteScratch[o + 2] << 24)
                        : byteScratch[o] | (byteScratch[o + 1] << 8) | (byteScratch[o + 2] << 16) | (byteScratch[o + 3] << 24);
                    scratch[i] = value / 2147483648f;
                }
            }
        }

        private void ScheduleRetry(double now, string reason)
        {
            available = false;
            status = "System audio unavailable; retrying (" + reason + ")";
            nextAttempt = now + Math.Min(15, Math.Pow(2, Math.Min(4, failedAttempts++)));
        }
#endif

        private void CloseCapture()
        {
            Interlocked.Increment(ref generation);
            available = false;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN || SILENTDESKPET_AUDIO_TESTS
            var oldCapture = capture;
            capture = null;
            // Never join the capture thread while holding the analysis lock.
            if (captureThread != null)
            {
                if ((captureThread.ThreadState & System.Threading.ThreadState.Unstarted) == 0) captureThread.Join();
                captureThread = null;
            }
            reader = null;
            try { if (oldCapture != null) oldCapture.Stop(); }
            catch (Exception e) { status = "System audio stopped (" + e.GetType().Name + ")"; }
            try { if (oldCapture != null) oldCapture.Dispose(); }
            catch (Exception e) { status = "System audio stopped (" + e.GetType().Name + ")"; }
            if (scratch.Length != 0) Array.Clear(scratch, 0, scratch.Length);
            if (byteScratch.Length != 0) Array.Clear(byteScratch, 0, byteScratch.Length);
#endif
            captureFailure = null;
            lock (gate)
            {
                double timestamp = latest.Timestamp;
                analyzer.Reset();
                latest = new AudioFeatures { Timestamp = timestamp };
            }
        }

        public void Stop()
        {
            started = false;
            CloseCapture();
            status = enabled ? "System audio stopped" : "System audio off";
        }

        public void Dispose()
        {
            if (disposed) return;
            Stop();
            disposed = true;
        }
    }
}
