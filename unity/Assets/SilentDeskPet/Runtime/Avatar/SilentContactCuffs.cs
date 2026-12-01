using System;
using System.IO;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        struct Reach
        {
            public Vector3 upper, lower, palm;
            public float roll,drop,sweep,twist;
        }

        static float Gate(float low,float high,float v)
        {
            return Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(low,high,v));
        }

        static float Angle(Vector3 a, Vector3 b) { return 57.29578f*Mathf.Acos(Mathf.Clamp(Vector3.Dot(a.normalized,b.normalized),-1f,1f)); }

        static float Twist(Vector3 axis, Vector3 a, Vector3 b)
        {
            a -= axis*Vector3.Dot(a,axis);
            b -= axis*Vector3.Dot(b,axis);
            if (a.sqrMagnitude < .00001f || b.sqrMagnitude < .00001f) return 0f;
            return 57.29578f*Mathf.Atan2(Vector3.Dot(axis,Vector3.Cross(a,b)),Vector3.Dot(a,b));
        }

        static Vector3 SwingToward(Vector3 start, Vector3 goal, float degrees)
        {
            float angle = Angle(start,goal);
            return angle <= degrees ? goal : Vector3.Slerp(start,goal,degrees/angle).normalized;
        }

        Reach Retarget(Vector3 sourceUpper,Vector3 sourceLower,Vector3 sourcePalm,float wristHeight,float side)
        {
            var outward = Vector3.right*side;
            var down = Vector3.down;
            var front = Vector3.forward;
            // A short upper arm and the thick cuff leave little room beside a large head.
            // Keep the clavicle quiet as the upper arm drops. Bring bent forearms around
            // the front of the robe when a human-scale animation crosses the chest.
            float active = Gate(-.88f,.38f,wristHeight);
            float high = Gate(-.15f,.50f,wristHeight);
            var upperRest = (down + outward*.29f + front*.13f).normalized;
            var requested = sourceUpper;
            requested.x = side*Mathf.Max(.20f,requested.x*side);
            requested.y = Mathf.Min(requested.y,.11f);
            requested.z = Mathf.Clamp(requested.z,-.20f,.66f);
            var upper = Vector3.Slerp(upperRest, requested.normalized, .25f+.69f*active);
            upper = SwingToward(down,upper,Mathf.Lerp(28f,90f,active));

            float flex = Mathf.Clamp(Angle(sourceUpper,sourceLower),8f,Mathf.Lerp(76f,99f,high));
            var lowerRest = (down + outward*.18f + front*.27f).normalized;
            var lower = Vector3.Slerp(lowerRest,sourceLower, .39f+.57f*active);
            lower.x = side*Mathf.Max(Mathf.Lerp(-.04f,-.42f,high),side*lower.x);
            lower.z = Mathf.Max(Mathf.Lerp(.09f,.13f,active),lower.z);
            lower = SwingToward(upper,lower.normalized,flex);
            var palm = SwingToward(lower,sourcePalm,Mathf.Lerp(8f,16f,active));
            return new Reach { upper=upper,lower=lower,palm=palm,roll=high };
        }

        // Replace the spring-corrected axis by the bind axis before applying either
        // segment's swing. This avoids applying forearm roll twice through a spring parent.
        void Pose(Arm a, Reach pose, Quaternion body,float side,Camera camera, Quaternion clavicle)
        {
            a.Shoulder.rotation=clavicle;
            if (pose.sweep!=0f)
                a.Shoulder.rotation=Quaternion.AngleAxis(-side*pose.sweep,body*Vector3.up)*a.Shoulder.rotation;
            if (pose.drop!=0f)
            {
                // Lower the clavicle around its own socket if the hood occupies the
                // sleeve root during a deep bow. Rotating the humerus cannot move its root.
                var clavicleAxis=(a.Upper.position-a.Shoulder.position).normalized;
                var lowered=SwingToward(clavicleAxis,body*(pose.drop>0f ? Vector3.down : Vector3.up),Mathf.Abs(pose.drop));
                a.Shoulder.rotation=Quaternion.FromToRotation(clavicleAxis,lowered)*a.Shoulder.rotation;
            }
            var upperSwing = Quaternion.FromToRotation(a.upperAxis,pose.upper);
            var foreSwing = Quaternion.FromToRotation(upperSwing*a.lowerAxis,pose.lower)*upperSwing;
            var handSwing = Quaternion.FromToRotation(foreSwing*a.palmAxis,pose.palm)*foreSwing;
            var eye = Quaternion.Inverse(body)*(camera.orthographic ? -camera.transform.forward : (camera.transform.position-a.Hand.position).normalized);
            var neutralNormal = -side*Vector3.right;
            var desiredNormal = Vector3.Slerp(neutralNormal,eye,pose.roll);
            float turn = Mathf.Clamp(Twist(pose.palm,handSwing*a.palmNormal,desiredNormal),-75f,75f);
            // Most of a palm turn comes from pronation. The wrist remains in line with the forearm.
            var foreRoll = Quaternion.AngleAxis(turn*.73f,pose.lower);
            a.Upper.rotation = body*Quaternion.AngleAxis(pose.twist,pose.upper)*upperSwing*a.upperRest;
            a.Elbow.rotation = body*foreRoll*foreSwing*a.elbowRest;
            a.Hand.rotation = body*Quaternion.AngleAxis(turn,pose.palm)*handSwing*a.handRest;
        }

        static Reach Ease(Reach last, Reach target, float maxStep)
        {
            target.upper = SwingToward(last.upper,target.upper,maxStep);
            target.lower = SwingToward(last.lower,target.lower,maxStep*1.28f);
            target.palm = SwingToward(last.palm,target.palm,maxStep*1.3f);
            target.palm = SwingToward(target.lower,target.palm,16f);
            target.roll = Mathf.MoveTowards(last.roll,target.roll,maxStep/82f);
            target.drop = Mathf.MoveTowards(last.drop,target.drop,maxStep*.35f);
            target.sweep=Mathf.MoveTowards(last.sweep,target.sweep,maxStep*.40f);
            target.twist=Mathf.MoveTowards(last.twist,target.twist,maxStep);
            return target;
        }

        static Reach ClearRoute(Reach src, int trial, float side)
        {
            var away = Vector3.right*side;
            if (trial<=4)
            {
                var offset = trial==1 ? away*.16f : trial==2 ? Vector3.forward*.30f :
                    trial==3 ? away*.35f + Vector3.forward*.17f : away*.56f;
                src.upper = (src.upper + offset).normalized;
                src.lower = (src.lower + offset*.45f).normalized;
            }
            else if (trial<17)
            {
                int k=trial-5;
                float slope = k%4==0 ? .4f : k%4==1 ? .67f : k%4==2 ? .90f : 1.30f;
                float depth = k<4 ? .27f : k<8 ? .73f : -.12f;
                src.upper = (Vector3.down + away*slope+Vector3.forward*depth).normalized;
                src.lower = (Vector3.down + away*(slope*.54f) + Vector3.forward*(depth+.22f)).normalized;
                src.roll=0f;
            }
            else if (trial<33)
            {
                // A raised knee or a deep bow can close the space below both shoulders.
                // Reach beside the silhouette, using different depths around the hood.
                int k=trial-17;
                float rise = k%4==0 ? -.60f : k%4==1 ? -.20f : k%4==2 ? .12f : .42f;
                float depth = k/4==0 ? .58f : k/4==1 ? -.50f : k/4==2 ? 1.20f : -1.10f;
                src.upper=(away+Vector3.up*rise+Vector3.forward*depth).normalized;
                src.lower=(away*.72f+Vector3.up*(rise-.30f)+Vector3.forward*(depth+.20f)).normalized;
                src.roll=0f;
            }
            else if (trial<49)
            {
                int k=trial-33;
                src.drop=(k/4+1)*6f;
                if (k%4!=0)
                {
                    float slope=k%4==1 ? .32f : k%4==2 ? .64f : .93f;
                    float depth=k%4==3 ? -.12f : .28f;
                    src.upper=(away*slope+Vector3.down+Vector3.forward*depth).normalized;
                    src.lower=(away*slope*.65f+Vector3.down+Vector3.forward*(depth+.20f)).normalized;
                    src.roll=0f;
                }
            }
            else if (trial<61)
            {
                // Rest the arm above the folded robe when the outside and lower
                // sides of the shoulder are both occupied in a sitting pose.
                int k=trial-49;
                float yaw=(k%3==0 ? 0f : k%3==1 ? 32f : -32f)*.0174533f;
                float elevation=(k<9 ? 28f : 12f)*.0174533f;
                src.upper=away*(Mathf.Cos(elevation)*Mathf.Cos(yaw))+
                    Vector3.up*Mathf.Sin(elevation)+Vector3.forward*(Mathf.Cos(elevation)*Mathf.Sin(yaw));
                src.lower=(src.upper-Vector3.up*.30f+Vector3.forward*.16f).normalized;
                src.palm=src.lower; src.roll=0f; src.drop=0f; src.twist=0f;
                src.sweep=k<3 || k>=9 ? 0f : k<6 ? -18f : 18f;
            }
            else if(trial>=111)
            {
                // Clear the upper lining above a folded torso, or lower the shoulder
                // and reach beside the high hem when a raised knee blocks the cuff.
                bool high=trial==111;
                src.upper=high ? (away*.616f+Vector3.up*.788f).normalized :
                    (away*.567f+Vector3.down*.743f+Vector3.forward*.355f).normalized;
                src.lower=(src.upper+Vector3.down*.30f+Vector3.forward*.16f).normalized;
                src.palm=src.lower;src.roll=0;src.sweep=0;src.twist=0;
                src.drop=high ? -10f : 24f;
            }
            else
            {
                // At the peak of a seated or curled-up pose, the folded robe may rise
                // level with the shoulder. Slide the shoulder girdle around the torso
                // on the clavicle, instead of lifting the shoulder or twisting the wrist.
                int k=trial-61;
                int layer=k/12, direction=k%4;
                src.sweep=(k%12<4 ? 1f : k%12<8 ? -1f : .40f)*(9f+layer*6f);
                src.drop=direction==0 ? 0f : direction==1 ? 7f : direction==2 ? -4f : 15f;
                src.twist=(k%3-1)*side*(12f+3f*layer);
                float depth=direction==0 ? .9f : direction==1 ? -.78f : direction==2 ? .36f : -.20f;
                float slope=k%3==0 ? .42f : k%3==1 ? .82f : 1.40f;
                src.upper=(away*slope+Vector3.down*.76f+Vector3.forward*depth).normalized;
                src.lower=(away*slope*.7f+Vector3.down*.80f+Vector3.forward*(depth+.31f)).normalized;
                src.roll=0f;
            }
            src.palm = SwingToward(src.lower,src.palm,12f);
            return src;
        }

        static readonly Vector3[] capDirections = {
            Vector3.down,Vector3.right,Vector3.forward,Vector3.back,Vector3.up,Vector3.left,
            new Vector3(.7f,-.7f,0),new Vector3(0,-.7f,.7f),new Vector3(0,-.7f,-.7f)
        };
        void BindSleeveLinings(SkinnedMeshRenderer renderer,int[][] sleeves)
        {
            // In the source, the inner sleeve fold and the torso share the chest bone.
            // Give that fold its own rest-identical binding on the private runtime mesh.
            var mesh=renderer.sharedMesh;
            if(mesh!=hemInstance || mesh==null)return;
            for(int side=0;side<arms.Length;side++)
            {
                var arm=arms[side];
                string name="Silent sleeve lining "+(side==0?"R":"L");
                if(arm.lining!=null && arm.lining.parent!=chest) Destroy(arm.lining.gameObject);
                int slot=BoneIndex(name);
                if(slot>=0) {arm.lining=bones[slot];continue;}
                slot=bones.Length;
                var lining=new GameObject(name).transform;
                lining.SetParent(chest,false);
                arm.lining=lining;
                Array.Resize(ref bones,slot+1);bones[slot]=lining;
                Array.Resize(ref bind,slot+1);bind[slot]=bind[chestIndex];
                var sleeve=new System.Collections.Generic.HashSet<Vector3>();
                foreach(int id in sleeves[side]) sleeve.Add(verts[id]);
                for(int i=0;i<weights.Length;i++) if(sleeve.Contains(verts[i]))
                {
                    var w=weights[i];
                    if(w.weight0>0 && w.boneIndex0==chestIndex) w.boneIndex0=slot;
                    if(w.weight1>0 && w.boneIndex1==chestIndex) w.boneIndex1=slot;
                    if(w.weight2>0 && w.boneIndex2==chestIndex) w.boneIndex2=slot;
                    if(w.weight3>0 && w.boneIndex3==chestIndex) w.boneIndex3=slot;
                    weights[i]=w;
                }
            }
            renderer.bones=bones;mesh.bindposes=bind;mesh.boneWeights=weights;
            matrices=new Matrix4x4[bones.Length];matrixStamp=new int[bones.Length];
            foreach(var arm in arms)
                for(int k=8;k<=10;k++)arm.surfaces[k].PrepareBounds(this,arm.Shoulder);
        }
        void OffsetCap(Arm arm,Vector3 shift,bool lining=false)
        {
            for(int i=0;i<arm.sleeveCap.Length;i++)
            {
                var bone=arm.sleeveCap[i];
                bone.localPosition=arm.capSource[i];
                if(!lining && shift.sqrMagnitude>0) bone.position+=shift;
                arm.capDrawn[i]=bone.localPosition;
            }
            if(arm.lining!=null)
            {
                arm.lining.localPosition=Vector3.zero;
                if(lining) arm.lining.position+=shift;
            }
            arm.capMoved=shift.sqrMagnitude>0;
            stamp++;
        }
        bool ReleaseCap(Arm arm,Quaternion body,float side)
        {
            if(arm.sleeveCap.Length==0) return false;
            float size=skin.transform.TransformVector(Vector3.up).magnitude;
            // The folded edge is anchored to the chest. Move the upper cloth band
            // a few millimetres until the outside of the sleeve clears this lining.
            int group=capDirections.Length*3;
            for(int i=-1;i<(arm.lining==null?group:group*2);i++)
            {
                var shift=arm.lastCapShift;
                bool lining=i<0 ? arm.lastShiftLining : i>=group;
                if(i<0 && shift.sqrMagnitude<1e-12f) continue;
                if(i>=0)
                {
                    int index=i%group;
                    shift=capDirections[index%capDirections.Length]*(index<9?.0018f:index<18?.0040f:.0075f);
                    shift.x*=side;
                }
                OffsetCap(arm,body*shift*size,lining);
                arm.surfaces[10].Update(this,stamp);
                if(arm.surfaces[10].SelfHits(1)==0 && Hits(arm,1)==0)
                { arm.lastCapShift=shift;arm.lastShiftLining=lining;return true; }
            }
            OffsetCap(arm,Vector3.zero);
            return false;
        }

        static Reach Transport(Reach last,Reach oldRequest,Reach request,float limit)
        {
            // Carry the last collision-free correction with the authored movement.
            // Ease it back towards the native request as the obstruction clears.
            var next=last;
            next.upper=Quaternion.FromToRotation(oldRequest.upper,request.upper)*last.upper;
            next.lower=Quaternion.FromToRotation(oldRequest.lower,request.lower)*last.lower;
            next.palm=Quaternion.FromToRotation(oldRequest.palm,request.palm)*last.palm;
            next.roll=Mathf.Clamp01(last.roll+request.roll-oldRequest.roll);
            float release=Mathf.Min(limit*.11f,2.5f);
            next=Ease(next,request,release);
            return Ease(last,next,limit);
        }

        void Solve(Arm a, Quaternion body,float side,Camera camera)
        {
            for (int k=0;k<a.joints.Length;k++) a.joints[k].source = a.joints[k].node.localRotation;
            for(int k=0;k<a.sleeveCap.Length;k++) a.capSource[k]=a.sleeveCap[k].localPosition;
            var invBody = Quaternion.Inverse(body);
            var upper = a.Elbow.position-a.Upper.position;
            var lower = a.Hand.position-a.Elbow.position;
            float h = (invBody*(upper+lower)).y/Mathf.Max(.001f,upper.magnitude+lower.magnitude);
            var rawPalm = invBody*(a.knuckle.position-a.Hand.position).normalized;
            var requested = Retarget(invBody*upper.normalized,invBody*lower.normalized,rawPalm,h,side);
            for (int k=4; k<a.joints.Length; k++) a.joints[k].node.localRotation = a.joints[k].rest;
            var clavicle = Quaternion.Slerp(body*a.shoulderRest,a.Shoulder.rotation,.10f+.17f*requested.roll);
            var last = new Reach { upper=a.lastUpper,lower=a.lastLower,palm=a.lastPalm,roll=a.lastRoll,drop=a.lastDrop,sweep=a.lastSweep,twist=a.lastTwist };
            float limit = Mathf.Clamp(260f*Time.unscaledDeltaTime,2.5f,32f);
            var rawRequest=requested;
            bool carry=a.tracked && a.corrected && Vector3.Dot(a.previousRequest.upper,requested.upper)>.75f
                && Vector3.Dot(a.previousRequest.lower,requested.lower)>.55f;
            var predicted=carry ? Transport(last,a.previousRequest,requested,limit) : requested;
            if (a.tracked) requested=Ease(last,requested,limit);
            bool releaseFrame=(Time.frameCount+(side>0 ? 3 : 0))%9==0;
            int bestHits=4096;
            int selectedRoute=0;
            var winner=requested;
            int trial=0;
            for (;trial<114;trial++)
            {
                int route=0;
                Reach candidate;
                bool useCap=false;
                if (trial==0)
                {
                    candidate=carry && !releaseFrame ? predicted : requested;
                    useCap=carry && !releaseFrame;
                }
                else if (trial==1 && carry)
                {
                    candidate=releaseFrame ? predicted : last;
                    useCap=true;
                }
                else if (trial==2 && carry)
                {
                    candidate=requested;
                    route=a.clearRoute;
                    if(route>0) candidate=ClearRoute(candidate,route,side);
                    useCap=true;
                }
                else if (trial==3 && a.tracked) { candidate=last; useCap=true; }
                else
                {
                    if(trial<4) continue;
                    route=trial-3;
                    candidate=ClearRoute(requested,route,side);
                    if(a.tracked && route<4) candidate=Ease(last,candidate,limit);
                }
                Pose(a,candidate,body,side,camera,clavicle);
                stamp++;
                if(useCap && a.lastCapShift.sqrMagnitude>1e-12f)
                    OffsetCap(a,body*a.lastCapShift*skin.transform.TransformVector(Vector3.up).magnitude,a.lastShiftLining);
                int hits=Hits(a,1);
                if(hits==1 && bestHits>1) hits=a.surfaces[10].SelfHits(Mathf.Min(63,bestHits));
                if(hits<bestHits || trial==0)
                {
                    bestHits=hits;
                    winner=candidate;
                    selectedRoute=route==0 && carry && useCap ? a.clearRoute : route;
                }
                if(hits==0) break;
                if(a.capMoved) OffsetCap(a,Vector3.zero);
            }
            if(bestHits>0)
            {
                // A transition can leave the previous safe cuff position on the
                // opposite side of a fold. Check both sides of that fold before
                // releasing the cloth lining independently from the chest.
                var preferred=winner;
                int lowest=4097;
                for(int fallback=0;fallback<4;fallback++)
                {
                    int route=fallback<2?0:109+fallback;
                    var pose=fallback==0 ? preferred : fallback==1 ? rawRequest : ClearRoute(rawRequest,route,side);
                    Pose(a,pose,body,side,camera,clavicle);stamp++;
                    int count=Hits(a,Mathf.Min(4096,Mathf.Max(64,lowest)));
                    if(count<64 && count>0 && ReleaseCap(a,body,side)) count=0;
                    if(count<lowest) {lowest=count;winner=pose;if(fallback!=0)selectedRoute=route;}
                    if(count==0) break;
                }
                bestHits=lowest;
                if(bestHits>0) {Pose(a,winner,body,side,camera,clavicle);stamp++;bestHits=Hits(a,4096);}
            }
            if(!a.capMoved) a.lastCapShift=Vector3.zero;
            a.clearRoute=selectedRoute;
            a.previousRequest=rawRequest;
            a.corrected=Vector3.Dot(winner.upper,requested.upper)<.99995f ||
                Vector3.Dot(winner.lower,requested.lower)<.99995f || a.capMoved || selectedRoute>0;
            for (int k=0;k<a.joints.Length;k++) a.joints[k].drawn = a.joints[k].node.localRotation;
            a.lastUpper=winner.upper; a.lastLower=winner.lower; a.lastPalm=winner.palm; a.lastRoll=winner.roll; a.lastDrop=winner.drop; a.lastSweep=winner.sweep; a.lastTwist=winner.twist;
            a.drawn=a.tracked=true;
#if MATE_MESH_PROBE
            WriteFit(side,h,trial,bestHits,winner,requested);
#endif
        }
#if MATE_MESH_PROBE
        static string fitTrace;
        static StreamWriter fitWriter;
        static void WriteFit(float side,float h,int trial,int hits,Reach pose,Reach requested)
        {
            if (fitTrace==null)
            {
                var args=Environment.GetCommandLineArgs();
                int i=Array.IndexOf(args,"--silent-bake");
                fitTrace=i<0||i+1>=args.Length ? "" : Path.Combine(args[i+1],"arm-fit.tsv");
            }
            if (fitTrace.Length==0) return;
            if (fitWriter==null) fitWriter=new StreamWriter(new FileStream(fitTrace,FileMode.Append,FileAccess.Write,FileShare.ReadWrite));
            fitWriter.Write(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0}\t{1}\t{2:F3}\t{3}\t{4}\t{5:F2}\t{6:F2}\t{7:F2}\n",Time.frameCount,side,h,trial,hits,
                Angle(pose.upper,Vector3.down),Angle(pose.upper,pose.lower),Angle(pose.upper,requested.upper)));
            if ((Time.frameCount&31)==0) fitWriter.Flush();
        }
#endif
    }
}
