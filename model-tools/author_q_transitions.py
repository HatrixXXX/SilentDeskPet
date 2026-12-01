"""Author the Q rig's support changes and derive desktop travel from its planted soles."""
import argparse
import hashlib
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation
from scipy.ndimage import gaussian_filter1d

from q_model_io import Vrm, Surface, load_json, save_json


def smooth(x):
    x = np.clip(x, 0., 1.)
    return x*x*(3-2*x)


def window(t, a, b):
    return float(smooth((t-a)/(b-a)))


def unit(v):
    return v / max(1e-9, np.linalg.norm(v))


def align(source, target):
    a, b = unit(source), unit(target)
    cross = np.cross(a, b)
    return Rotation.from_rotvec(unit(cross) * np.arctan2(np.linalg.norm(cross), np.dot(a, b)))


class Rig:
    def __init__(self, model, bones):
        vrm = Vrm(model)
        self.bones = bones
        self.index = {n: i for i, n in enumerate(bones)}
        parents = {j:i for i,node in enumerate(vrm.nodes) for j in node.get("children", [])}
        reflect = np.diag([-1.,1.,1.,1.])
        world = {}
        def bind(i):
            if i not in world:
                node = vrm.nodes[i]
                m = np.eye(4)
                if "matrix" in node:
                    m = np.array(node["matrix"]).reshape(4,4).T
                else:
                    m[:3,:3] = Rotation.from_quat(node.get("rotation",[0,0,0,1])).as_matrix() @ np.diag(node.get("scale",[1]*3))
                    m[:3,3] = node.get("translation",[0]*3)
                world[i] = (bind(parents[i]) if i in parents else np.eye(4)) @ reflect @ m @ reflect
            return world[i]
        self.rest = np.stack([bind(vrm.index[n]) for n in bones])
        self.parents = [self.index.get(vrm.nodes[parents[vrm.index[n]]]["name"], -1) if vrm.index[n] in parents else -1 for n in bones]
        root_parent = parents.get(vrm.index[bones[0]])
        self.root = bind(root_parent) if root_parent is not None else np.eye(4)
        assert np.allclose(self.root, np.eye(4), atol=1e-5)
        body = Surface(vrm,"Q.Body")
        self.offset = {}
        for side in ("L","R"):
            n = "Foot."+side
            points = body.pos[body.weights[:,body.joint_names.index(n)] > .65]
            low = points[points[:,1] <= np.min(points[:,1]) + .005]
            self.offset[n] = self.local(n, np.median(low,axis=0))
        self.offset["Hips"] = self.local("Hips", self.rest[self.index["Hips"],:3,3] + [0,-.037,-.019])
        self.offset["Forearm.R"] = self.local("Forearm.R", self.rest[self.index["Forearm.R"],:3,3] + [.014,-.016,0])
        self.offset["Chest"] = self.local("Chest", self.rest[self.index["Chest"],:3,3] + [.047,-.006,-.022])

    def local(self, bone, point):
        m = self.rest[self.index[bone]]
        return np.linalg.solve(m[:3,:3], point-m[:3,3])

    def world(self, pose):
        m = np.tile(np.eye(4),(len(pose),1,1))
        m[:,:3,3] = pose[:,:3]
        m[:,:3,:3] = Rotation.from_quat(pose[:,3:]).as_matrix()
        for j,i in enumerate(self.parents):
            if i >= 0:
                m[j] = m[i] @ m[j]
        return m

    def contact(self, pose, bone):
        m = self.world(pose)[self.index[bone]]
        return m[:3,3] + m[:3,:3] @ self.offset[bone]

    def rotate_world(self, pose, bone, rotation):
        j = self.index[bone]
        m = self.world(pose)
        parent = self.parents[j]
        up = Rotation.from_matrix(m[parent,:3,:3]) if parent >= 0 else Rotation.identity()
        pose[j,3:] = (up.inv() * rotation * up * Rotation.from_quat(pose[j,3:])).as_quat()

    def reach(self, pose, chain, goal, influence):
        if influence <= 0:
            return
        m = self.world(pose)
        a,b,c = (m[self.index[n],:3,3] for n in chain)
        target = c + (goal-c)*influence
        ray = unit(target-a)
        upper, lower = np.linalg.norm(b-a), np.linalg.norm(c-b)
        length = np.clip(np.linalg.norm(target-a), abs(upper-lower)+.0001, upper+lower-.0001)
        along = (upper*upper-lower*lower+length*length)/(2*length)
        plane = (b-a) - ray*np.dot(b-a,ray)
        elbow = a + ray*along + unit(plane)*np.sqrt(max(0,upper*upper-along*along))
        self.rotate_world(pose,chain[0],align(b-a,elbow-a))
        m = self.world(pose)
        b,c = (m[self.index[n],:3,3] for n in chain[1:])
        self.rotate_world(pose,chain[1],align(c-b,a+ray*length-b))


