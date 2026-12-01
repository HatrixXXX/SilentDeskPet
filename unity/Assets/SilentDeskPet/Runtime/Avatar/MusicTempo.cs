using System;

namespace SilentDeskPet.Avatar
{
    // A small multiplier on the selected clip's native rate. No pose offsets.
    internal sealed class MusicTempo
    {
        float value=1;
        internal float Step(float dt,float bpm,float confidence,bool signalAvailable,bool dancing,bool preview)
        {
            if(preview){value=1;return 1;}
            bool reliable=dancing&&signalAvailable&&confidence>=.58f&&bpm>0&&!float.IsNaN(bpm)&&!float.IsInfinity(bpm);
            float target=reliable?Math.Max(.85f,Math.Min(1.15f,bpm/120f)):1;
            float blend=(float)(1-Math.Exp(-Math.Max(0,Math.Min(.1f,dt))*(reliable?2.8:1.5)));
            value=Math.Max(.85f,Math.Min(1.15f,value+(target-value)*blend));
            return dancing?value:1;
        }
    }
}
