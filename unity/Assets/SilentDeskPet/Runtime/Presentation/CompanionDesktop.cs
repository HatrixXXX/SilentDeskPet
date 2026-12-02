using System;
using System.Collections.Generic;
using System.Linq;
using SilentDeskPet.Audio;
using SilentDeskPet.Core;
using SilentDeskPet.Platform;
using UnityEngine;
using DisplayInfo=SilentDeskPet.Core.DisplayInfo;

namespace SilentDeskPet.Presentation
{
    public sealed partial class DesktopApp
    {
        readonly DanceGate danceGate=new DanceGate();
        readonly DisplayInfo[] singleDisplay=new DisplayInfo[1];
        int audioSession=-1;

        IReadOnlyList<DisplayInfo> SingleDisplay(DisplayInfo owner)
        {
            if(owner==null)return Displays;
            singleDisplay[0]=owner;
            return singleDisplay;
        }
        DisplayInfo OwnerOf(Pet pet) => Displays.FirstOrDefault(d=>d.Id==pet.HomeDisplay) ??
            DesktopPlacement.Owner(pet.Navigator.Position,pet.Width,pet.Height,Displays,pet.HomeDisplay);
        static bool FullyInside(DesktopPoint foot,double width,double height,DesktopRect r) =>
            foot.X-width*.5>=r.X-.5 && foot.X+width*.5<=r.X+r.Width+.5 &&
            foot.Y-height>=r.Y-.5 && foot.Y<=r.Y+r.Height+.5;
        static void WalkRangeX(DisplayInfo owner,float width,float height,out double minX,out double maxX)
        {
            double rawMin=owner.WorkArea.X+width*.5;
            double rawMax=owner.WorkArea.X+owner.WorkArea.Width-width*.5;
            if(rawMin>=rawMax)
            {
                minX=maxX=owner.WorkArea.X+owner.WorkArea.Width*.5;
                return;
            }
            double usable=rawMax-rawMin;
            double margin=Math.Min(Math.Max(48.0*(owner.Dpi/96.0),height*.55),usable*.35);
            minX=rawMin+margin;
            maxX=rawMax-margin;
        }
        void Park(Pet pet,bool allowSwitchDisplay=false)
        {
            var foot=pet.Navigator.Position;
            var owner=allowSwitchDisplay ? DesktopPlacement.Owner(foot,pet.Width,pet.Height,Displays,pet.HomeDisplay) : OwnerOf(pet);
            if(owner==null)return;
            pet.HomeDisplay=owner.Id;
            float h=Mathf.RoundToInt(Config.SizeDip*(owner.Dpi/96f));
            float w=h*pet.WidthRatio;
            var point=DesktopPlacement.Park(foot,w,h,owner.WorkArea);
            pet.Navigator.Place(point,w,h,SingleDisplay(owner));
            pet.Actor.Position=pet.Navigator.Position;
            pet.Actor.CanInterruptWalking=true;
        }
        void TickCompanion(Pet pet,float dt,bool suspended,bool dance)
        {
            var actor=pet.Actor;
            actor.RhythmActive=dance;
            if(suspended)return;
            var owner=OwnerOf(pet);
            if(owner==null)return;
            pet.HomeDisplay=owner.Id;
            var ownerOnly=SingleDisplay(owner);
            var foot=pet.Navigator.Position;
            var containing=FullyInside(foot,pet.Width,pet.Height,owner.Bounds)?owner:null;
            actor.CanInterruptWalking=containing!=null;
            if(actor.IsHeld || actor.IsPreviewing)return;
            if(TryStartPendingPreview(pet,containing))return;
            if(dance && actor.HasEnabledDance)
            {
                if(pet.SurfaceId!=null || actor.HoldsSupport)
                {
                    pet.SurfaceId=null;
                    pet.ArrivalMotion=null;
                    Park(pet);
                    actor.SetSupport(false);
                    dirty=true;
                }
                if(actor.Walking || pet.Navigator.Moving)
                {
                    pet.Navigator.Stop();
                    Park(pet);
                    pet.WasWalking=pet.SettlingSeam=false;
                }
                return;
            }
            if(!Config.MovementEnabled && (actor.Walking || pet.Navigator.Moving))
            {
                pet.Navigator.Stop();
                Park(pet);
                pet.WasWalking=pet.SettlingSeam=false;
                return;
            }
            if(!actor.Walking)
            {
                if(pet.WasWalking || pet.Navigator.Moving)Park(pet);
                pet.WasWalking=pet.SettlingSeam=false;
                return;
            }
            pet.WasWalking=true;
            if(actor.NeedsWalkDestination)
            {
                actor.WalkStarted();
                int sign=actor.CurrentMotion=="WalkLeft"?-1:1;
                WalkRangeX(owner,pet.Width,pet.Height,out double safeMinX,out double safeMaxX);
                double room=sign<0?foot.X-safeMinX:safeMaxX-foot.X;
                double oppositeRoom=sign<0?safeMaxX-foot.X:foot.X-safeMinX;
                double minStep=Math.Max(24.0,pet.Height*.35);
                if(room<minStep)
                {
                    if(oppositeRoom>=minStep && actor.FaceWalkingDirection(sign>0))
                    { sign=-sign;room=oppositeRoom; }
                    else
                    {
                        Park(pet);pet.WasWalking=pet.SettlingSeam=false;actor.WalkFinished();return;
                    }
                }
                double reach=Math.Min(room,Math.Max(minStep,pet.Height*(.8+random.NextDouble()*1.8)));
                double targetX=Math.Max(safeMinX,Math.Min(safeMaxX,foot.X+sign*reach));
                if(Math.Abs(targetX-foot.X)<12.0)
                {
                    Park(pet);pet.WasWalking=pet.SettlingSeam=false;actor.WalkFinished();return;
                }
                var goal=DesktopPlacement.Park(new DesktopPoint(targetX,foot.Y),pet.Width,pet.Height,owner.WorkArea);
                pet.Navigator.SetDestination(goal,pet.Width,pet.Height,ownerOnly);
            }
            if(containing==null && pet.PendingPreview==null && actor.HasWalkingInterrupt && !pet.SettlingSeam)
            {
                // Return to the owning screen before accepting an ordinary interruption.
                var stop=DesktopPlacement.Park(foot,pet.Width,pet.Height,owner.WorkArea);
                actor.FaceWalkingDirection(stop.X<foot.X);
                pet.Navigator.SetDestination(stop,pet.Width,pet.Height,ownerOnly);
                pet.SettlingSeam=true;
            }
            if(actor.TransitionId!=null)return;
            if(pet.Navigator.Moving)
            {
                var distance=actor.WalkPixels(dt,pet.Height);
                pet.Navigator.Tick(dt,dt>0?distance/dt:0,pet.Width,pet.Height,ownerOnly);
            }
            if(pet.PendingPreview!=null)
            {
                var arrived=FullyInside(pet.Navigator.Position,pet.Width,pet.Height,owner.Bounds)?owner:null;
                if(TryStartPendingPreview(pet,arrived))return;
            }
            if(!pet.Navigator.Moving){Park(pet);pet.WasWalking=pet.SettlingSeam=false;actor.WalkFinished();}
        }
        static double SupportEdge(DesktopSurface surface,DisplayInfo owner)
        {
            var r=surface.Bounds;
            return surface.IsTaskbar && owner!=null && r.Y<owner.Bounds.Y+owner.Bounds.Height*.5 ? r.Y+r.Height:r.Y;
        }
        static bool Overlaps(DesktopRect a,DesktopRect b) =>
            a.X<b.X+b.Width && a.X+a.Width>b.X && a.Y<b.Y+b.Height && a.Y+a.Height>b.Y;
        bool CanRemainAttached(Pet pet,DesktopSurface surface)
        {
            if(surface==null || surface.OccluderOnly)return false;
            double x=surface.Bounds.X+pet.SurfaceOffsetX;
            double half=pet.Width*.5;
            bool Fits(DisplayInfo d)
            {
                if(d==null || !Overlaps(surface.Bounds,d.Bounds))return false;
                double supportEdge=SupportEdge(surface,d);
                return x-half>=Math.Max(d.Bounds.X,surface.Bounds.X)-.5 &&
                    x+half<=Math.Min(d.Bounds.X+d.Bounds.Width,surface.Bounds.X+surface.Bounds.Width)+.5 &&
                    supportEdge>=d.Bounds.Y && supportEdge<=d.Bounds.Y+d.Bounds.Height;
            }
            var owner=Displays.FirstOrDefault(d=>d.Id==pet.HomeDisplay);
            if(!Fits(owner))
            {
                owner=null;
                foreach(var d in Displays)
                    if(Fits(d)){owner=d;pet.HomeDisplay=d.Id;break;}
                if(owner==null)return false;
            }
            double edge=SupportEdge(surface,owner);
            double left=Math.Max(owner.Bounds.X,surface.Bounds.X);
            double right=Math.Min(owner.Bounds.X+owner.Bounds.Width,surface.Bounds.X+surface.Bounds.Width);
            if(!surface.IsTaskbar)
            {
                int idx=-1;
                for(int i=0;i<host.Surfaces.Count;i++)
                    if(host.Surfaces[i].Id==surface.Id){idx=i;break;}
                if(idx>0)
                {
                    var cached=host.Surfaces[idx].Bounds;
                    var bounds=surface.Bounds;
                    if(Math.Abs(cached.X-bounds.X)<=2.0 && Math.Abs(cached.Y-bounds.Y)<=2.0 &&
                        Math.Abs(cached.Width-bounds.Width)<=2.0 && Math.Abs(cached.Height-bounds.Height)<=2.0 &&
                        !DesktopGeometry.VisibleSupport(host.Surfaces,idx,left,right,edge+1,pet.Width,
                            Math.Max(left+half,Math.Min(right-half,x)),out _))return false;
                }
            }
            return true;
        }
        static bool HasFullscreenBlocker(IReadOnlyList<DesktopSurface> windows,int index,DesktopRect bounds)
        {
            for(int k=0;k<index;k++)
            {
                var window=windows[k];
                if(window.OccluderOnly || window.IsTaskbar)continue;
                var b=window.Bounds;
                double width=Math.Min(b.X+b.Width,bounds.X+bounds.Width)-Math.Max(b.X,bounds.X);
                double height=Math.Min(b.Y+b.Height,bounds.Y+bounds.Height)-Math.Max(b.Y,bounds.Y);
                if(width>=bounds.Width*.95 && height>=bounds.Height*.95)return true;
            }
            return false;
        }
        void DropCompanion(Pet pet,DesktopPoint pointer)
        {
            host.RefreshSurfaces();
            var foot=pet.Navigator.Position;
            var owner=DesktopGeometry.FindDisplay(pointer,Displays) ??
                DesktopPlacement.Owner(foot,pet.Width,pet.Height,Displays,pet.HomeDisplay);
            if(owner!=null)
            {
                pet.HomeDisplay=owner.Id;
                float h=Mathf.RoundToInt(Config.SizeDip*(owner.Dpi/96f));
                pet.Height=h;
            }
            var windows=host.Surfaces;
            double threshold=24*(owner?.Dpi??96)/96.0;
            double taskbarThreshold=48*(owner?.Dpi??96)/96.0,best=taskbarThreshold;
            DesktopSurface winner=null;double offset=0;
            if(!(danceGate.Active && pet.Actor.HasEnabledDance))
            {
                for(int i=0;owner!=null && i<windows.Count;i++)
                {
                    var surface=windows[i];var b=surface.Bounds;
                    if(surface.OccluderOnly || surface.IsTaskbar && b.Width<=b.Height || !Overlaps(b,owner.Bounds))continue;
                    if(!pet.Actor.CanUseSurface(surface.IsTaskbar))continue;
                    double snap=surface.IsTaskbar?taskbarThreshold:threshold;
                    double edge=SupportEdge(surface,owner);
                    double left=Math.Max(b.X,owner.Bounds.X), right=Math.Min(b.X+b.Width,owner.Bounds.X+owner.Bounds.Width);
                    if(right-left<pet.Width || foot.X<left-snap || foot.X>right+snap ||
                        edge<owner.Bounds.Y || edge>owner.Bounds.Y+owner.Bounds.Height)continue;
                    double x;
                    if(!DesktopGeometry.VisibleSupport(windows,i,left,right,edge+(edge==b.Y?1:-1),pet.Width,foot.X,out x))
                    {
                        if(!surface.IsTaskbar || HasFullscreenBlocker(windows,i,owner.Bounds))continue;
                        x=Math.Max(left+pet.Width/2,Math.Min(right-pet.Width/2,foot.X));
                    }
                    if(Math.Abs(x-foot.X)>snap+pet.Width/2)continue;
                    bool bottomTaskbar=surface.IsTaskbar && edge>=owner.Bounds.Y+owner.Bounds.Height*.5;
                    bool topTaskbar=surface.IsTaskbar && !bottomTaskbar;
                    double distance=((bottomTaskbar && (foot.Y>=edge || pointer.Y>=edge)) ||
                        (topTaskbar && (foot.Y<=edge || pointer.Y<=edge)))?0:Math.Min(Math.Abs(foot.Y-edge),Math.Abs(pointer.Y-edge));
                    if(distance>snap || distance>best)continue;
                    if(winner!=null && distance>=best)continue;
                    winner=surface;best=distance;offset=x-b.X;
                }
            }
            if(winner!=null)
            {
                pet.HomeDisplay=owner.Id;pet.SurfaceId=winner.Id;pet.SurfaceOffsetX=offset;
                pet.Actor.SetSupport(true,winner.IsTaskbar);
            }
            else Park(pet,allowSwitchDisplay:false);
            pet.Actor.SetHeld(false);
        }
        void ApplyBodyTravel(Pet pet)
        {
            var delta=pet.Actor.ConsumeTravel();
            bool isIntro=pet.Actor.AppliedQAction=="action.001";
            if(!Config.MovementEnabled || delta.sqrMagnitude<1e-12f || pet.SurfaceId!=null || (pet.Actor.IsPreviewing && !isIntro))return;
            var owner=OwnerOf(pet);if(owner==null)return;
            double pixels=100.0*Virtual.Height/Screen.height;
            double dx=delta.x*pixels;
            if(Math.Abs(dx)<1e-6)return;
            var foot=pet.Navigator.Position;
            var next=DesktopPlacement.Park(new DesktopPoint(foot.X+dx,foot.Y),
                pet.Width,pet.Height,owner.WorkArea);
            pet.Navigator.Place(next,pet.Width,pet.Height,SingleDisplay(owner));
            pet.Actor.Position=pet.Navigator.Position;
            SetActorPosition(pet);
            dirty=true;
        }
        void KeepVisibleOnOwner(Pet pet)
        {
            var owner=OwnerOf(pet);
            if(owner==null || pet.Actor.IsHeld)return;
            var area=pet.SurfaceId==null ? owner.WorkArea : owner.Bounds;
            var a=PointToGui(new DesktopPoint(area.X,area.Y));
            var b=PointToGui(new DesktopPoint(area.X+area.Width,area.Y+area.Height));
            var bounds=pet.Actor.ScreenBounds(view);
            float dx=Mathf.Max(0,a.x-bounds.xMin)-Mathf.Max(0,bounds.xMax-b.x);
            float dy=Mathf.Max(0,Screen.height-b.y-bounds.yMin)-Mathf.Max(0,bounds.yMax-(Screen.height-a.y));
            pet.Actor.transform.position+=new Vector3(dx/100f,dy/100f,0);
        }
    }
}
