using System;
using SilentDeskPet.Core;

namespace SilentDeskPet.Audio
{
    internal sealed class DanceGate
    {
        double firstBeat=-1,lastEnergy=-100,lastGood=-100,lastTime=-1;
        public bool Active { get; private set; }
        public void Reset(){Active=false;firstBeat=-1;lastEnergy=lastGood=-100;lastTime=-1;}
        public bool Update(double now,AudioFeatures audio,bool available)
        {
            if(!available || now<lastTime || lastTime>=0 && now-lastTime>2.5)Reset();
            lastTime=now;
            if(!available)return false;
            bool fresh=now>=audio.Timestamp && now-audio.Timestamp<.6;
            if(fresh && audio.Rms>.008f)lastEnergy=now;
            double beat=audio.TempoBpm>0 ? Math.Max(.26,Math.Min(1.2,60/audio.TempoBpm)) : .6;
            bool audible=now-lastEnergy<Math.Max(.35,1.35*beat);
            if(fresh && audible && audio.BeatConfidence>=.58f && audio.TempoBpm>0)
            {
                if(firstBeat<0)firstBeat=now;
                if(now-firstBeat>=2*beat)Active=true;
            }
            else firstBeat=-1;
            if(fresh && audio.BeatConfidence>=.3f && audible)lastGood=now;
            if(now-lastGood>=2 || now-lastEnergy>=2)Active=false;
            return Active;
        }
    }
}
