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
            if(fresh && audio.Rms>.0018f)lastEnergy=now;
            bool audible=now-lastEnergy<1.5;
            if(fresh && audible && audio.BeatConfidence>=.45f && audio.TempoBpm>0)
            {
                if(firstBeat<0)firstBeat=now;
                if(now-firstBeat>=.9){Active=true;lastGood=now;}
            }
            else firstBeat=-1;
            if(fresh && audible && audio.BeatConfidence>=(Active ? .16f : .24f))lastGood=now;
            if(now-lastEnergy>=2.5 || now-lastGood>=10.0)Active=false;
            return Active;
        }
    }
}
