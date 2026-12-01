using System;
using System.IO;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    [DefaultExecutionOrder(31000)]
    public sealed partial class SilentContactSolver : MonoBehaviour
    {
        Animator avatar;
        SkinnedMeshRenderer skin;
        Transform chest;
        Transform[] bones;
        Matrix4x4[] bind, matrices;
        BoneWeight[] weights;
        Vector3[] verts, points;
        Vector3[][] morphs;
        bool[] morphedVertex;
        float[] morphWeight, morphMaximum;
        bool morphActive, extrapolatedMorph;
        Vector3[] morphLow,morphHigh;
        int chestIndex;
        int[] pointStamp, matrixStamp;
        int stamp, frameStamp, lastFrame = -1;
        Matrix4x4 worldToMesh;
        Mesh rejected;
        ContactTree legs;
        readonly Arm[] arms = {new Arm(), new Arm()};

        struct Joint
        {
            public Transform node;
            public Quaternion rest, source, drawn;
        }

        sealed class Arm
        {
            public Joint[] joints;
            public Transform knuckle;
            public Transform[] sleeveCap;
            public Transform lining;
            public Vector3[] capSource, capDrawn;
            public Vector3 lastCapShift;
            public bool capMoved, lastShiftLining;
            public Vector3 upperAxis, lowerAxis, palmAxis, palmNormal;
            public Quaternion shoulderRest, upperRest, elbowRest, handRest;
            public ContactTree[] surfaces;
            public bool[] moving;
            public bool drawn, tracked, corrected;
            public Reach previousRequest;
            public int clearRoute;
            public Vector3 lastUpper, lastLower, lastPalm;
            public float lastRoll, lastDrop, lastSweep, lastTwist;
            public Transform Shoulder { get { return joints[0].node; } }
            public Transform Upper { get { return joints[1].node; } }
            public Transform Elbow { get { return joints[2].node; } }
            public Transform Hand { get { return joints[3].node; } }
        }

        public bool IsBound => avatar != null && skin != null;
        public static void ValidateTopology(Mesh mesh)
        {
            if(mesh==null)throw new ArgumentNullException(nameof(mesh));
            var rest=mesh.vertices;var tri=mesh.triangles;uint hash=2166136261u;
            foreach(int id in tri)hash=unchecked((hash^(uint)id)*16777619u);
            using(var reader=new BinaryReader(ContactGeometry.Open("SilentArmSurfacesFinal")))
            {
                int magic=reader.ReadInt32(),vertices=reader.ReadInt32(),indices=reader.ReadInt32();
                uint expectedIndices=reader.ReadUInt32(),expectedPositions=reader.ReadUInt32(),positions=HashPositions(rest);
                if(magic!=0x53415235||vertices!=rest.Length||indices!=tri.Length||expectedIndices!=hash||expectedPositions!=positions)
                    throw new InvalidOperationException("Fixed avatar/contact geometry mismatch for "+mesh.name+
                        ": actual vertices="+rest.Length+", indices="+tri.Length+", indexFNV="+hash+", positionFNV="+positions+
                        "; expected vertices="+vertices+", indices="+indices+", indexFNV="+expectedIndices+", positionFNV="+expectedPositions+".");
            }
        }
        public bool Bind(Animator model)
        {
            if (IsBound) throw new InvalidOperationException("The contact context is already bound to a character.");
            return TryBind(model);
        }
        public void BeforePose() { Restore(); }
        public void AfterPose(Camera camera) { BeforeCamera(camera); }
        void OnDisable() { Restore(); }
        void OnDestroy()
        {
            Restore();
            if (hemRenderer != null && hemInstance != null)
            {
                hemRenderer.sharedMesh = hemOriginal;
                hemRenderer.bones = hemOriginalBones;
                Destroy(hemInstance);
            }
            if (hemDrivers != null) foreach (var driver in hemDrivers)
                if (driver.carrier != null) Destroy(driver.carrier.gameObject);
            foreach (var arm in arms) if (arm.lining != null) Destroy(arm.lining.gameObject);
        }

        void Restore()
        {
            RestoreBraid();
            RestoreLegSeparation();
            RestoreFeet();
            RestoreUpperBody();
            foreach (var arm in arms)
            {
                if (!arm.drawn) continue;
                if (arm.capMoved)
                {
                    if(arm.lining!=null) arm.lining.localPosition=Vector3.zero;
                    for (int k=0; k<arm.sleeveCap.Length; k++)
                        if (arm.sleeveCap[k]!=null && (arm.sleeveCap[k].localPosition-arm.capDrawn[k]).sqrMagnitude<1e-10f)
                            arm.sleeveCap[k].localPosition=arm.capSource[k];
                    arm.capMoved=false;
                }
                foreach (var joint in arm.joints)
                    if (joint.node != null && Mathf.Abs(Quaternion.Dot(joint.node.localRotation, joint.drawn)) > .999999f)
                        joint.node.localRotation = joint.source;
                arm.drawn = false;
            }
        }

        static uint HashPositions(Vector3[] positions)
        {
            var coords = new float[positions.Length * 3];
            for (int i = 0; i < positions.Length; i++)
            {
                coords[i*3] = positions[i].x;
                coords[i*3+1] = positions[i].y;
                coords[i*3+2] = positions[i].z;
            }
            var words = new uint[coords.Length];
            Buffer.BlockCopy(coords, 0, words, 0, words.Length * 4);
            uint hash = 2166136261u;
            for (int i = 0; i < words.Length; i++)
                hash = unchecked((hash ^ (coords[i] == 0f ? 0u : words[i])) * 16777619u);
            return hash;
        }

        bool TryBind(Animator model)
        {
            if (model == null || !model.isHuman || !model.gameObject.activeInHierarchy) return false;
            SkinnedMeshRenderer renderer = null;
            foreach (var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (r.name.StartsWith("Silent", StringComparison.OrdinalIgnoreCase) &&
                    r.name.IndexOf("Character", StringComparison.OrdinalIgnoreCase) >= 0) renderer = r;
            if (renderer == null || renderer.sharedMesh == null || renderer.sharedMesh == rejected) return false;
            Mesh mesh = renderer.sharedMesh;
            var boneList = renderer.bones;
            if (Array.Find(boneList, t => t != null && t.name == "Surface Middle2.R") == null) return false;
            var tri = mesh.triangles;
            var rest = mesh.vertices;
            uint hash = 2166136261u;
            foreach (int id in tri) hash = unchecked((hash ^ (uint)id) * 16777619u);
            using (var stream = ContactGeometry.Open("SilentArmSurfacesFinal"))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadInt32() != 0x53415235 || reader.ReadInt32() != rest.Length ||
                    reader.ReadInt32() != tri.Length || reader.ReadUInt32() != hash || reader.ReadUInt32() != HashPositions(rest))
                {
                    rejected = mesh;
                    throw new InvalidOperationException("Silent v011 contact geometry does not match the imported mesh; check vertex order and importer settings.");
                }
                bones = boneList;
                weights = mesh.boneWeights;
                CacheMorphs(mesh);
                bind = mesh.bindposes;
                verts = rest;
                points = new Vector3[rest.Length];
                matrices = new Matrix4x4[bones.Length];
                pointStamp = new int[points.Length];
                matrixStamp = new int[matrices.Length];
                chest = Array.Find(bones, t => t != null && t.name == "Chest");
                if (chest == null) return false;
                chestIndex = Array.IndexOf(bones,chest);
                var robeSurfaces = new int[arms.Length][];
                var sleeves = new int[arms.Length][];
                for (int i = 0; i < arms.Length; i++)
                {
                    var regions = new int[15][];
                    for (int j = 0; j < regions.Length; j++)
                    {
                        regions[j] = ContactGeometry.ReadIndices(reader, "SilentArmSurfacesFinal");
                    }
                    robeSurfaces[i] = regions[2];
                    sleeves[i] = regions[10];
                    BindArm(arms[i], i == 0 ? ".R" : ".L", regions);
                }
                legs = null;
                if (stream.Position < stream.Length)
                {
                    var legTriangles = ContactGeometry.ReadIndices(reader, "SilentArmSurfacesFinal");
                    BindLegSeparation(legTriangles);
                    if (stream.Position < stream.Length) ReadUpperSurfaces(reader,rest);
                    BindHem(renderer,robeSurfaces[0],robeSurfaces[1],legTriangles);
                    BindSleeveLinings(renderer,sleeves);
                    legs = new ContactTree(legTriangles,verts);
                    legs.PrepareBounds(this,arms[0].Shoulder);
                }
            }
            avatar = model;
            skin = renderer;
            BindFeet();
            BindBraid(model);
            lastFrame = -1;
            Debug.Log("Silent arm controller: loaded fitted shoulder, wrist and contact geometry.");
            return true;
        }

        int BoneIndex(string name) { return Array.FindIndex(bones, t => t != null && t.name == name); }
        Vector3 BindPosition(int index) { return bind[index].inverse.MultiplyPoint3x4(Vector3.zero); }

        void BindArm(Arm arm, string side, int[][] regions)
        {
            var ids = new System.Collections.Generic.List<int>();
            foreach (string name in new[] {"Shoulder","UpperArm","Forearm","Hand","SleeveClear","WristGuard",
                                            "PalmClear","ClothCuff","CuffStrapClear","ShoulderStrapClear","PalmEdge"})
            {
                int i = BoneIndex(name+side);
                if (i >= 0) ids.Add(i);
            }
            arm.joints = new Joint[ids.Count];
            for (int i=0; i<ids.Count; i++)
            {
                int k = ids[i], parent = Array.IndexOf(bones, bones[k].parent);
                arm.joints[i] = new Joint { node = bones[k], rest = parent < 0 ? bones[k].localRotation :
                    (bind[parent]*bind[k].inverse).rotation };
            }
            arm.shoulderRest = bind[ids[0]].inverse.rotation;
            arm.upperRest = bind[ids[1]].inverse.rotation;
            arm.elbowRest = bind[ids[2]].inverse.rotation;
            arm.handRest = bind[ids[3]].inverse.rotation;
            arm.upperAxis = (BindPosition(ids[2])-BindPosition(ids[1])).normalized;
            arm.lowerAxis = (BindPosition(ids[3])-BindPosition(ids[2])).normalized;
            // The metacarpal direction is stable when a greeting curls the fingertips.
            int knuckle = BoneIndex("Surface Middle1"+side);
            arm.knuckle = bones[knuckle];
            string upperCloth = "SleeveFabric"+side+".Upper.";
            arm.sleeveCap=Array.FindAll(bones,t=>t!=null && t.name.StartsWith(upperCloth,StringComparison.Ordinal));
            arm.capSource=new Vector3[arm.sleeveCap.Length];
            arm.capDrawn=new Vector3[arm.sleeveCap.Length];
            arm.lastCapShift=Vector3.zero;
            arm.lastShiftLining=false;
            arm.capMoved=false;
            arm.palmAxis = (BindPosition(knuckle)-BindPosition(ids[3])).normalized;
            Vector3 normal = Vector3.zero;
            var patch = regions[11];
            for (int k=0; k<patch.Length; k+=3)
                normal += Vector3.Cross(verts[patch[k+1]]-verts[patch[k]], verts[patch[k+2]]-verts[patch[k]]);
            arm.palmNormal = normal.normalized;
            arm.surfaces = new ContactTree[11];
            arm.moving = new bool[11];
            for (int k=2; k<=10; k++)
            {
                var tree = arm.surfaces[k] = new ContactTree(regions[k], verts);
                arm.moving[k] = tree.PrepareBounds(this,arm.Shoulder);
            }
            arm.corrected=false; arm.clearRoute=0;
            arm.tracked = arm.drawn = false;
        }

        void CacheMorphs(Mesh mesh)
        {
            morphs = new Vector3[mesh.blendShapeCount][];
            morphWeight = new float[morphs.Length];
            morphMaximum = new float[morphs.Length];
            morphedVertex = new bool[mesh.vertexCount];
            morphLow=new Vector3[mesh.vertexCount]; morphHigh=new Vector3[mesh.vertexCount];
            for (int i=0; i<morphs.Length; i++)
            {
                int last = mesh.GetBlendShapeFrameCount(i)-1;
                if (last < 0) continue;
                morphs[i] = new Vector3[mesh.vertexCount];
                mesh.GetBlendShapeFrameVertices(i,last,morphs[i],null,null);
                morphMaximum[i] = Mathf.Max(.0001f,mesh.GetBlendShapeFrameWeight(i,last));
                for (int k=0; k<morphedVertex.Length; k++)
                    if (morphs[i][k].sqrMagnitude > 1e-12f)
                    {
                        morphedVertex[k]=true;
                        morphLow[k]+=Vector3.Min(Vector3.zero,morphs[i][k]);
                        morphHigh[k]+=Vector3.Max(Vector3.zero,morphs[i][k]);
                    }
            }
        }

        Matrix4x4 SkinMatrix(int i)
        {
            if (matrixStamp[i] != stamp)
            {
                matrixStamp[i] = stamp;
                matrices[i] = worldToMesh * bones[i].localToWorldMatrix * bind[i];
            }
            return matrices[i];
        }

        Vector3 Point(int id)
        {
            if (id>=verts.Length) return BraidPoint(id-verts.Length);
            if (pointStamp[id] == stamp) return points[id];
            var w = weights[id];
            var p = verts[id];
            if (morphActive && morphedVertex[id])
                for (int shape=0; shape<morphs.Length; shape++)
                    if (morphWeight[shape] != 0f) p += morphs[shape][id]*morphWeight[shape];
            var q = SkinMatrix(w.boneIndex0).MultiplyPoint3x4(p)*w.weight0;
            if (w.weight1>0) q += SkinMatrix(w.boneIndex1).MultiplyPoint3x4(p)*w.weight1;
            if (w.weight2>0) q += SkinMatrix(w.boneIndex2).MultiplyPoint3x4(p)*w.weight2;
            if (w.weight3>0) q += SkinMatrix(w.boneIndex3).MultiplyPoint3x4(p)*w.weight3;
            pointStamp[id] = stamp;
            return points[id] = q;
        }

        int PairHits(ContactTree first,int firstRevision,ContactTree second,int secondRevision,int limit)
        {
            if(!first.BroadHits(this,firstRevision,second,secondRevision)) return 0;
            first.Update(this,firstRevision);
            second.Update(this,secondRevision);
            return first.Hits(second,limit);
        }
        int Hits(Arm a, int limit)
        {
            var g=a.surfaces;
            // Test the whole wrist and palm, including the wrap, against body, head,
            // hair, costume and the opposite arm. Only overlapping broad bounds need refitting.
            int hits=0, allowed=(limit+63)/64;
            for(int k=2;k<=6;k++)
            {
                int revision=a.moving[k]? stamp : frameStamp;
                hits+=PairHits(g[k],revision,g[8],stamp,allowed-hits);
                if(hits>=allowed)return 64*hits;
                hits+=PairHits(g[k],revision,g[k==6?10:9],stamp,allowed-hits);
                if(hits>=allowed)return 64*hits;
            }
            hits+=PairHits(g[10],stamp,g[8],stamp,allowed-hits);
            if(hits>=allowed)return 64*hits;
            if(legs!=null)
            {
                hits+=PairHits(legs,frameStamp,g[8],stamp,allowed-hits);
                if(hits>=allowed)return 64*hits;
                hits+=PairHits(legs,frameStamp,g[9],stamp,allowed-hits);
                if(hits>=allowed)return 64*hits;
            }
            if (a==arms[1] && arms[0].drawn)
            {
                var other=arms[0].surfaces;
                foreach(int k in oppositeSurfaces)
                {
                    hits+=PairHits(other[k],frameStamp,g[8],stamp,allowed-hits);
                    if(hits>=allowed)return 64*hits;
                    hits+=PairHits(other[k],frameStamp,g[9],stamp,allowed-hits);
                    if(hits>=allowed)return 64*hits;
                }
            }
            g[10].Update(this,stamp);
            return hits*64+g[10].SelfHits(Mathf.Min(63,limit-hits*64));
        }

        static readonly int[] oppositeSurfaces = {8,9};

        void BeforeCamera(Camera camera)
        {
            if (camera == null || camera != Camera.main ||
                skin == null || !skin.gameObject.activeInHierarchy) return;
            lastFrame = Time.frameCount;
            frameStamp = ++stamp;
            worldToMesh = skin.transform.worldToLocalMatrix;
            morphActive = false; extrapolatedMorph=false;
            for (int shape=0; shape<morphs.Length; shape++)
            {
                morphWeight[shape] = morphs[shape]==null ? 0f : skin.GetBlendShapeWeight(shape)/morphMaximum[shape];
                morphActive |= morphWeight[shape] != 0f;
                extrapolatedMorph |= morphWeight[shape]<0f || morphWeight[shape]>1.00001f;
            }
#if MATE_FIT_TIMING
            var timing=System.Diagnostics.Stopwatch.StartNew();
#endif
            FitFeet();
#if MATE_FIT_TIMING
            double p0=timing.Elapsed.TotalMilliseconds;
#endif
            FitLegSeparation();
#if MATE_FIT_TIMING
            double p1=timing.Elapsed.TotalMilliseconds;
#endif
            FitHem();
#if MATE_FIT_TIMING
            double p2=timing.Elapsed.TotalMilliseconds;
#endif
            FitUpperBody();
#if MATE_FIT_TIMING
            double p3=timing.Elapsed.TotalMilliseconds;
#endif
            frameStamp=stamp;
            var body = chest.rotation * bind[chestIndex].rotation;
            for (int j=0; j<arms.Length; j++) Solve(arms[j],body, j==0 ? 1f : -1f, camera);
#if MATE_FIT_TIMING
            double p4=timing.Elapsed.TotalMilliseconds;
#endif
            FitBraid();
#if MATE_FIT_TIMING
            RecordFitTiming(p0,p1-p0,p2-p1,p3-p2,p4-p3,timing.Elapsed.TotalMilliseconds-p4);
#endif
        }
#if MATE_FIT_TIMING
        System.IO.StreamWriter timeLog;
        void RecordFitTiming(double feet,double legs,double hem,double upper,double armsTime,double braid)
        {
            if(timeLog==null)
            {
                var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,"--fit-output");
                if(i<0)return;
                timeLog=new System.IO.StreamWriter(System.IO.Path.Combine(args[i+1],"solver.csv")) {AutoFlush=true};
                timeLog.WriteLine("frame,feet,legs,hem,upper,arms,braid");
            }
            timeLog.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0},{1:F4},{2:F4},{3:F4},{4:F4},{5:F4},{6:F4}",Time.frameCount,feet,legs,hem,upper,armsTime,braid));
        }
#endif
    }
}
