using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        // Each proxy initially reproduces one original skinning matrix. Only the robe's
        // weights are redirected, so its two layers can clear a folded leg together.
        sealed class ClothDriver
        {
            public int source;
            public Transform carrier;
            public Vector3 position, scale;
            public Quaternion rotation;
        }

        ClothDriver[] hemDrivers;
        ContactTree hemSurface, hemLegs;
        int[] hemLegIds;
        Vector3[] hemLegPoints;
        bool[] kneeBand;
        int hipForHem, spineForHem, chestForHem, lastHemMode;
        float lastHemAmount;
        Mesh hemOriginal, hemInstance;
        Transform[] hemOriginalBones;
        SkinnedMeshRenderer hemRenderer;
        const int HemModes = 21;
        int hemLining;
        readonly Quaternion[] fitTurn = new Quaternion[HemModes];
        readonly Vector3[] fitOrigin = new Vector3[HemModes], fitScale = new Vector3[HemModes];
        readonly bool[] fitReady = new bool[HemModes];
        int hemGuardRevision, hemNativeObstacles;
#if MATE_MESH_PROBE
        static readonly string[] HemArgs=Environment.GetCommandLineArgs();
        static readonly int HemTraceArg=Array.IndexOf(HemArgs,"--hem-observe");
        void TraceHem(int mode,float amount)
        {
            if(HemTraceArg<0 || !MateCatalogProbe.Enabled || MateCatalogProbe.Tag==null)return;
            int count=HemHits(5000);
            System.IO.File.AppendAllText(HemArgs[HemTraceArg+1],MateCatalogProbe.Tag+"\t"+mode+"\t"+amount+"\t"+count+"\t"+fitScale[mode]+"\t"+hemNativeObstacles+"\n");
        }