def cross(a,b,phase):
    ra, rb = Rotation.from_quat(a[:,3:]), Rotation.from_quat(b[:,3:])
    rot = ra * Rotation.from_rotvec((ra.inv()*rb).as_rotvec()*phase[:,None])
    return np.column_stack((a[:,:3]*(1-phase[:,None])+b[:,:3]*phase[:,None], rot.as_quat()))


def transition(rig, src, dst, start, end, duration, fps):
    """An anticipatory crouch or arm plant precedes the change of support."""
    times = np.linspace(0,duration,round(fps*duration)+1)
    result = []
    standing = "stand" in (src,dst)
    rising = dst in ("stand","sit") and src != "stand"
    for time in times:
        t = time/duration
        phases = []
        for bone in rig.bones:
            if standing:
                begin,finish = (.05,.93) if bone.startswith(("Thigh","Shin","Foot")) else (.16,.96)
                if bone in ("Head","Neck"): begin,finish=.24,.99
                if bone.startswith(("UpperArm","Forearm","Shoulder")): begin,finish=.01,.90
            else:
                begin,finish = (.24,.98) if bone.startswith(("Thigh","Shin","Foot")) else (.12,.95)
                if bone.startswith(("UpperArm","Forearm","Shoulder")):begin,finish=.01,.85
                if bone in ("Head","Neck"):begin,finish=.24,.99
            phases.append(window(t,begin,finish))
        pose = cross(start,end,np.array(phases))
        # Torso inclination is in the current character's sagittal plane, so
        # diagonal window-seat poses retain the same lead-in and balance shift.
        bend = np.sin(np.pi * t)**2
        m = rig.world(pose)
        forward = unit(np.cross(m[rig.index["UpperArm.R"],:3,3] - m[rig.index["UpperArm.L"],:3,3],
                                m[rig.index["Head"],:3,3] - m[rig.index["Hips"],:3,3]))
        if standing:
            pose[0,:3] += (forward*.027 + [0,-.033,0])*bend
            shoulder_axis = unit(m[rig.index["UpperArm.R"],:3,3] - m[rig.index["UpperArm.L"],:3,3])
            rig.rotate_world(pose,"Spine",Rotation.from_rotvec(shoulder_axis * (.18*bend)))
            rig.rotate_world(pose,"Neck",Rotation.from_rotvec(shoulder_axis * (-.115*bend)))
            fixed = end if rising else start
            hold = window(t,.50,.84) if rising else 1-window(t,.16,.46)
            for side in ("L","R"):
                foot = "Foot."+side
                wm = rig.world(pose)[rig.index[foot]]
                target = rig.contact(fixed,foot) - wm[:3,:3] @ rig.offset[foot]
                rig.reach(pose,["Thigh."+side,"Shin."+side,foot],target,hold)
        else:
            # Put the pelvis toward the supporting arm first. At mid phase the
            # right palm reaches the support before the ribs lower onto it.
            support = start if rising else end
            target = rig.world(support)[rig.index["Hand.R"],:3,3].copy()
            elbow = rig.world(support)[rig.index["Forearm.R"],:3,3]
            side = unit(target-elbow)
            pose[0,:3] += (np.array([side[0],0,side[2]])*.028 + [0,.019 if rising else -.012,0])*bend
            target += [0,-.012,0]
            reach = window(t,.08,.36)*(1-window(t,.65,.96))
            rig.reach(pose,["UpperArm.R","Forearm.R","Hand.R"],target,.78*reach)
        # Give the free arm a low outward arc while the large hood passes.
        # Rotate the whole arm around its actual shoulder; do not stretch the wrist.
        m = rig.world(pose)
        upper = m[rig.index["UpperArm.L"],:3,3]
        wrist = m[rig.index["Hand.L"],:3,3]
        up = unit(m[rig.index["Head"],:3,3]-m[0,:3,3])
        out = unit(upper-m[rig.index["UpperArm.R"],:3,3])
        clear = window(t,.015,.22)*(1-window(t,.78,.985))
        aim = wrist-upper + (out*.085-up*.115)*clear
        rig.rotate_world(pose,"UpperArm.L",align(wrist-upper,aim))
        m = rig.world(pose)
        fingers = m[rig.index["Middle3.L"],:3,3]-m[rig.index["Hand.L"],:3,3]
        rig.rotate_world(pose,"Hand.L",align(fingers, fingers + (out*.022-up*.028)*clear))
        result.append(pose)
    result=np.stack(result)
    # Two-link IK changes flexion rapidly when leaving full extension.
    # Ease those rotation curves before baking; keep the adjacent support
    # phase and both authored end poses intact.
    for bone in ["Thigh.L","Thigh.R","Shin.L","Shin.R","UpperArm.R","Forearm.R","Hand.L"]:
        j=rig.index[bone]
        q=result[:,j,3:].copy()
        flip=np.sum(q[1:]*q[:-1],axis=1)<0
        q[1:]*=np.cumprod(np.where(flip,-1.,1.))[:,None]
        filtered=gaussian_filter1d(q,1.65,axis=0,mode="nearest")
        filtered/=np.linalg.norm(filtered,axis=1)[:,None]
        result[:,j,3:]=filtered
    result[0],result[-1] = start.copy(),end.copy()
    return times,result


