using System;
using System.Collections.Generic;
using System.IO;
using SilentDeskPet.Avatar;
using SilentDeskPet.Core;
using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed partial class PetActor
    {
        internal string TransitionId => transitionId;
        QMotionPlayer qTransitions;
        string transitionId, nextTransition;
        float transitionTime, transitionLength, blendTime, blendDuration, introLandingUntil;
        ActionDefinition supportBeforePreview;
        bool attached, taskbar, rhythmActive, keepIntroLandingPosition;
        Transform[] neutralBones;
        Vector3[] neutralPositions;
        Quaternion[] neutralRotations;
        void CaptureStandingPose()
        {
            if(qMotion!=null) neutralBones=qMotion.BodyBones;
            else
            {
                var mapped=new List<Transform>();
                for(int i=0;i<(int)HumanBodyBones.LastBone;i++)
                {
                    var bone=animator.GetBoneTransform((HumanBodyBones)i);
                    if(bone!=null)mapped.Add(bone);
                }
                neutralBones=mapped.ToArray();
            }
            if(qTransitions!=null)
                qTransitions.Apply("transition.sit-stand",qTransitions.Duration("transition.sit-stand"));
            neutralPositions=new Vector3[neutralBones.Length];
            neutralRotations=new Quaternion[neutralBones.Length];
            for(int i=0;i<neutralBones.Length;i++)
            {
                neutralPositions[i]=neutralBones[i].localPosition;
                neutralRotations[i]=neutralBones[i].localRotation;
            }
        }
        void ApplyStandingPose()
        {
            for(int i=0;i<neutralBones.Length;i++)
            {
                neutralBones[i].localPosition=neutralPositions[i];
                neutralBones[i].localRotation=neutralRotations[i];
            }
        }
        void StandStill()
        {
            if(action==null && CurrentMotion=="Neutral")return;
            BeginTransition(null,"Neutral");
            action=null;CurrentMotion="Neutral";actionAge=0;until=-1;
            NeedsWalkDestination=false;locomotionTarget=0;
        }
        Vector3 previousBodyOffset;
        public Vector3 TravelDelta { get; private set; }
        public Vector3 ConsumeTravel(){var result=TravelDelta;TravelDelta=Vector3.zero;return result;}
        bool canInterruptWalk = true;
        readonly List<ActionDefinition> eligible = new List<ActionDefinition>();
        WalkDistances steps;
        Supports contactsByClip;
        bool WalkAllowed => settings==null || settings.MovementEnabled;
        public bool Walking => !preview && (CurrentMotion=="WalkLeft" || CurrentMotion=="WalkRight");
        public bool HasWalkingInterrupt => !Enabled(action) || !WalkAllowed || rhythmActive;
        public bool FaceWalkingDirection(bool left)
        {
            if(!WalkAllowed)return false;
            var next=ActionCatalog.Find(left?"action.026":"action.027");
            if(!Enabled(next))return false;
            if(next!=action)Play(next,left?"WalkLeft":"WalkRight");
            return true;
        }
        public bool CanInterruptWalking { set { canInterruptWalk=value; } }
        public bool RhythmActive { set { rhythmActive=value; } }
        public bool HoldsSupport => attached;
        public bool HasEnabledDance
        {
            get
            {
                foreach(var entry in ActionCatalog.All)
                    if(entry.Trigger=="dance" && Enabled(entry))return true;
                return false;
            }
        }
        public bool NeedsWalkDestination { get; private set; }
        public void WalkStarted() { NeedsWalkDestination=false; }
        public void WalkFinished() { if(Walking) SelectCompanionAction(false); }
        public void SetSupport(bool value,bool isTaskbar=false)
        {
            if(value && rhythmActive && HasEnabledDance)value=false;
            bool alreadyMatches=value==attached && (!value || taskbar==isTaskbar);
            bool stuckSitting=!value && CatalogPlayback && !held && action!=null && Posture(action)=="sit";
            if(alreadyMatches && !stuckSitting)return;
            attached=value;taskbar=isTaskbar;
            if(!value)
            {
                supportBeforePreview=null;
                if(preview && action!=null && Posture(action)=="sit")preview=false;
            }
            if(CatalogPlayback && !preview && !held) SelectCompanionAction(false);
        }
        static bool IsSupportAction(ActionDefinition entry,bool atTaskbar) =>
            entry.Trigger=="lie" || entry.Trigger=="sit";
        public bool CanUseSurface(bool atTaskbar)
        {
            foreach(var entry in ActionCatalog.All)
                if(IsSupportAction(entry,atTaskbar) && Enabled(entry)) return true;
            return false;
        }
        ActionDefinition PickEligible(Func<ActionDefinition,bool> predicate)
        {
            eligible.Clear();
            foreach(var entry in ActionCatalog.All) if(Enabled(entry) && predicate(entry)) eligible.Add(entry);
            return eligible.Count>0 ? eligible[random.Next(eligible.Count)] : null;
        }
        ActionDefinition PickDance() =>
            PickEligible(a=>a.Trigger=="dance" && a!=action) ?? PickEligible(a=>a.Trigger=="dance");
        void FinishIntroduction()
        {
            if(rhythmActive && HasEnabledDance){SelectCompanionAction(false);return;}
            // Finish the greeting where it landed before resuming wandering or lateral gestures.
            var idle=PickEligible(a=>a.Trigger=="idle");
            if(idle==null){StandStill();introLandingUntil=localTime+1;return;}
            NeedsWalkDestination=false;
            Play(idle,"Idle");
            keepIntroLandingPosition=true;
        }
        void SelectCompanionAction(bool allowWalk=true)
        {
            ActionDefinition pick=null;
            string semantic="Idle";
            if(held)
            {
                pick=Enabled(ActionCatalog.Find("action.021")) ? ActionCatalog.Find("action.021") : null;
                semantic="Drag";
            }
            else if(rhythmActive && HasEnabledDance)
            {
                if(attached)
                {
                    attached=false;
                    supportBeforePreview=null;
                }
                pick=PickDance();semantic="Dance";
            }
            else if(attached)
            {
                pick=PickEligible(a=>IsSupportAction(a,taskbar));
                if(pick!=null) semantic=SupportedMotion(pick);
                else
                {
                    attached=false;
                    supportBeforePreview=null;
                    allowWalk=false;
                }
            }
            if(pick==null && !held)
            {
                bool canWalk=allowWalk && WalkAllowed;
                pick=PickEligible(a=>a.Trigger=="idle" || a.Trigger=="edge" || canWalk && a.Trigger=="walk");
                if(pick==null && !allowWalk && WalkAllowed)pick=PickEligible(a=>a.Trigger=="walk");
                if(pick?.Trigger=="walk") semantic=pick.SourceId==26?"WalkLeft":"WalkRight";
            }
            if(Walking && !canInterruptWalk && !held && !preview && !attached)return;
            if(pick==null){StandStill();return;}
            NeedsWalkDestination=semantic=="WalkLeft" || semantic=="WalkRight";
            Play(pick,semantic);
        }
        void UpdateCompanionPriority()
        {
            if(held)return;
            if(rhythmActive && HasEnabledDance)
            {
                introLandingUntil=0;
                if(attached)
                {
                    attached=false;
                    supportBeforePreview=null;
                }
                if(CurrentMotion!="Dance" || action==null || !Enabled(action))
                {
                    var dance=PickDance();
                    if(dance!=null)
                    {
                        NeedsWalkDestination=false;
                        Play(dance,"Dance");
                        return;
                    }
                }
                return;
            }
            if(Walking && !WalkAllowed)
            {
                NeedsWalkDestination=false;
                SelectCompanionAction(false);
                return;
            }
            if(attached || CurrentMotion=="Intro" || CurrentMotion=="Reaction" || Walking && !canInterruptWalk)return;
            if(introLandingUntil>0)
            {
                if(localTime<introLandingUntil)return;
                introLandingUntil=0;
                SelectCompanionAction();return;
            }
            if(action!=null && !Enabled(action)){SelectCompanionAction();return;}
            if(CurrentMotion=="Dance")
            {
                if(!rhythmActive)SelectCompanionAction();
                return;
            }
        }
        public bool TriggerExternalReaction(string kind,string detail=null)
        {
            if(!CatalogPlayback || held || preview || IsRetiring || (rhythmActive && HasEnabledDance) || string.IsNullOrWhiteSpace(kind))return false;
            kind=kind.Trim().ToLowerInvariant();
            detail=(detail??"").Trim().ToLowerInvariant();
            if(attached)
            {
                if(kind!="run_start" && kind!="combat_victory" && kind!="boss_victory" && kind!="run_victory")return false;
                var next=ActionCatalog.Find(action?.Id=="action.029" ? "action.030" : "action.029");
                if(Enabled(next))Play(next,SupportedMotion(next));
                return true;
            }
            ActionDefinition pick;
            float duration;
            switch(kind)
            {
                case "run_start":
                    pick=detail=="silent" ? ActionCatalog.Find("action.001") : null;
                    if(Enabled(pick))duration=pick.Duration;
                    else {pick=PickEligible(a=>a.Trigger=="idle");duration=6f;}
                    break;
                case "combat_start":
                    if(detail=="boss" || detail=="elite")
                    {
                        pick=ActionCatalog.Find("action.039");
                        if(!Enabled(pick))pick=PickEligible(a=>a.Trigger=="idle");
                        duration=5.5f;
                    }
                    else
                    {
                        if(CurrentMotion=="Reaction" || CurrentMotion=="Intro" || CurrentMotion=="Dance")return false;
                        pick=PickEligible(a=>a.Trigger=="idle");duration=4.5f;
                    }
                    break;
                case "combat_victory":
                    pick=PickEligible(a=>a.Trigger=="dance")??PickEligible(a=>a.Trigger=="idle");
                    duration=detail=="boss" ? 8.5f : 4.5f;
                    break;
                case "boss_victory":case "run_victory":
                    pick=PickEligible(a=>a.Trigger=="dance");
                    if(pick==null)
                    {
                        pick=ActionCatalog.Find("action.001");
                        if(!Enabled(pick))pick=PickEligible(a=>a.Trigger=="idle");
                    }
                    duration=9.5f;
                    break;
                case "player_damaged":
                    pick=PickEligible(a=>a.Trigger=="edge" && (a.Id=="action.037" || a.Id=="action.038"))??PickEligible(a=>a.Trigger=="idle");
                    duration=3.2f;
                    break;
                default:return false;
            }
            if(pick==null)return false;
            NeedsWalkDestination=false;
            Play(pick,"Reaction");
            until=Mathf.Min(pick.Duration,duration);
            return true;
        }
        static string SupportedMotion(ActionDefinition entry) =>
            entry.SourceId==36?"Sleep":entry.Trigger=="lie"?"Lie":"Sit";
        static string Posture(ActionDefinition entry)
        {
            if(entry==null)return "stand";
            if(entry.SourceId==36)return "sleep";
            return entry.Trigger=="lie" ? "lie" : entry.Trigger=="sit" ? "sit" : "stand";
        }
        void BeginTransition(ActionDefinition target,string semantic)
        {
            keepIntroLandingPosition=false;
            introLandingUntil=0;
            if(qMotion==null)return;
            // Capture exactly what was shown, even when interrupted in the middle of another blend.
            previousBodyOffset=TravelDelta=Vector3.zero;
            qMotion.CapturePose();blendTime=0;blendDuration=.26f;
            string from=Posture(action),to=Posture(target);
            transitionId=nextTransition=null;transitionTime=0;
            if(semantic=="Drag" || target?.Trigger=="drag" || from==to || qTransitions==null)return;
            bool viaSeat=from!="sit" && to!="sit";
            string first="transition."+from+"-"+(viaSeat?"sit":to);
            if(qTransitions.Duration(first)<=0)return;
            transitionId=first;transitionLength=qTransitions.Duration(first);
            if(viaSeat)nextTransition="transition.sit-"+to;
            blendDuration=Mathf.Min(.24f,transitionLength*.3f);
        }
        void ApplyCompanionPose(float dt)
        {
            if(transitionId!=null)
            {
                transitionTime+=dt;
                if(transitionTime>=transitionLength)
                {
                    blendTime=0;blendDuration=.22f;
                    transitionId=nextTransition;nextTransition=null;transitionTime=0;
                    if(transitionId!=null)transitionLength=qTransitions.Duration(transitionId);
                    actionAge=0;
                }
            }
            AppliedQAction=transitionId??action?.Id;
            if(AppliedQAction==null)ApplyStandingPose();
            else
            {
                bool found=transitionId!=null ? qTransitions.Apply(transitionId,transitionTime) : qMotion.Apply(action.Id,actionAge);
                if(!found)throw new InvalidDataException("Missing Q track "+AppliedQAction);
            }
            TravelDelta=Vector3.zero;
            if(action!=null && CatalogPlayback && (!attached || preview) && !held && transitionId==null &&
                (action.Trigger=="dance" || action.Trigger=="intro" || action.Trigger=="idle" || action.Trigger=="edge"))
            {
                // Move the desktop foot horizontally by the animated travel once. Leave torso lift
                // and small weight shifts on the rig without shifting vertical screen height.
                var planar=qMotion.PlanarOffset;
                bool isIntro=action.Trigger=="intro";
                var offset=isIntro
                    ? (actionAge<=2.55f?planar:previousBodyOffset)
                    : Vector3.MoveTowards(planar,Vector3.zero,.035f);
                var pelvis=qMotion.RootBone;
                if((!preview || isIntro) && !keepIntroLandingPosition)TravelDelta=pelvis.parent.TransformVector(offset-previousBodyOffset);
                pelvis.localPosition-=offset;
                previousBodyOffset=offset;
            }
            ApplyFacingPose(AppliedQAction);
            blendTime+=dt;
            if(blendDuration>0)qMotion.BlendFromCapture(Mathf.Clamp01(blendTime/blendDuration));
        }
        [Serializable] sealed class Step {public float time,distanceMeters;}
        [Serializable] sealed class Walk {public string id;public float duration,strideMeters;public Step[] samples;}
        [Serializable] sealed class WalkDistances {public string modelSha256;public Walk[] actions;}
        [Serializable] sealed class Contact {public string bone,anchor;public float start,end,fadeIn,fadeOut;public Vector3 localOffsetMeters;}
        [Serializable] sealed class Supported {public string id;public Contact[] supports;}
        [Serializable] sealed class Supports {public string modelSha256;public Supported[] actions;}
        void LoadSupport(string directory,string hash)
        {
            steps=JsonUtility.FromJson<WalkDistances>(File.ReadAllText(Path.Combine(directory,"locomotion.json")));
            contactsByClip=JsonUtility.FromJson<Supports>(File.ReadAllText(Path.Combine(directory,"support.json")));
            if(!string.Equals(steps.modelSha256,hash,StringComparison.OrdinalIgnoreCase) ||
               !string.Equals(contactsByClip.modelSha256,hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Support data does not match the character");
        }
        public float WalkPixels(float dt, float heightPixels)
        {
            float step = Mathf.Clamp(dt, 0f, .1f);
            if (step <= 0f) return 0f;
            if (steps != null)
                foreach (var track in steps.actions)
                    if (track.id == action.Id && track.duration > 0f)
                        return Mathf.Max(0f, step * track.strideMeters / track.duration) * heightPixels / originalHeight;
            return step * heightPixels * .27f;
        }
        public Vector3 ContactPoint(Transform pelvis)
        {
            string id=transitionId;
            if(id==null)id=Posture(action)=="sit" ? "transition.stand-sit" : null;
            if(contactsByClip!=null)foreach(var track in contactsByClip.actions)if(track.id==id)
            {
                float phase=transitionId!=null ? transitionTime/transitionLength : 1f;
                Vector3 point=Vector3.zero;float total=0;
                foreach(var c in track.supports)
                {
                    if(phase<c.start || phase>c.end)continue;
                    var bone=qMotion.Bone(c.bone);
                    if(bone==null)continue;
                    float w=Mathf.Min(c.fadeIn>0?Mathf.Clamp01((phase-c.start)/c.fadeIn):1,
                        c.fadeOut>0?Mathf.Clamp01((c.end-phase)/c.fadeOut):1);
                    point+=bone.TransformPoint(c.localOffsetMeters)*w;total+=w;
                }
                if(total>.0001f)return point/total;
            }
            return pelvis.position;
        }
    }
}
