using System;
using SilentDeskPet.Core;

namespace SilentDeskPet.Audio
{
    public sealed class BeatAnalyzer
    {
        private const int BufferLength = 500;
        private readonly double[] fluxBuffer = new double[BufferLength];
        private readonly double[] seq = new double[480];
        private readonly double[] centered = new double[480];
        private readonly double[] acf = new double[211];
        private readonly double[] bgScratch = new double[68];
        private int rate, channelCount, windowFrames, framesInWindow, windowsSinceEvaluation;
        private int bufferIndex, bufferCount, lockStreak;
        private double aLow, aMid, aEnv, lp1, lp2, mp1, mp2;
        private double envLow1, envLow2, envMid1, envMid2, envHigh1, envHigh2, envFull1, envFull2;
        private double refLow, refMid, refHigh, recentRms, fluxAvg;
        private double lockedLag, period, smoothConfidence;
        private double lastOnset = double.NegativeInfinity, lastData = double.NegativeInfinity;
        private double previousEnd = double.NaN;
        private float onsetStrength, sensitivity = 1f;
        private AudioFeatures latest;

        public void Configure(float value)
        { sensitivity = float.IsNaN(value) ? 1f : Math.Max(.25f, Math.Min(4f, value)); }

        public void Reset()
        {
            rate = channelCount = windowFrames = framesInWindow = windowsSinceEvaluation = 0;
            bufferIndex = bufferCount = lockStreak = 0;
            aLow = aMid = aEnv = lp1 = lp2 = mp1 = mp2 = 0;
            envLow1 = envLow2 = envMid1 = envMid2 = envHigh1 = envHigh2 = envFull1 = envFull2 = 0;
            refLow = refMid = refHigh = recentRms = fluxAvg = 0;
            lockedLag = period = smoothConfidence = 0;
            lastOnset = lastData = double.NegativeInfinity;
            previousEnd = double.NaN;
            onsetStrength = 0;
            latest = default(AudioFeatures);
            Array.Clear(fluxBuffer, 0, fluxBuffer.Length);
            Array.Clear(seq, 0, seq.Length);
            Array.Clear(centered, 0, centered.Length);
            Array.Clear(acf, 0, acf.Length);
            Array.Clear(bgScratch, 0, bgScratch.Length);
        }

        public AudioFeatures Process(float[] samples, int channels, int sampleRate, double now)
        { return Process(samples, samples == null ? 0 : samples.Length, channels, sampleRate, now); }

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
                (!double.IsNaN(previousEnd) && (now < previousEnd - .1 || now - duration - previousEnd > 2.0)))
            {
                Reset();
                rate = sampleRate;
                channelCount = channels;
                windowFrames = Math.Max(1, sampleRate / 100);
                aLow = 1.0 - Math.Exp(-2.0 * Math.PI * 180.0 / sampleRate);
                aMid = 1.0 - Math.Exp(-2.0 * Math.PI * 2200.0 / sampleRate);
                aEnv = 1.0 - Math.Exp(-2.0 * Math.PI * 9.0 / sampleRate);
            }
            previousEnd = now;
            if (sampleCount == 0) return Advance(now);

