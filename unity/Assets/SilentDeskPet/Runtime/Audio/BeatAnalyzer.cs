using System;
using SilentDeskPet.Core;

namespace SilentDeskPet.Audio
{
    public sealed class BeatAnalyzer
    {
        private readonly double[] intervals = new double[12];
        private readonly double[] sortedIntervals = new double[12];
        private int rate, channelCount, windowFrames, framesInWindow, intervalCount, intervalIndex;
        private double windowSquares, baseline, previousWindowRms;
        private double lastOnset = double.NegativeInfinity, lastData = double.NegativeInfinity;
        private double previousEnd = double.NaN, period, confidence;
        private float onsetStrength, sensitivity = 1;
        private AudioFeatures latest;

        public void Configure(float value)
        { sensitivity = float.IsNaN(value) ? 1 : Math.Max(.25f, Math.Min(4, value)); }

        public void Reset()
        {
            rate = channelCount = windowFrames = framesInWindow = intervalCount = intervalIndex = 0;
            windowSquares = baseline = previousWindowRms = period = confidence = 0;
            lastOnset = lastData = double.NegativeInfinity;
            previousEnd = double.NaN;
            onsetStrength = 0;
            latest = default(AudioFeatures);
        }

        public AudioFeatures Process(float[] samples, int channels, int sampleRate, double now)
        { return Process(samples, samples == null ? 0 : samples.Length, channels, sampleRate, now); }

        // Only aggregate features and onset intervals survive this call; PCM is never retained.
        public AudioFeatures Process(float[] samples, int sampleCount, int channels, int sampleRate, double now)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            if (channels < 1 || sampleRate < 1000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            if (sampleCount < 0 || sampleCount > samples.Length || sampleCount % channels != 0)
                throw new ArgumentOutOfRangeException(nameof(sampleCount));
            if (double.IsNaN(now) || double.IsInfinity(now)) throw new ArgumentOutOfRangeException(nameof(now));

            int frameCount = sampleCount / channels;
            double duration = frameCount / (double)sampleRate;
            if (rate != sampleRate || channelCount != channels ||
                (!double.IsNaN(previousEnd) && (now < previousEnd - .1 || now - duration - previousEnd > .5)))
            {
                Reset();
                rate = sampleRate;
                channelCount = channels;
                windowFrames = Math.Max(1, sampleRate / 100);
            }
            previousEnd = now;
            if (sampleCount == 0) return Advance(now);

            double squares = 0;
            float peak = 0;
            for (int frame = 0; frame < frameCount; frame++)
            {
                double frameSquares = 0;
                for (int channel = 0; channel < channels; channel++)
                {
                    float value = samples[frame * channels + channel];
                    if (float.IsNaN(value) || float.IsInfinity(value)) value = 0;
                    value = Math.Max(-1, Math.Min(1, value));
                    frameSquares += value * value;
                    peak = Math.Max(peak, Math.Abs(value));
                }
                squares += frameSquares;
                windowSquares += frameSquares / channels;
                if (++framesInWindow >= windowFrames)
                {
                    double time = now - duration + (frame + 1) / (double)sampleRate;
                    AnalyzeWindow(Math.Sqrt(windowSquares / framesInWindow), time);
                    framesInWindow = 0;
                    windowSquares = 0;
                }
            }
            lastData = now;
            latest.Rms = (float)Math.Sqrt(squares / sampleCount);
            latest.Peak = peak;
            return Advance(now);
        }

        private void AnalyzeWindow(double rms, double time)
        {
            double floor = .008 / sensitivity;
            bool rising = rms > previousWindowRms * 1.18 + floor;
            bool aboveBackground = rms > baseline * 1.6 + floor;
            if (rising && aboveBackground && time - lastOnset >= .24)
            {
                double interval = time - lastOnset;
                if (interval > 1.2)
                {
                    intervalCount = intervalIndex = 0;
                    confidence = period = 0;
                }
                else if (interval >= .26)
                {
                    intervals[intervalIndex] = interval;
                    intervalIndex = (intervalIndex + 1) % intervals.Length;
                    intervalCount = Math.Min(intervalCount + 1, intervals.Length);
                    UpdateRhythm();
                }
                lastOnset = time;
                onsetStrength = (float)Clamp((rms - baseline) * sensitivity * 3, 0, 1);
            }
            // Half-second background tracks sustained sounds without retriggering them.
            baseline += (rms - baseline) * .0198013267;
            previousWindowRms = rms;
        }

        private void UpdateRhythm()
        {
            Array.Copy(intervals, sortedIntervals, intervalCount);
            Array.Sort(sortedIntervals, 0, intervalCount);
            period = sortedIntervals[intervalCount / 2];
            if (intervalCount < 5) { confidence = 0; return; }
            double errorSquares = 0;
            for (int i = 0; i < intervalCount; i++)
            {
                double error = (intervals[i] - period) / period;
                errorSquares += error * error;
            }
            double deviation = Math.Sqrt(errorSquares / intervalCount);
            confidence = Clamp((intervalCount - 4) / 4.0, 0, 1) * Clamp(1 - deviation / .12, 0, 1);
        }

        // Called by the owner even when WASAPI emits no callbacks during silence.
        public AudioFeatures Advance(double now)
        {
            double noData = Math.Max(0, now - lastData - .1);
            float energyDecay = (float)Math.Exp(-noData * 14);
            var result = latest;
            result.Rms *= energyDecay;
            result.Peak *= energyDecay;
            result.Onset = onsetStrength * (float)Math.Exp(-Math.Max(0, now - lastOnset) / .075);
            double overdue = Math.Max(0, now - lastOnset - Math.Max(.6, period * 1.5));
            result.BeatConfidence = (float)(confidence * Math.Exp(-overdue * 3));
            result.TempoBpm = result.BeatConfidence >= .1f && period > 0 ? (float)(60 / period) : 0;
            result.Timestamp = now;
            return result;
        }

        private static double Clamp(double value, double min, double max)
        { return Math.Max(min, Math.Min(max, value)); }
    }
}
