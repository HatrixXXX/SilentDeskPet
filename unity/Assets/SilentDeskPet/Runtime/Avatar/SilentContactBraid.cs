using System;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        int[] braidFaces, braidBoneStamp;
        int braidStamp;
        ContactTree braidHull;
        Transform braidBase, braidEnd;
        Vector3[] braidRest;
        Transform[] braidBones;
        BoneWeight[] braidWeights;
        Matrix4x4[] braidBind, braidMatrices;
        Quaternion braidSource, braidDrawn, braidMemory=Quaternion.identity;
        bool braidMoved;

        void BindBraid(Animator model)
        {
            braidHull=null;braidMoved=false;braidMemory=Quaternion.identity;
            if(braidFaces==null || upperSurfaces==null)return;
            foreach(var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(r.name.IndexOf("braid",StringComparison.OrdinalIgnoreCase)<0 || r.sharedMesh==null)continue;
                var mesh=r.sharedMesh;
                braidBones=r.bones;
                var skeleton=model.GetComponentsInChildren<Transform>(true);
                braidBase=Array.Find(skeleton,b=>b.name=="BackBraid.1");
                braidEnd=Array.Find(skeleton,b=>b.name=="BackBraid.Tip");
                if(braidBase==null||braidEnd==null)return;
                braidRest=mesh.vertices;braidBind=mesh.bindposes;braidWeights=mesh.boneWeights;
                braidBoneStamp=new int[braidBones.Length];braidMatrices=new Matrix4x4[braidBones.Length];
                var both=new Vector3[verts.Length+braidRest.Length];
                Array.Copy(braidRest,0,both,verts.Length,braidRest.Length);
                var f=new int[braidFaces.Length];
                for(int i=0;i<f.Length;i++)f[i]=verts.Length+braidFaces[i];
                braidHull=new ContactTree(f,both);
                upperSurfaces[5].PrepareBounds(this,braidBase);
#if MATE_MESH_PROBE
                Debug.Log("Braid measured mesh "+braidRest.Length+" / "+braidFaces.Length);
#endif
                break;
            }
        }

        Matrix4x4 BraidMatrix(int i)
        {
            if(braidBoneStamp[i]!=braidStamp)
            {
                braidMatrices[i]=worldToMesh*braidBones[i].localToWorldMatrix*braidBind[i];
                braidBoneStamp[i]=braidStamp;
            }
            return braidMatrices[i];
        }

        Vector3 BraidPoint(int id)
        {
            var p=braidRest[id];var w=braidWeights[id];
            var result=BraidMatrix(w.boneIndex0).MultiplyPoint3x4(p)*w.weight0;
            if(w.weight1>0)result+=BraidMatrix(w.boneIndex1).MultiplyPoint3x4(p)*w.weight1;
            if(w.weight2>0)result+=BraidMatrix(w.boneIndex2).MultiplyPoint3x4(p)*w.weight2;
            if(w.weight3>0)result+=BraidMatrix(w.boneIndex3).MultiplyPoint3x4(p)*w.weight3;
            return result;
        }

        void RestoreBraid()
        {
            if(braidMoved&&braidBase!=null&&Mathf.Abs(Quaternion.Dot(braidDrawn,braidBase.localRotation))>.999999f)
                braidBase.localRotation=braidSource;
            braidMoved=false;
        }

        bool BraidTouches(ContactTree tree)
        {
            if(!tree.MayTouch(this,stamp,braidHull,braidHull))return false;
            tree.Update(this,stamp);
            return tree.Hits(braidHull,1)!=0;
        }

        bool BraidBlocked()
        {
            braidHull.Update(this,++braidStamp);
            if(BraidTouches(upperSurfaces[5]))return true;
            for(int i=0;i<2;i++)
                if(BraidTouches(arms[i].surfaces[8])||BraidTouches(arms[i].surfaces[9]))return true;
            return false;
        }

        void FitBraid()
        {
            if(braidHull==null)return;
            braidSource=braidBase.localRotation;
            var authored=braidBase.rotation;
            var path=(braidEnd.position-braidBase.position).normalized;
            float oldAngle=114.59156f*Mathf.Acos(Mathf.Clamp01(Mathf.Abs(braidMemory.w)));
            if(oldAngle>.03f)
                braidBase.localRotation=braidSource*Quaternion.Slerp(braidMemory,Quaternion.identity,
                    Mathf.Clamp01(80f*Time.unscaledDeltaTime/oldAngle));
            bool blocked=BraidBlocked();
            if(blocked && oldAngle>.03f)
            {
                braidBase.localRotation=braidSource*braidMemory;
                blocked=BraidBlocked();
            }
            if(blocked)
            {
                var torso=chest.rotation*bind[chestIndex].rotation;
                var back=torso*Vector3.back;
                var side=torso*Vector3.right;
                float limit=166f;
                Quaternion best=braidSource;
                for(int dir=0;dir<13;dir++)
                {
                    float sweep=(dir-1)*30f*0.0174532925f;
                    Vector3 goal=dir==0 ? back : back*Mathf.Cos(sweep)+side*Mathf.Sin(sweep);
                    var axis=Vector3.Cross(path,goal);
                    if(axis.sqrMagnitude<.0001f)continue;
                    axis=axis.normalized;
                    float lo=0;
                    for(float theta=9f;theta<limit;theta+=12f)
                    {
                        braidBase.rotation=Quaternion.AngleAxis(theta,axis)*authored;
                        if(BraidBlocked()){lo=theta;continue;}
                        float hi=theta;
                        for(int i=0;i<4;i++)
                        {
                            float mid=(lo+hi)*.5f;
                            braidBase.rotation=Quaternion.AngleAxis(mid,axis)*authored;
                            if(BraidBlocked())lo=mid;else hi=mid;
                        }
                        braidBase.rotation=Quaternion.AngleAxis(hi+.15f,axis)*authored;
                        if(!BraidBlocked()){limit=hi;best=braidBase.localRotation;}
                        break;
                    }
                    if(limit<15f)break;
                }
                braidBase.localRotation=best;
#if MATE_MESH_PROBE
                if(MateCatalogProbe.Tag!=null)Debug.Log("Braid contact "+MateCatalogProbe.Tag+" angle "+limit);
#endif
            }
            braidDrawn=braidBase.localRotation;
            braidMemory=Quaternion.Inverse(braidSource)*braidDrawn;
            braidMoved=Mathf.Abs(braidMemory.w)<.9999999f;
        }
    }
}
