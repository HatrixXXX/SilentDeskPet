using System;
using System.IO;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        ContactTree[] upperSurfaces;
        int[] fullGarmentTriangles;
        int[] faceJawTriangles;
        Transform faceJoint;
        Quaternion faceSource, faceDrawn, headRestInChest;
        Vector3 faceSourcePosition,faceDrawnPosition;
        bool correctedHead;
        float priorHeadCorrection,priorHeadLift;

        void ReadUpperSurfaces(BinaryReader reader, Vector3[] rest)
        {
            upperSurfaces = new ContactTree[6];
            for (int i=0; i<upperSurfaces.Length; i++)
            {
                var tris = ContactGeometry.ReadIndices(reader, "SilentArmSurfacesFinal");
                upperSurfaces[i] = new ContactTree(tris,rest);
                if(i==0)faceJawTriangles=tris;
                if(i==5)fullGarmentTriangles=tris;
            }
            braidFaces=null;
            if(reader.BaseStream.Position<reader.BaseStream.Length)
            {
                braidFaces=ContactGeometry.ReadIndices(reader, "SilentArmSurfacesFinal");
            }
            int headIndex = Array.FindIndex(bones, b => b != null && b.name == "Head");
            faceJoint = bones[headIndex];
            headRestInChest = bind[Array.IndexOf(bones,chest)].rotation * Quaternion.Inverse(bind[headIndex].rotation);
            priorHeadCorrection = priorHeadLift = 0;
        }

        void RestoreUpperBody()
        {
            if (correctedHead && faceJoint != null &&
                Mathf.Abs(Quaternion.Dot(faceJoint.localRotation,faceDrawn))>.999999f)
                faceJoint.localRotation=faceSource;
            if(correctedHead && faceJoint!=null && (faceJoint.localPosition-faceDrawnPosition).sqrMagnitude<1e-10f)
                faceJoint.localPosition=faceSourcePosition;
            correctedHead=false;
        }

        // Jaw and hood against collar/ornament, and loose front locks against the whole robe.
        bool CollarContact()
        {
            var g=upperSurfaces;
            return UpperPair(g[0],g[3]) || UpperPair(g[0],g[4]) ||
                   UpperPair(g[1],g[3]) || UpperPair(g[1],g[4]) ||
                   UpperPair(g[2],g[4]) || UpperPair(g[2],g[5]);
        }

        bool UpperPair(ContactTree a,ContactTree b)
        {
            if(!a.BroadHits(this,stamp,b))return false;
            a.Update(this,stamp);b.Update(this,stamp);
            return a.Hits(b,1)>0;
        }

        void FitUpperBody()
        {
            if (faceJoint==null || upperSurfaces==null) return;
            var native=faceJoint.rotation;
            var neutral=chest.rotation*headRestInChest;
            float angle=114.59156f*Mathf.Acos(Mathf.Clamp01(Mathf.Abs(Quaternion.Dot(native,neutral))));
            faceSource=faceJoint.localRotation;
            faceSourcePosition=faceJoint.localPosition;
            var nativePosition=faceJoint.position;
            var liftAxis=(chest.rotation*bind[chestIndex].rotation)*Vector3.up;
            float scale=skin.transform.TransformVector(Vector3.up).magnitude;
            float lift=Mathf.Max(0,priorHeadLift-.04f*Time.unscaledDeltaTime);
            if(lift>0){faceJoint.position=nativePosition+liftAxis*(lift*scale);++stamp;}
            float correction=Mathf.Min(angle,Mathf.Max(0,priorHeadCorrection-60f*Time.unscaledDeltaTime));
            if (correction>0)
            {
                faceJoint.rotation=Quaternion.Slerp(native,neutral,correction/Mathf.Max(angle,.001f));
                ++stamp;
            }
            if (angle>18f && CollarContact())
            {
                // Change the native head direction only as far as needed to clear the pendant.
                // Gradual release prevents a single clear frame from snapping the pose back.
                for(int j=0;j<5;j++)
                {
                    float limit=j==0 ? 36f : j==1 ? 27f : j==2 ? 19f : j==3 ? 10f : 0f;
                    float next=Mathf.Max(correction,angle-limit);
                    if(next<=correction) continue;
                    correction=next;
                    faceJoint.rotation=Quaternion.Slerp(native,neutral,correction/Mathf.Max(angle,.001f));
                    ++stamp;
                    if(!CollarContact()) break;
                }
            }
            // A deeply curled sleeping pose can put the front locks directly
            // against the chest even with the head in its neutral direction.
            if(UpperPair(upperSurfaces[2],upperSurfaces[5]))
            {
                for(float next=.004f;next<=.0321f;next+=.004f)
                {
                    if(next<=lift)continue;
                    lift=next;faceJoint.position=nativePosition+liftAxis*(lift*scale);++stamp;
                    if(!CollarContact())break;
                }
            }
            priorHeadCorrection=correction;
            priorHeadLift=lift;
            correctedHead=correction>0 || lift>0;
            faceDrawn=faceJoint.localRotation;
            faceDrawnPosition=faceJoint.localPosition;
        }
    }
}