#endif
        static readonly float[] hemAmounts = { .24f, .56f, .80f, 1f };
        static readonly int[] hemOrder = { 20,14,15,16,17,0,1,2,3,18,19,4,5,6,7,8,9,10,11,12,13 };

        void BindHem(SkinnedMeshRenderer renderer, int[] first, int[] second, int[] legFaces)
        {
            if (hemRenderer == renderer && renderer.sharedMesh == hemInstance)
            {
                bones=renderer.bones; weights=hemInstance.boneWeights; bind=hemInstance.bindposes;
                matrices=new Matrix4x4[bones.Length]; matrixStamp=new int[bones.Length];
                return;
            }
            if (hemRenderer != null && hemInstance != null)
            {
                hemRenderer.sharedMesh=hemOriginal; hemRenderer.bones=hemOriginalBones;
                foreach (var d in hemDrivers) if(d.carrier!=null) Destroy(d.carrier.gameObject);
                Destroy(hemInstance);
            }
            var triangleSet=new HashSet<long>(); var cloth=new List<int>(); var clothPositions=new HashSet<Vector3>();
            foreach(var list in new[]{first,second}) for(int i=0;i<list.Length;i+=3)
            {
                long key=((long)list[i]<<32)|((long)list[i+1]<<16)|(uint)list[i+2];
                if(!triangleSet.Add(key))continue;
                for(int j=0;j<3;j++) {cloth.Add(list[i+j]);clothPositions.Add(verts[list[i+j]]);}
            }
            hemSurface=new ContactTree(cloth.ToArray(),verts); hemLegs=new ContactTree(legFaces,verts);
            var unique=new HashSet<int>(legFaces); hemLegIds=new int[unique.Count];unique.CopyTo(hemLegIds);
            hemLegPoints=new Vector3[hemLegIds.Length]; kneeBand=new bool[hemLegIds.Length];
            for(int i=0;i<hemLegIds.Length;i++) kneeBand[i]=Mathf.Abs(verts[hemLegIds[i]].y-.143f)<.029f;
            hipForHem=BoneIndex("Hips");spineForHem=BoneIndex("Spine");chestForHem=BoneIndex("Chest");
            var newBones=new List<Transform>(bones); var newBind=new List<Matrix4x4>(bind);
            var map=new int[bones.Length]; for(int i=0;i<map.Length;i++)map[i]=i;
            var drivers=new List<ClothDriver>();
            foreach(string name in new[]{"Hips","Spine","Stance.L","Stance.R","Shin.L","Shin.R","Rear hem swing.L","Rear hem swing.R"})
            {
                int k=BoneIndex(name); if(k<0)continue;
                var carrier=new GameObject("Silent robe driver "+name).transform;
                carrier.SetParent(renderer.transform,false);
                var child=new GameObject("Silent robe bind "+name).transform;
                child.SetParent(carrier,false);
                Matrix4x4 rest=bind[k].inverse;
                child.localPosition=rest.MultiplyPoint3x4(Vector3.zero);
                child.localRotation=rest.rotation; child.localScale=rest.lossyScale;
                map[k]=newBones.Count;newBones.Add(child);newBind.Add(bind[k]);
                drivers.Add(new ClothDriver{source=k,carrier=carrier});
            }
            hemRenderer=renderer;hemOriginal=renderer.sharedMesh;hemOriginalBones=bones;hemDrivers=drivers.ToArray();
            var garmentPositions=new HashSet<Vector3>(clothPositions);
            if(fullGarmentTriangles!=null)foreach(int id in fullGarmentTriangles)garmentPositions.Add(verts[id]);
            int headForCloth=BoneIndex("Skin.Head");
            var channels=new int[4];var fractions=new float[4];
            for(int i=0;i<weights.Length;i++) if(garmentPositions.Contains(verts[i]))
            {
                var w=weights[i];var v=verts[i];
                channels[0]=w.boneIndex0;channels[1]=w.boneIndex1;channels[2]=w.boneIndex2;channels[3]=w.boneIndex3;
                fractions[0]=w.weight0;fractions[1]=w.weight1;fractions[2]=w.weight2;fractions[3]=w.weight3;
                if(v.y<.445f)
                {
                    for(int j=0;j<4;j++)if(channels[j]==headForCloth)channels[j]=chestForHem;
                }
                else
                {
                    // The back of the robe collar was bound 55% to the head. Blend
                    // its seam into the chest, including every coincident UV split.
                    float amount=(1-Gate(.052f,.078f,Mathf.Abs(v.x)))*Gate(.475f,.501f,v.y)*
                        Gate(-.083f,-.054f,v.z)*(1-Gate(-.029f,-.011f,v.z));
                    float fold=(1-Gate(.445f,.468f,v.y))*Gate(.060f,.073f,Mathf.Abs(v.x))*
                        (1-Gate(.097f,.113f,Mathf.Abs(v.x)))*Gate(-.024f,-.010f,v.z)*
                        (1-Gate(.010f,.024f,v.z));
                    amount=Mathf.Max(amount,fold);
                    int headChannel=Array.IndexOf(channels,headForCloth), chestChannel=Array.IndexOf(channels,chestForHem);
                    if(headChannel>=0 && chestChannel>=0)
                    {
                        float moved=fractions[headChannel]*amount;
                        fractions[headChannel]-=moved;fractions[chestChannel]+=moved;
                    }
                }
                bool skirt=clothPositions.Contains(v);
                w.boneIndex0=skirt?map[channels[0]]:channels[0];w.boneIndex1=skirt?map[channels[1]]:channels[1];
                w.boneIndex2=skirt?map[channels[2]]:channels[2];w.boneIndex3=skirt?map[channels[3]]:channels[3];
                w.weight0=fractions[0];w.weight1=fractions[1];w.weight2=fractions[2];w.weight3=fractions[3];weights[i]=w;
            }
            var jawPositions=new HashSet<Vector3>();
            if(faceJawTriangles!=null)foreach(int id in faceJawTriangles)jawPositions.Add(verts[id]);
            int neckForFace=BoneIndex("Skin.Neck");
            for(int i=0;i<weights.Length;i++)if(jawPositions.Contains(verts[i])&&!garmentPositions.Contains(verts[i]))
            {
                var v=verts[i];
                float amount=.25f*(1-Gate(.035f,.063f,Mathf.Abs(v.x)))*(1-Gate(.543f,.570f,v.y))*
                    Gate(-.078f,-.062f,v.z)*(1-Gate(-.014f,.005f,v.z));
                if(amount<=0)continue;
                var w=weights[i];
                channels[0]=w.boneIndex0;channels[1]=w.boneIndex1;channels[2]=w.boneIndex2;channels[3]=w.boneIndex3;
                fractions[0]=w.weight0;fractions[1]=w.weight1;fractions[2]=w.weight2;fractions[3]=w.weight3;
                int from=Array.IndexOf(channels,neckForFace),to=Array.IndexOf(channels,headForCloth);
                if(from<0||to<0)continue;
                float moved=fractions[from]*amount;fractions[from]-=moved;fractions[to]+=moved;
                w.weight0=fractions[0];w.weight1=fractions[1];w.weight2=fractions[2];w.weight3=fractions[3];weights[i]=w;
            }
            bones=newBones.ToArray();bind=newBind.ToArray();
            matrices=new Matrix4x4[bones.Length];matrixStamp=new int[bones.Length];
            hemInstance=Instantiate(hemOriginal);hemInstance.name=hemOriginal.name;
            hemInstance.bindposes=bind;hemInstance.boneWeights=weights;
            // The source is closed under the robe. Move only the hidden lining upwards in a
            // tucked pose so the knees have usable space without flattening the outer hem.
            var normals=new Dictionary<Vector3,Vector3>();
            for(int i=0;i<cloth.Count;i+=3)
            {
                Vector3 p=verts[cloth[i]],q=verts[cloth[i+1]],r=verts[cloth[i+2]];
                Vector3 normal=Vector3.Cross(q-p,r-p);
                for(int j=0;j<3;j++)
                {
                    Vector3 v=verts[cloth[i+j]],sum;
                    normals.TryGetValue(v,out sum);normals[v]=sum+normal;
                }
            }
            var delta=new Vector3[verts.Length];
            for(int i=0;i<verts.Length;i++)
            {
                Vector3 v=verts[i],normal;
                if(v.y<=.13f||v.y>=.262f||!normals.TryGetValue(v,out normal))continue;
                normal=normal.normalized;
                var side=new Vector3(v.x,0,v.z-.044f);
                if(Vector3.Dot(normal,side.normalized)>=-.2f && normal.y>=-.4f)continue;
                float t=Mathf.Clamp01((v.y-.13f)/.108f);
                delta[i]=new Vector3(-side.x*.14f,.16f,-side.z*.14f)*t;
            }
            hemLining=hemInstance.blendShapeCount;
            hemInstance.AddBlendShapeFrame("Robe lining clearance",100,delta,null,null);
            var responsive=new bool[verts.Length];
            for(int i=0;i<responsive.Length;i++)
            {
                var w=weights[i];
                responsive[i]=delta[i].sqrMagnitude>0 ||
                    w.weight0>0 && w.boneIndex0>=hemOriginalBones.Length ||
                    w.weight1>0 && w.boneIndex1>=hemOriginalBones.Length ||
                    w.weight2>0 && w.boneIndex2>=hemOriginalBones.Length ||
                    w.weight3>0 && w.boneIndex3>=hemOriginalBones.Length;
            }
            hemSurface.RestrictToResponsiveVertices(responsive);
            AddFoldedDrapes(hemInstance);
            CacheMorphs(hemInstance);
            renderer.bones=bones;renderer.sharedMesh=hemInstance;
            for(int i=0;i<arms.Length;i++) arms[i].moving[2]=arms[i].surfaces[2].PrepareBounds(this,arms[i].Shoulder);
            lastHemAmount=0;lastHemMode=0;
        }

        Vector3[][] foldedLandmarks;
        float[] foldedCosts, foldedTolerances;
        int[] foldedJoints;
        int firstFoldedShape, activeFolded=-1;
        void AddFoldedDrapes(Mesh mesh)
        {
            foldedLandmarks=null; activeFolded=-1;
            if(verts.Length!=23519 || (verts[13337]-new Vector3(-.00268555f,.4243164f,.14428711f)).sqrMagnitude>1e-12f)return;
            foldedJoints=new[]{BoneIndex("Shin.L"),BoneIndex("Shin.R"),BoneIndex("Foot.L"),BoneIndex("Foot.R"),chestForHem};
            if(Array.IndexOf(foldedJoints,-1)>=0)return;
            using(var input=new System.IO.BinaryReader(ContactGeometry.Open("SilentFoldedDrapes")))
            {
                if(input.ReadUInt32()!=0x32464453u)return;
                foldedLandmarks=new Vector3[input.ReadUInt16()][];
                foldedCosts=new float[foldedLandmarks.Length]; foldedTolerances=new float[foldedLandmarks.Length];
                firstFoldedShape=mesh.blendShapeCount;
                for(int i=0;i<foldedLandmarks.Length;i++)
                {
                    foldedTolerances[i]=input.ReadSingle();
                    var landmarks=foldedLandmarks[i]=new Vector3[foldedJoints.Length];
                    for(int j=0;j<landmarks.Length;j++)landmarks[j]=new Vector3(input.ReadSingle(),input.ReadSingle(),input.ReadSingle());
                    var change=new Vector3[verts.Length];
                    int count=input.ReadUInt16();
                    for(int j=0;j<count;j++)
                    {
                        int id=input.ReadUInt16();
                        change[id]=new Vector3(input.ReadInt16(),input.ReadInt16(),input.ReadInt16())/75000f;
                    }
                    mesh.AddBlendShapeFrame("Robe folded drape "+i,100,change,null,null);
                }
            }
        }

        bool FitFoldedDrape()
        {
            if(foldedLandmarks==null)return false;
            var hip=SkinMatrix(hipForHem);var inv=hip.inverse;
            Array.Clear(foldedCosts,0,foldedCosts.Length);
            for(int j=0;j<foldedJoints.Length;j++)
            {
                int k=foldedJoints[j];
                var pos=inv.MultiplyPoint3x4(SkinMatrix(k).MultiplyPoint3x4(bind[k].inverse.MultiplyPoint3x4(Vector3.zero)));
                for(int i=0;i<foldedCosts.Length;i++) foldedCosts[i]+=(pos-foldedLandmarks[i][j]).sqrMagnitude;
            }
            int chosen=-1;
            float cost=1e10f;
            for(int i=0;i<foldedCosts.Length;i++)
                if(foldedCosts[i]<cost && foldedCosts[i]<foldedTolerances[i]){chosen=i;cost=foldedCosts[i];}
            if(activeFolded!=chosen && activeFolded>=0)
            {
                skin.SetBlendShapeWeight(firstFoldedShape+activeFolded,0);
                morphWeight[firstFoldedShape+activeFolded]=0; ++stamp;
            }
            activeFolded=chosen;
            if(chosen<0)return false;
            var t=hip.MultiplyPoint3x4(Vector3.zero);var r=hip.rotation;var scale=hip.lossyScale;
            foreach(var d in hemDrivers){d.carrier.localPosition=t; d.carrier.localRotation=r; d.carrier.localScale=scale;}
            skin.SetBlendShapeWeight(hemLining,0);morphWeight[hemLining]=0;
            skin.SetBlendShapeWeight(firstFoldedShape+chosen,100);morphWeight[firstFoldedShape+chosen]=1; morphActive=true;
            lastHemMode=0;lastHemAmount=0; ++stamp;frameStamp=stamp;
#if MATE_MESH_PROBE
            if(HemTraceArg>=0 && MateCatalogProbe.Enabled && MateCatalogProbe.Tag!=null)
                System.IO.File.AppendAllText(HemArgs[HemTraceArg+1],MateCatalogProbe.Tag+"\tfolded "+chosen+"\t"+cost+"\n");
#endif
            return true;
        }

        void HemTarget(int mode)
        {
            if(fitReady[mode]) return;
            fitReady[mode]=true;
            int option=mode>=14?(mode-14)%4:mode%4;
            int reference=mode==12?spineForHem:mode==13?chestForHem:
                          option==1?spineForHem:(option==2||option==3?chestForHem:hipForHem);
            Matrix4x4 frame=SkinMatrix(reference), inv=frame.inverse;
            var anchor=new Vector3(0,.401f,.042f);
            var targetKnee=Vector3.zero; var sourceKnee=Vector3.zero;int count=0;
            for(int i=0;i<hemLegIds.Length;i++) if(kneeBand[i])
            {
                targetKnee+=inv.MultiplyPoint3x4(hemLegPoints[i]);sourceKnee+=verts[hemLegIds[i]];count++;
            }
            Quaternion turn=Quaternion.identity;
            float degrees=mode==12?9f:mode==13?0f:option==2 ? 15f : option==3 ? (mode<8||mode>=14?60f:26f) : 0f;
            if(degrees>0 && count>0)
            {
                var full=Quaternion.FromToRotation(sourceKnee/count-anchor,targetKnee/count-anchor);
                float angle=114.59156f*Mathf.Acos(Mathf.Min(1,Mathf.Abs(full.w)));
                turn=Quaternion.Slerp(Quaternion.identity,full,degrees/Mathf.Max(.001f,angle));
            }
            var untilt=Quaternion.Inverse(turn);
            float top=-1000;
            for(int i=0;i<hemLegIds.Length;i++)
            {
                Vector3 local=untilt*(inv.MultiplyPoint3x4(hemLegPoints[i])-anchor)+anchor;
                top=Mathf.Max(top,local.y);
            }
            bool lining=mode>=14, narrow=mode<8||lining;
            float vertical=Mathf.Clamp((anchor.y-(top+.008f))/(anchor.y-(lining?.306f:.204f)),.12f,1f);
            if(mode<4 || mode>=14&&mode<=17)vertical=Mathf.Max(vertical,.64f);
            float bottom=anchor.y+vertical*(.12f-anchor.y)-.008f;
            Vector3 low=Vector3.one*1000, high=-low;
            for(int i=0;i<hemLegIds.Length;i++)
            {
                Vector3 local=untilt*(inv.MultiplyPoint3x4(hemLegPoints[i])-anchor)+anchor;
                if(local.y>bottom){low=Vector3.Min(low,local);high=Vector3.Max(high,local);}
            }
            var center=(low+high)*.5f;
            float widthX=Mathf.Max(1,(high.x-low.x)*.5f/.116f+.02f);
            float widthZ=Mathf.Max(1,(high.z-low.z)*.5f/.091f+.02f);
            if(!narrow) {widthX=1;widthZ=1;}
            float ellipse=0;
            for(int i=0;i<hemLegIds.Length;i++)
            {
                Vector3 local=untilt*(inv.MultiplyPoint3x4(hemLegPoints[i])-anchor)+anchor;
                if(local.y<=bottom)continue;
                float x=(local.x-center.x)/((narrow?.116f:.10f)*widthX);
                float z=(local.z-center.z)/((narrow?.091f:.076f)*widthZ);
                ellipse=Mathf.Max(ellipse,x*x+z*z);
            }
            float width=Mathf.Max(1,Mathf.Sqrt(ellipse)+(narrow?.035f:.07f));
            widthX*=width; widthZ*=width;
            if(mode<4||mode>=14&&mode<=17){widthX=Mathf.Min(widthX,1.20f);widthZ=Mathf.Min(widthZ,1.32f);}
            var offset=new Vector3(center.x,anchor.y*(1-vertical),center.z-.044f*widthZ);
            fitOrigin[mode]=frame.MultiplyPoint3x4(anchor+turn*(offset-anchor));
            fitTurn[mode]=frame.rotation*turn;
            fitScale[mode]=Vector3.Scale(frame.lossyScale,new Vector3(widthX,vertical,widthZ));
        }

        void WriteHem(int mode,float amount)
        {
            if(amount>0&&mode!=20) HemTarget(mode);
            float lining=mode>=14?amount:0;
            morphWeight[hemLining]=lining;
            if(lining>0)morphActive=true;
            foreach(var d in hemDrivers)
            {
                var t=d.carrier;
                float influence=mode==20?0:d.source==spineForHem && (mode<8||mode>=14) ? amount*.38f : amount;
                t.localPosition=influence>0?Vector3.Lerp(d.position,fitOrigin[mode],influence):d.position;
                t.localRotation=influence>0?Quaternion.Slerp(d.rotation,fitTurn[mode],influence):d.rotation;
                t.localScale=influence>0?Vector3.Lerp(d.scale,fitScale[mode],influence):d.scale;
            }
            ++stamp;
        }

        int HemHits(int limit)
        {
            hemSurface.Update(this,stamp);
            int hits=hemSurface.Hits(hemLegs,limit);
            if(hits<limit)hits+=hemSurface.SelfHits(limit-hits);
            return hits;
        }

        int HemObstacles()
        {
            int mask=0;
            if(upperSurfaces!=null)
            {
                upperSurfaces[2].Update(this,hemGuardRevision);
                if(upperSurfaces[2].Hits(hemSurface,1)>0)mask|=1;
            }
            for(int i=0;i<arms.Length;i++)
            {
                var sleeve=arms[i].surfaces[9];
                sleeve.Update(this,hemGuardRevision);
                if(sleeve.Hits(hemSurface,1)>0)mask|=(2<<i);
            }
            return mask;
        }

        void FitHem()
        {
            if(hemDrivers==null||skin!=hemRenderer)return;
            if(FitFoldedDrape())return;
            foreach(var d in hemDrivers)
            {
                var source=SkinMatrix(d.source);
                d.position=source.MultiplyPoint3x4(Vector3.zero);d.rotation=source.rotation;d.scale=source.lossyScale;
            }
            for(int i=0;i<hemLegIds.Length;i++)hemLegPoints[i]=Point(hemLegIds[i]);
            hemLegs.Update(this,stamp);Array.Clear(fitReady,0,fitReady.Length);
            hemGuardRevision=stamp;
            int mode=lastHemMode;
            float amount=Mathf.Max(0,lastHemAmount-Mathf.Min(Time.unscaledDeltaTime,.06f)*2.5f);
            WriteHem(mode,amount);
            if(HemHits(1)>0 || (amount>0 && (HemObstacles()&~hemNativeObstacles)!=0))
            {
                // A continuous held pose usually needs last frame's fit. Avoid searching again until it ceases to clear.
                if(lastHemAmount>0)
                {
                    WriteHem(mode,lastHemAmount);
                    if(HemHits(1)==0 && (HemObstacles()&~hemNativeObstacles)==0)
                    { skin.SetBlendShapeWeight(hemLining,morphWeight[hemLining]*100);frameStamp=stamp;
#if MATE_MESH_PROBE
                      TraceHem(mode,lastHemAmount);
#endif
                      return; }
                }
                WriteHem(0,0);hemSurface.Update(this,stamp);
                hemNativeObstacles=HemObstacles();
                int smallest=1000000, bestMode=mode;float bestAmount=amount;
                for(int group=0;group<3;group++)
                {
                    int start=group==0?0:group==1?9:15,end=group==0?9:group==1?15:hemOrder.Length;
                    foreach(float strength in hemAmounts)
                    {
                        for(int k=start;k<end;k++)
                        {
                            int target=hemOrder[k];
                            WriteHem(target,strength);int hits=HemHits(1+smallest/8)*8;
                            if(hits==0 && (HemObstacles()&~hemNativeObstacles)!=0)hits=1;
                            if(hits<smallest){smallest=hits;bestMode=target;bestAmount=strength;}
                            if(hits==0)break;
                        }
                        if(smallest==0)break;
                    }
                    if(smallest==0)break;
                }
                mode=bestMode;amount=bestAmount;
                WriteHem(mode,amount);
            }
            lastHemMode=mode;lastHemAmount=amount;frameStamp=stamp;
            skin.SetBlendShapeWeight(hemLining,morphWeight[hemLining]*100);
#if MATE_MESH_PROBE
            TraceHem(mode,amount);
#endif
        }
    }
}