def feet_travel(rig, meta, times, poses):
    feet = np.array([[rig.contact(p,"Foot."+side) for side in ("L","R")] for p in poses])
    direction = 1 if meta["id"] == "action.026" else -1
    # Lower sole and opposite horizontal velocity identify the bearing leg.
    # Weight both near touchdown to avoid one-frame root speed jumps.
    delta = -direction*np.diff(feet[:,:,0],axis=0)
    dt = np.diff(times)
    h = (feet[:-1,:,1]+feet[1:,:,1])*.5
    score = -h/.012 + delta / (dt[:,None]*.11)
    weights = np.exp(score-score.max(axis=1)[:,None])
    weights /= weights.sum(axis=1)[:,None]
    dist = np.r_[0,np.cumsum(np.maximum(0,np.sum(weights*delta,axis=1)))]
    labels = ["left" if x > .65 else "right" if x < .35 else "both" for x in weights[:,0]]
    return dict(id=meta["id"],duration=meta["duration"],strideMeters=float(dist[-1]),
                samples=[dict(time=float(t),distanceMeters=float(d),support=s) for t,d,s in zip(times,dist,[labels[0],*labels])])


def support(rig, src, dst):
    def pin(bone,anchor,start,end,fi,fo):
        return dict(bone=bone,anchor=anchor,start=start,end=end,fadeIn=fi,fadeOut=fo,
                    localOffsetMeters=dict(zip("xyz",rig.offset[bone].tolist())))
    if "stand" in (src,dst):
        if src == "stand":
            rows=[pin("Foot."+s,"floor",0,.50,0,.22) for s in ("L","R")]
            return rows+[pin("Hips","seat",.42,1,.28,0)]
        rows=[pin("Foot."+s,"floor",.45,1,.20,0) for s in ("L","R")]
        return [pin("Hips","seat",0,.54,0,.25)]+rows
    lying = dst != "sit"
    surface = "bed" if "sleep" in (src,dst) else "seat"
    if lying:
        return [pin("Hips","seat",0,.65,0,.22),pin("Forearm.R",surface,.24,1,.25,0),pin("Chest",surface,.70,1,.23,0)]
    return [pin("Chest",surface,0,.41,0,.21),pin("Forearm.R",surface,0,.74,0,.28),pin("Hips","seat",.48,1,.25,0)]


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for k in ["model","body","out","skeleton"]:
        p.add_argument("--"+k,type=Path,required=True)
    a = p.parse_args()
    index = load_json(a.body/"index.json")
    by = {r["id"]:r for r in index["actions"]}
    sha = hashlib.sha256(a.model.read_bytes()).hexdigest()
    rig = Rig(a.model,index["bones"])
    def read(num):
        meta=by["action."+num]
        raw=np.fromfile(a.body/meta["file"],"<f4").reshape(meta["frames"],-1).astype(float)
        return meta,raw[:,0],raw[:,1:].reshape(len(raw),-1,7)
    refs={n:read(k)[2][0].copy() for n,k in {"stand":"003","sit":"029"}.items()}
    save_json(a.skeleton,dict(restWorld={n:m.tolist() for n,m in zip(rig.bones,rig.rest)},rootParentWorld=rig.root.tolist()))
    a.out.mkdir(parents=True,exist_ok=True)
    takes={}; pins={}; titles={"stand-sit":"站到坐","sit-stand":"坐到站"}
    fps=index["fps"]
    for route, duration in {"stand-sit":1.20,"sit-stand":1.13}.items():
        src,dst=route.split("-")
        takes[route]=transition(rig,src,dst,refs[src],refs[dst],round(duration*fps)/fps,fps)
        pins[route]=support(rig,src,dst)
    actions=[];contact=[]
    for route,(times,pose) in takes.items():
        aid="transition."+route
        file=aid+".qmotion";raw=np.column_stack((times,pose.reshape(len(times),-1))).astype("<f4").tobytes()
        (a.out/file).write_bytes(raw)
        actions.append(dict(id=aid,name=titles[route],file=file,frames=len(times),duration=float(times[-1]),loop=False,
                            sourceClip="Q."+route,sourceSpeed=1.,sha256=hashlib.sha256(raw).hexdigest()))
        contact.append(dict(id=aid,duration=float(times[-1]),supports=pins[route]))
    save_json(a.out/"index.json",dict(schema=index["schema"],modelSha256=sha,fps=fps,bones=rig.bones,actions=actions))
    save_json(a.out/"support.json",dict(schema=1,modelSha256=sha,actions=contact))
    walks=[feet_travel(rig,*read(n)) for n in ("026","027")]
    save_json(a.out/"locomotion.json",dict(schema=1,modelSha256=sha,actions=walks))
    print("Transitions",len(actions),"stride in meters",[(x["id"],x["strideMeters"]) for x in walks])


if __name__ == "__main__":
    main()
