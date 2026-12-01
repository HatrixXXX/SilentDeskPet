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
        private AudioClient capture;
        private AudioCaptureClient reader;
        private Thread captureThread;
        private string deviceId;
        private float[] scratch = new float[0];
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
                    using (var enumerator = new MMDeviceEnumerator())
                    using (var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    {
                        if (device.ID != deviceId)
                        {
                            CloseCapture();
                            nextAttempt = internalNow;
                            failedAttempts = 0;
                        }
                    }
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
        private void OpenCapture(double now)
        {
            try
            {
                int session = Interlocked.Increment(ref generation);
                using (var enumerator = new MMDeviceEnumerator())
                using (var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                {
                    deviceId = device.ID;
                    capture = device.AudioClient;
                    // Shared render-loopback only. A known float format avoids device-specific PCM paths.
                    capture.Initialize(AudioClientShareMode.Shared,
                        AudioClientStreamFlags.Loopback | AudioClientStreamFlags.AutoConvertPcm |
                        AudioClientStreamFlags.SrcDefaultQuality, 1000000, 0,
                        WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), Guid.Empty);
                    reader = capture.AudioCaptureClient;
                    capture.Start();
                    var packetReader = reader;
                    captureThread = new Thread(() => CaptureLoop(packetReader, session))
                    { IsBackground = true, Name = "SilentDeskPet system audio" };
                    captureThread.Start();
                }
                available = true;
                status = "Listening to system audio";
                nextDeviceCheck = now + 1;
                failedAttempts = 0;
            }
            catch (Exception e)
            {
                CloseCapture();
                ScheduleRetry(now, e.GetType().Name);
            }
        }

        private void CaptureLoop(AudioCaptureClient packetReader, int session)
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
                        int sampleCount = frames * 2;
                        try
                        {
                            lock (gate)
                            {
                                if (session != Volatile.Read(ref generation)) continue;
                                if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0) analyzer.Reset();
                                if (scratch.Length < sampleCount) scratch = new float[sampleCount];
                                if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(scratch, 0, sampleCount);
                                else Marshal.Copy(buffer, scratch, 0, sampleCount);
                                double now = clock.Elapsed.TotalSeconds;
                                latest = analyzer.Process(scratch, sampleCount, 2, 48000, now);
                                latest.Timestamp = now + timeOffset;
                            }
                        }
                        finally
                        {
                            if (scratch.Length >= sampleCount) Array.Clear(scratch, 0, sampleCount);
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
            if (captureThread != null) { captureThread.Join(); captureThread = null; }
            reader = null;
            try { if (oldCapture != null) oldCapture.Stop(); }
            catch (Exception e) { status = "System audio stopped (" + e.GetType().Name + ")"; }
            try { if (oldCapture != null) oldCapture.Dispose(); }
            catch (Exception e) { status = "System audio stopped (" + e.GetType().Name + ")"; }
            if (scratch.Length != 0) Array.Clear(scratch, 0, scratch.Length);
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
