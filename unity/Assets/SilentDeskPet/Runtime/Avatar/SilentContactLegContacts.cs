using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        readonly ContactTree[] shinSurface=new ContactTree[2];
        readonly Transform[] thighRoot=new Transform[2], ankleCentre=new Transform[2], kneeCentre=new Transform[2];
        readonly Vector3[] hipSource=new Vector3[2], hipDrawn=new Vector3[2], hipWorld=new Vector3[2];
        readonly Vector3[] escapeAxis=new Vector3[8];
        bool hipsAdjusted;
        Vector3 previousEscape;
        float lastEscapeLength;

        void BindLegSeparation(int[] triangles)
        {
            var groups=new[]{new List<int>(),new List<int>()};
            for(int i=0;i<triangles.Length;i+=3)
            {
                int a=triangles[i], b=triangles[i+1], c=triangles[i+2];
                var group=groups[verts[a].x+verts[b].x+verts[c].x<0 ? 0 : 1];
                group.Add(a);group.Add(b);group.Add(c);
            }
            for(int i=0;i<2;i++)
            {
                string side=i==0 ? ".L" : ".R";
                thighRoot[i]=bones[BoneIndex("Thigh"+side)];
                ankleCentre[i]=bones[BoneIndex("Foot"+side)];
                kneeCentre[i]=bones[BoneIndex("Shin"+side)];
                shinSurface[i]=new ContactTree(groups[i].ToArray(),verts);
                shinSurface[i].PrepareBounds(this,thighRoot[i]);
            }
            previousEscape=Vector3.zero;
            lastEscapeLength=0;
            hipsAdjusted=false;
        }

        void RestoreLegSeparation()
        {
            if(!hipsAdjusted)return;
            for(int i=0;i<2;i++)
                if(thighRoot[i]!=null && (thighRoot[i].localPosition-hipDrawn[i]).sqrMagnitude<1e-9f)
                    thighRoot[i].localPosition=hipSource[i];
            hipsAdjusted=false;
        }

        bool LegsIntersect()
        {
            shinSurface[0].Update(this,stamp);
            if(!shinSurface[1].MayTouch(this,stamp,shinSurface[0],shinSurface[0])) return false;
            shinSurface[1].Update(this,stamp);
            return shinSurface[0].Hits(shinSurface[1],1)!=0;
        }

        void OffsetLegs(Vector3 world)
        {
            thighRoot[0].position=hipWorld[0]+world;
            thighRoot[1].position=hipWorld[1]-world;
            ++stamp;
        }

        void FitLegSeparation()
        {
            if(shinSurface[0]==null)return;
            ++stamp;
            if(!LegsIntersect()){lastEscapeLength=0;return;}
            for(int i=0;i<2;i++)
            {
                hipWorld[i]=thighRoot[i].position;
                hipSource[i]=thighRoot[i].localPosition;
            }
            var axes=skin.transform.localToWorldMatrix;
            Vector3 right=axes.MultiplyVector(Vector3.right), front=axes.MultiplyVector(Vector3.forward);
            float scale=right.magnitude;
            Vector3 up=axes.MultiplyVector(Vector3.up).normalized;
            right=right.normalized;front=front.normalized;
            Vector3 feet=ankleCentre[0].position-ankleCentre[1].position;
            Vector3 knees=kneeCentre[0].position-kneeCentre[1].position;
            Vector3 apart=feet-up*Vector3.Dot(feet,up);
            Vector3 shin=knees-up*Vector3.Dot(knees,up);
            float side=Vector3.Dot(apart,right)>=0 ? 1f : -1f;
            float depth=Vector3.Dot(apart,front)>=0 ? 1f : -1f;
            escapeAxis[0]=lastEscapeLength>0 ? previousEscape : apart.normalized;
            escapeAxis[1]=apart.normalized; escapeAxis[2]=shin.normalized;
            escapeAxis[3]=right*side; escapeAxis[4]=front*depth;
            escapeAxis[5]=(right*side+front*depth).normalized;
            escapeAxis[6]=-front*depth; escapeAxis[7]=-right*side;
            float best=.062f;
            Vector3 solved=Vector3.zero;
            for(int i=0;i<escapeAxis.Length;i++)
            {
                Vector3 axis=escapeAxis[i];
                if(axis.sqrMagnitude<.5f)continue;
                if(i>0 && Vector3.Dot(axis,escapeAxis[0])>.992f)continue;
                float hi=solved.sqrMagnitude>0 ? best-.00035f : best;
                if(hi<=.0003f)break;
                OffsetLegs(axis*(hi*scale));
                if(LegsIntersect())continue;
                float lo=0;
                for(int j=0;j<7;j++)
                {
                    float mid=(lo+hi)*.5f;
                    OffsetLegs(axis*(mid*scale));
                    if(LegsIntersect())lo=mid;else hi=mid;
                }
                best=hi; solved=axis;
                if(best<.004f || (i==0 && lastEscapeLength>0 && best<lastEscapeLength+.002f))break;
            }
            if(solved.sqrMagnitude==0)
            {
                OffsetLegs(Vector3.zero);
                return;
            }
            OffsetLegs(solved*((best+.00025f)*scale));
            previousEscape=solved;lastEscapeLength=best;
            hipsAdjusted=true;
            for(int i=0;i<2;i++)hipDrawn[i]=thighRoot[i].localPosition;
        }
    }
}
