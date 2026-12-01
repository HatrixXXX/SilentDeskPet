using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // One metre-scale simulation for the robe and both sleeves. Desktop pixel
    // scale never reaches PhysX. Only simulated offsets affect the render skin.
    public sealed class QClothRig : IDisposable
    {
        [Serializable] sealed class Influence { public string bone; public float weight; }
        [Serializable] sealed class Point { public Vector3 rest; public Influence[] skin; public float radius; }
        [Serializable] sealed class Capsule { public string name, bone; public Vector3 a,b; public float radius; }
        [Serializable] sealed class Binding { public int a,b,c; public Vector3 weights,rest; public float seamPin; }
        [Serializable] sealed class Surface { public string name; public Binding[] vertices; }
        [Serializable] sealed class Profile
        {
            public string modelSha256;
            public Point[] points;
            public int[] triangles;
            public Surface[] surfaces;
            public Capsule[] capsules;
        }
        sealed class Skin
        {
            public SkinnedMeshRenderer renderer;
            public Mesh original, mesh;
            public Transform[] bones;
            public Matrix4x4[] bind, matrices;
            public BoneWeight[] influences;
            public Vector3[] rest, vertices;
            public Vector3[] posed;
            public float[] restGap;
            public Binding[] map;
        }
        readonly Transform root;
        readonly GameObject host;
        readonly Transform[] sourceBones, simBones;
        readonly Matrix4x4[] bind, pose;
        readonly Mesh proxy;
        readonly BoneWeight[] influences;
        readonly float[] limits;
        readonly Vector3[] rest, delta;
        readonly int[] particles;
        readonly Cloth cloth;
        readonly QHeadClothContact headContact;
        readonly Vector3[] nativeDelta;
        bool prime = true;
        readonly List<Skin> skins = new List<Skin>();
        public float LastDisplacement { get; private set; }
        public int ParticleCount => rest.Length;

        public QClothRig(Transform root, string hash, string json)
        {
            var data = JsonUtility.FromJson<Profile>(json);
            if (data == null || !string.Equals(data.modelSha256,hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Q cloth was exported for a different character.");
            this.root = root;
            host = new GameObject("Q cloth (metres)");
            try
            {
                var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var source = renderers.SelectMany(r => r.bones).Where(t => t != null).Distinct().ToDictionary(t => t.name);
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (!source.ContainsKey(t.name)) source.Add(t.name,t);
                var names = data.points.SelectMany(p => p.skin.Select(w => w.bone))
                    .Concat(data.capsules.Select(c => c.bone)).Distinct().ToArray();
                sourceBones = names.Select(n => source[n]).ToArray();
                simBones = new Transform[names.Length];
                for (int i=0;i<names.Length;++i)
                {
                    simBones[i] = new GameObject(names[i]).transform;
                    simBones[i].SetParent(host.transform,false);
                }
                SyncBones();
                bind = simBones.Select(t => t.worldToLocalMatrix).ToArray();
                pose = new Matrix4x4[names.Length];
                var indices = names.Select((n,i) => new {n,i}).ToDictionary(p => p.n,p => p.i);
                var field=Resources.Load<TextAsset>("QHeadContact");
                if(field!=null)
                {
                    string headBone=data.capsules.Single(c=>c.name=="head").bone;
                    headContact=new QHeadClothContact(root,source[headBone],field,hash);
                }
                var caps = new List<CapsuleCollider>();
                foreach (var c in data.capsules)
                {
                    var t = new GameObject(c.name).transform;
                    t.SetParent(simBones[indices[c.bone]],false);
                    t.localPosition = (c.a + c.b) * .5f;
                    var axis = c.b - c.a;
                    if (axis.sqrMagnitude > 1e-12f) t.localRotation = Quaternion.FromToRotation(Vector3.up,axis);
                    var collider = t.gameObject.AddComponent<CapsuleCollider>();
                    collider.radius = c.radius;
                    collider.height = axis.magnitude + 2*c.radius;
                    collider.isTrigger = true;
                    caps.Add(collider);
                }
                rest = data.points.Select(p => p.rest).ToArray();
                delta = new Vector3[rest.Length];
                nativeDelta=new Vector3[rest.Length];
                limits = data.points.Select(p => p.radius).ToArray();
                influences = data.points.Select(p => Weights(p.skin, indices)).ToArray();
                proxy = new Mesh {name="Q fabric proxy",vertices=rest,triangles=data.triangles,
                    bindposes=bind,boneWeights=influences};
                proxy.RecalculateNormals();
                var renderer = host.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh=proxy;
                renderer.bones=simBones;
                renderer.rootBone=host.transform;
                renderer.updateWhenOffscreen=true;
                renderer.forceRenderingOff=true;
                renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                cloth=host.AddComponent<Cloth>();
                var initial=cloth.vertices;
                particles=new int[rest.Length];
                var constraints=cloth.coefficients;
                for (int i=0;i<rest.Length;++i)
                {
                    int j=i<initial.Length && (initial[i]-rest[i]).sqrMagnitude<1e-10f ? i : Nearest(initial,rest[i]);
                    particles[i]=j;
                    constraints[j]=new ClothSkinningCoefficient {maxDistance=data.points[i].radius,
                        collisionSphereDistance=0};
                }
                cloth.coefficients=constraints;
                cloth.useGravity=true;
                cloth.useTethers=true;
                cloth.stretchingStiffness=.85f;
                cloth.bendingStiffness=.16f;
                cloth.damping=.18f;
                cloth.worldVelocityScale=.35f;
                cloth.worldAccelerationScale=.25f;
                cloth.clothSolverFrequency=120;
                cloth.capsuleColliders=caps.ToArray();
                cloth.enableContinuousCollision=true;
                cloth.selfCollisionDistance=.004f;
                cloth.selfCollisionStiffness=.6f;
                cloth.SetSelfAndInterCollisionIndices(Enumerable.Range(0,initial.Length).Select(i=>(uint)i).ToList());
                foreach (var surface in data.surfaces)
                    AddSkin(renderers.Single(r=>r.name==surface.name),surface);
            }
            catch { Dispose(); throw; }
        }
        static int Nearest(Vector3[] points,Vector3 target)
        {
            int found=-1;
            float best=1e-8f;
            for(int i=0;i<points.Length;++i)
            {
                float distance=(points[i]-target).sqrMagnitude;
                if(distance<best){best=distance;found=i;}
            }
            if(found<0)throw new InvalidDataException("Q cloth rest positions do not match the imported mesh: "+target.ToString("F5"));
            return found;
        }
        static BoneWeight Weights(Influence[] ws,Dictionary<string,int> indices)
        {
            var w = new BoneWeight();
            for(int i=0;i<ws.Length;++i)
            {
                int index=indices[ws[i].bone];float weight=ws[i].weight;
                switch(i)
                {
                    case 0:w.boneIndex0=index;w.weight0=weight;break;
                    case 1:w.boneIndex1=index;w.weight1=weight;break;
                    case 2:w.boneIndex2=index;w.weight2=weight;break;
                    case 3:w.boneIndex3=index;w.weight3=weight;break;
                    default:throw new InvalidDataException("Too many proxy skin weights.");
                }
            }
            return w;
        }
        void SyncBones()
        {
            var inv=Quaternion.Inverse(root.rotation);
            for(int i=0;i<sourceBones.Length;++i)
            {
                var t=sourceBones[i];
                simBones[i].SetLocalPositionAndRotation(root.InverseTransformPoint(t.position),inv*t.rotation);
            }
        }
        void AddSkin(SkinnedMeshRenderer renderer,Surface surface)
        {
            var original=renderer.sharedMesh;
            var vertices=original.vertices;
            if(vertices.Length!=surface.vertices.Length)throw new InvalidDataException("Q cloth vertex count: "+surface.name);
            var authored=surface.vertices.Select(v=>v.rest).ToArray();
            var nodeToRoot=root.worldToLocalMatrix*renderer.localToWorldMatrix;
            var mapping=new Binding[vertices.Length];
            for(int i=0;i<vertices.Length;++i)
            {
                var p=nodeToRoot.MultiplyPoint3x4(vertices[i]);
                int j=(authored[i]-p).sqrMagnitude<1e-10f ? i : Nearest(authored,p);
                mapping[i]=surface.vertices[j];
            }
            var mesh=UnityEngine.Object.Instantiate(original);
            mesh.MarkDynamic();
            var bones=renderer.bones;
            skins.Add(new Skin {renderer=renderer,original=original,mesh=mesh,bones=bones,bind=mesh.bindposes,
                matrices=new Matrix4x4[bones.Length],influences=mesh.boneWeights,rest=vertices,
                vertices=new Vector3[vertices.Length],map=mapping,
                posed=surface.name.StartsWith("Q.Sleeve",StringComparison.Ordinal)?new Vector3[vertices.Length]:null,
                restGap=headContact==null?null:mapping.Select(m=>headContact.RestClearance(m.rest)).ToArray()});
            renderer.sharedMesh=mesh;
        }
        // Submit the human pose after animation. Read back after Unity's cloth update.
        public void SetPose() => SyncBones();
        public void ClearMotion() { cloth.ClearTransformMotion(); prime=true; }

        public void Apply()
        {
            var solved=cloth.vertices;
            float max=0;
            for(int i=0;i<pose.Length;++i)pose[i]=simBones[i].localToWorldMatrix*bind[i];
            for(int i=0;i<rest.Length;++i)
            {
                var w=influences[i];var p=rest[i];
                var target=pose[w.boneIndex0].MultiplyPoint3x4(p)*w.weight0+
                    pose[w.boneIndex1].MultiplyPoint3x4(p)*w.weight1+pose[w.boneIndex2].MultiplyPoint3x4(p)*w.weight2+
                    pose[w.boneIndex3].MultiplyPoint3x4(p)*w.weight3;
                // PhysX can still return the previous step after teleports or a
                // discontinuous pose change. Pins and authored travel hold on render frames too.
                delta[i]=prime ? Vector3.zero : Vector3.ClampMagnitude(solved[particles[i]]-target,limits[i]);
                max=Mathf.Max(max,delta[i].sqrMagnitude);
            }
            LastDisplacement=Mathf.Sqrt(max);
            prime=false;
            var worldToRoot=root.worldToLocalMatrix;
            foreach(var skin in skins)
            {
                for(int i=0;i<skin.bones.Length;++i)
                    skin.matrices[i]=worldToRoot*skin.bones[i].localToWorldMatrix*skin.bind[i];
            }
            if(headContact!=null)
            {
                headContact.SetPose();
                Array.Copy(delta,nativeDelta,delta.Length);
                foreach(var skin in skins)if(skin.posed!=null)ResolveHead(skin);
                for(int i=0;i<delta.Length;++i)max=Mathf.Max(max,delta[i].sqrMagnitude);
                LastDisplacement=Mathf.Sqrt(max);
            }
            foreach(var skin in skins)
            {
                for(int i=0;i<skin.vertices.Length;++i)
                {
                    var m=skin.map[i];var offset=delta[m.a]*m.weights.x+delta[m.b]*m.weights.y+delta[m.c]*m.weights.z;
                    offset *= 1f - Mathf.Clamp01(m.seamPin);
                    var w=skin.influences[i];
                    // Invert the blended skin basis, not the inverse of one arbitrary bone.
                    var a=skin.matrices[w.boneIndex0];var b=skin.matrices[w.boneIndex1];
                    var c=skin.matrices[w.boneIndex2];var d=skin.matrices[w.boneIndex3];
                    Vector3 x=a.GetColumn(0)*w.weight0+b.GetColumn(0)*w.weight1+c.GetColumn(0)*w.weight2+d.GetColumn(0)*w.weight3;
                    Vector3 y=a.GetColumn(1)*w.weight0+b.GetColumn(1)*w.weight1+c.GetColumn(1)*w.weight2+d.GetColumn(1)*w.weight3;
                    Vector3 z=a.GetColumn(2)*w.weight0+b.GetColumn(2)*w.weight1+c.GetColumn(2)*w.weight2+d.GetColumn(2)*w.weight3;
                    var yz=Vector3.Cross(y,z);float det=Vector3.Dot(x,yz);
                    skin.vertices[i]=skin.rest[i]+(Mathf.Abs(det)<1e-8f ? Vector3.zero :
                        new Vector3(Vector3.Dot(yz,offset),Vector3.Dot(Vector3.Cross(z,x),offset),Vector3.Dot(Vector3.Cross(x,y),offset))/det);
                }
                skin.mesh.vertices=skin.vertices;
            }
        }
        // Distribute contact impulses from the visible fabric to its coarse triangle.
        // A pin has zero mobility; nearby vertices share the resulting proxy displacement.
        void ResolveHead(Skin skin)
        {
            for(int i=0;i<skin.posed.Length;++i)
            {
                var w=skin.influences[i];var p=skin.rest[i];
                skin.posed[i]=skin.matrices[w.boneIndex0].MultiplyPoint3x4(p)*w.weight0+
                    skin.matrices[w.boneIndex1].MultiplyPoint3x4(p)*w.weight1+
                    skin.matrices[w.boneIndex2].MultiplyPoint3x4(p)*w.weight2+
                    skin.matrices[w.boneIndex3].MultiplyPoint3x4(p)*w.weight3;
            }
            for(int pass=0;pass<3;++pass)
            for(int j=0;j<skin.posed.Length;++j)
            {
                int i=pass%2==0?j:skin.posed.Length-1-j;
                var m=skin.map[i];
                var w=m.weights;
                var correction=headContact.Correction(skin.posed[i]+delta[m.a]*w.x+delta[m.b]*w.y+delta[m.c]*w.z,skin.restGap[i]);
                if(correction.sqrMagnitude<1e-10f)continue;
                float a=w.x*limits[m.a],b=w.y*limits[m.b],c=w.z*limits[m.c];
                float inverseMass=a*w.x+b*w.y+c*w.z;
                if(inverseMass<.001f)continue;
                correction/=inverseMass;
                MoveNode(m.a,correction*a);MoveNode(m.b,correction*b);MoveNode(m.c,correction*c);
            }
        }
        void MoveNode(int i,Vector3 offset)
        {
            if(limits[i]<=0)return;
            delta[i]=nativeDelta[i]+Vector3.ClampMagnitude(delta[i]+offset-nativeDelta[i],2*limits[i]);
        }
        public void Dispose()
        {
            foreach(var s in skins)
            {
                if(s.renderer!=null)s.renderer.sharedMesh=s.original;
                if(s.mesh!=null)UnityEngine.Object.Destroy(s.mesh);
            }
            if(host!=null)UnityEngine.Object.Destroy(host);
            if(proxy!=null)UnityEngine.Object.Destroy(proxy);
        }
    }
}

