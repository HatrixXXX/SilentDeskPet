using System;

namespace SilentDeskPet.Avatar
{
    internal sealed class ExpressionRhythm
    {
        readonly System.Random random;
        double blinkDuration;

        double nextBlink, blinkStart = -1, moodStart = -1;
        bool nativeClosing, showedClosure;
        internal float AutoBlink, AutoMood;
        internal int MoodIndex = -1;

        internal ExpressionRhythm(int seed, double now)
        {
            random = new System.Random(seed);
            nextBlink = now + Range(1.0, 2.2);
        }

        double Range(double low, double high) => low + (high-low) * random.NextDouble();

        static float Smooth(double x)
        {
            x = Math.Max(0, Math.Min(1, x));
            return (float)(x*x*(3-2*x));
        }

        internal void Step(double now, float lidInput, bool manualLids, bool otherMood, bool allowRelaxed=true, bool allowSurprised=true, bool allowAutoMood=true)
        {
            AutoBlink = 0;
            bool lidBusy = manualLids || lidInput > .025f;
            if (lidBusy)
            {
                blinkStart = -1;
            }
            else
            {
                if (nativeClosing) nextBlink = now + Range(1.0, 2.2);
                if (now >= nextBlink)
                {
                    blinkStart = now;
                    blinkDuration = Range(.11, .15);
                    showedClosure = false;
                    nextBlink = now + Range(1.0, 2.2);
                }
                if (blinkStart >= 0)
                {
                    double t = now-blinkStart;
                    if (t < blinkDuration * .35) AutoBlink = Smooth(t / (blinkDuration * .35));
                    // A capped or briefly slow player can skip the entire closed interval between frames.
                    else if (t < blinkDuration * .63 || (!showedClosure && t < blinkDuration)) AutoBlink = 1;
                    else if (t < blinkDuration) AutoBlink = Smooth((blinkDuration-t)/(blinkDuration*.37));
                    else blinkStart = -1;
                    if (AutoBlink >= .95f) showedClosure = true;
                }
            }
            nativeClosing = lidBusy;

            AutoMood = 0;
            MoodIndex = -1;
            moodStart = -1;
            return;
        }
    }
}