            double squares = 0;
            float peak = 0;
            for (int frame = 0; frame < frameCount; frame++)
            {
                double frameSquares = 0, sum = 0;
                for (int channel = 0; channel < channels; channel++)
                {
                    float value = samples[frame * channels + channel];
                    if (float.IsNaN(value) || float.IsInfinity(value)) value = 0;
                    value = Math.Max(-1f, Math.Min(1f, value));
                    frameSquares += (double)value * value;
                    peak = Math.Max(peak, Math.Abs(value));
                    sum += value;
                }
                squares += frameSquares;
                double mono = sum / channels;
                lp1 += aLow * (mono - lp1);
                lp2 += aLow * (lp1 - lp2);
                mp1 += aMid * (mono - mp1);
                mp2 += aMid * (mp1 - mp2);
                double low = lp2, mid = mp2 - lp2, high = mono - mp2;
                double frameEnergy = frameSquares / channels;
                envLow1 += aEnv * (low * low - envLow1);
                envLow2 += aEnv * (envLow1 - envLow2);
                envMid1 += aEnv * (mid * mid - envMid1);
                envMid2 += aEnv * (envMid1 - envMid2);
                envHigh1 += aEnv * (high * high - envHigh1);
                envHigh2 += aEnv * (envHigh1 - envHigh2);
                envFull1 += aEnv * (frameEnergy - envFull1);
                envFull2 += aEnv * (envFull1 - envFull2);
                if (++framesInWindow >= windowFrames)
                {
                    double time = now - duration + (frame + 1) / (double)sampleRate;
                    AnalyzeWindow(Math.Sqrt(Math.Max(0, envLow2)), Math.Sqrt(Math.Max(0, envMid2)),
                        Math.Sqrt(Math.Max(0, envHigh2)), Math.Sqrt(Math.Max(0, envFull2)), time);
                    framesInWindow = 0;
                }
            }
            lastData = now;
            latest.Rms = (float)Math.Sqrt(squares / sampleCount);
            latest.Peak = peak;
            return Advance(now);
        }

        private void AnalyzeWindow(double eLow, double eMid, double eHigh, double rms, double time)
        {
            double eps = .0008 / sensitivity;
            double lLow = Math.Log(1.0 + eLow / eps);
            double lMid = Math.Log(1.0 + eMid / eps);
            double lHigh = Math.Log(1.0 + eHigh / eps);
            double dLow = Math.Min(.6, Math.Max(0.0, lLow - refLow));
            double dMid = Math.Min(.6, Math.Max(0.0, lMid - refMid));
            double dHigh = Math.Min(.6, Math.Max(0.0, lHigh - refHigh));
            double rawFlux = .50 * dLow + .35 * dMid + .15 * dHigh;
            refLow += (lLow - refLow) * .32;
            refMid += (lMid - refMid) * .32;
            refHigh += (lHigh - refHigh) * .32;
            recentRms += (rms - recentRms) * .05;
            double onset = Math.Min(.45, Math.Max(0.0, rawFlux - fluxAvg * .85 - .002));
            fluxAvg += (rawFlux - fluxAvg) * .05;

            fluxBuffer[bufferIndex] = onset;
            bufferIndex = (bufferIndex + 1) % BufferLength;
            if (bufferCount < BufferLength) bufferCount++;
            if (onset > .05 && rms > .0015 / sensitivity)
            {
                lastOnset = time;
                onsetStrength = (float)Clamp(onset * 2.0, 0.0, 1.0);
            }

            if (++windowsSinceEvaluation == 10)
            {
                windowsSinceEvaluation = 0;
                EvaluateRhythm();
            }
        }

        private void EvaluateRhythm()
        {
            int m = Math.Min(bufferCount, 480);
            if (m < 230 || recentRms < .0012 / sensitivity)
            {
                DecayRhythm();
                return;
            }

            double sum = 0, sumSq = 0;
            int start = (bufferIndex - m + BufferLength) % BufferLength;
            for (int i = 0; i < m; i++)
            {
                double value = fluxBuffer[(start + i) % BufferLength];
                seq[i] = value;
                sum += value;
                sumSq += value * value;
            }
            double rmsOnset = Math.Sqrt(sumSq / m);
            if (rmsOnset < .003)
            {
                DecayRhythm();
                return;
            }

            double mean = sum / m;
            for (int i = 0; i < m; i++) centered[i] = seq[i] - mean;
            int maxLag = Math.Min(210, m - 30);
            for (int lag = 20; lag <= maxLag; lag++)
            {
                double num = 0, d1 = 0, d2 = 0;
                for (int i = 0; i < m - lag; i++)
                {
                    double a = centered[i], b = centered[i + lag];
                    num += a * b;
                    d1 += a * a;
                    d2 += b * b;
                }
                double denom = Math.Sqrt(d1 * d2);
                acf[lag] = denom > 1e-9 ? num / denom : 0;
            }

            int lastCandidate = Math.Min(100, maxLag);
            int bgCount = lastCandidate - 32;
            // Insertion sort the small, preallocated background window.
            for (int i = 0; i < bgCount; i++)
            {
                double value = acf[33 + i];
                int j = i;
                while (j > 0 && bgScratch[j - 1] > value)
                {
                    bgScratch[j] = bgScratch[j - 1];
                    j--;
                }
                bgScratch[j] = value;
            }
            double bg = Math.Max(0.0, (bgScratch[(bgCount - 1) / 2] + bgScratch[bgCount / 2]) * .5);

            double bestScore = 0, bestRaw = 0;
            int bestLag = 0;
            for (int lag = 33; lag <= lastCandidate; lag++)
            {
                if (lag > 33 && lag < maxLag && (acf[lag] < acf[lag - 1] || acf[lag] < acf[lag + 1]))
                    continue;

                double p1 = SharpProminence(lag, lag, maxLag, bg);
                double p2 = 2 * lag <= maxLag ? SharpProminence(PeakNear(2 * lag, 1, maxLag), lag, maxLag, bg) : 0;
                double p3 = 3 * lag <= maxLag ? SharpProminence(PeakNear(3 * lag, 2, maxLag), lag, maxLag, bg) : p2;
                double raw = .55 * Math.Sqrt(p1 * p2) + .25 * p1 + .20 * Math.Min(p2, p3);
                double bpm = 6000.0 / lag;
                double logRatio = Math.Log(bpm / 118.0) / Math.Log(2.0);
                double prior = .88 + .12 * Math.Exp(-.5 * (logRatio / .55) * (logRatio / .55));
                double score = raw * prior;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRaw = raw;
                    bestLag = lag;
                }
            }

            if (bestRaw >= .26)
            {
                double ratio = lockedLag > 0 ? bestLag / lockedLag : 0;
                bool near = Math.Abs(ratio - 1.0) <= .05;
                bool same = near || Math.Abs(ratio - 2.0) <= .06 || Math.Abs(ratio - .5) <= .04;
                lockStreak = same ? Math.Min(20, lockStreak + 1) : 1;
                lockedLag = near ? lockedLag * .75 + bestLag * .25 : bestLag;
            }
            else lockStreak = Math.Max(0, lockStreak - 2);

            double lockFactor = Clamp((lockStreak - 2) / 6.0, 0.0, 1.0);
            double strength = Clamp((bestRaw - .24) / .28, 0.0, 1.0);
            double onsetGate = Clamp((rmsOnset - .003) / .006, 0.0, 1.0);
            double rmsGate = Clamp((recentRms * sensitivity - .0012) / .0020, 0.0, 1.0);
            double conf = strength * lockFactor * onsetGate * rmsGate;
            double alpha = conf >= smoothConfidence ? .35 : .20;
            smoothConfidence += (conf - smoothConfidence) * alpha;

            if (bestRaw >= .26 && lockStreak >= 3)
            {
                double repLag = lockedLag;
                if (repLag > 83)
                {
                    int halfIdx = (int)Math.Round(repLag * .5);
                    if (halfIdx >= 33 && halfIdx <= maxLag && acf[halfIdx] > .25) repLag *= .5;
                }
                period = repLag / 100.0;
            }
        }

        private void DecayRhythm()
        {
            lockStreak = Math.Max(0, lockStreak - 2);
            smoothConfidence *= .75;
        }

        private int PeakNear(int lag, int radius, int maxLag)
        {
            int best = Math.Max(20, lag - radius);
            int end = Math.Min(maxLag, lag + radius);
            for (int i = best + 1; i <= end; i++)
                if (acf[i] > acf[best]) best = i;
            return best;
        }

        private double SharpProminence(int idx, int stepLag, int maxLag, double bg)
        {
            int loD = Math.Max(4, Math.Min(7, stepLag / 5));
            int hiD = Math.Max(8, Math.Min(14, stepLag / 3));
            int leftStart = Math.Max(20, idx - hiD), leftEnd = Math.Max(20, idx - loD);
            int rightStart = Math.Min(maxLag, idx + loD), rightEnd = Math.Min(maxLag, idx + hiD);
            double sum = 0;
            for (int i = leftStart; i <= leftEnd; i++) sum += acf[i];
            for (int i = rightStart; i <= rightEnd; i++) sum += acf[i];
            double localTrough = sum / (leftEnd - leftStart + rightEnd - rightStart + 2);
            return Math.Max(0.0, acf[idx] - Math.Max(bg, localTrough));
        }

        public AudioFeatures Advance(double now)
        {
            double noData = Math.Max(0.0, now - lastData - .1);
            float energyDecay = (float)Math.Exp(-noData * 14.0);
            var result = latest;
            result.Rms *= energyDecay;
            result.Peak *= energyDecay;
            result.Onset = onsetStrength * (float)Math.Exp(-Math.Max(0.0, now - lastOnset) / .075);
            double dataGap = Math.Max(0.0, now - lastData - .3);
            result.BeatConfidence = (float)(smoothConfidence * Math.Exp(-dataGap * 3.0));
            result.TempoBpm = result.BeatConfidence >= .1f && period > 0 ? (float)(60.0 / period) : 0f;
            result.Timestamp = now;
            return result;
        }

        private static double Clamp(double value, double min, double max)
        { return Math.Max(min, Math.Min(max, value)); }
    }
}
