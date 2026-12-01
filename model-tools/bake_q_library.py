"""Bake the delivered local Q tracks onto this rig as editable Blender actions."""
import argparse
import hashlib
import json
from pathlib import Path
import sys

import bpy
from mathutils import Matrix
import numpy as np


def load(path):
    return json.loads(path.read_text(encoding="utf8"))


def matrices(tracks):
    """Unity local position + xyzw -> homogeneous matrices, column vectors."""
    x,y,z,w = tracks[:,3:].T
    result=np.zeros((len(tracks),4,4))
    result[:,0,0]=1-2*(y*y+z*z)
    result[:,0,1]=2*(x*y-z*w)
    result[:,0,2]=2*(x*z+y*w)
    result[:,1,0]=2*(x*y+z*w)
    result[:,1,1]=1-2*(x*x+z*z)
    result[:,1,2]=2*(y*z-x*w)
    result[:,2,0]=2*(x*z-y*w)
    result[:,2,1]=2*(y*z+x*w)
    result[:,2,2]=1-2*(x*x+y*y)
    result[:,:3,3]=tracks[:,:3]
    result[:,3,3]=1
    return result


def write_channels(action,bone,prop,frames,values):
    path=bone.path_from_id(prop)
    for i,values_i in enumerate(values.T):
        constant=np.ptp(values_i)<2e-6
        n=1 if constant else len(frames)
        curve=action.fcurves.new(path,index=i,action_group=bone.name)
        pts=curve.keyframe_points
        pts.add(n)
        pts.foreach_set("co",np.column_stack((frames[:n],values_i[:n])).astype(np.float32).ravel())
        pts.foreach_set("interpolation",np.full(n,1,dtype=np.int32))  # RNA LINEAR
        curve.update()


def main():
    p=argparse.ArgumentParser()
    p.add_argument("--library",type=Path,required=True)
    p.add_argument("--capture",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    args=p.parse_args(sys.argv[sys.argv.index("--")+1:])
    index=load(args.library/"index.json")
    rig=load(args.capture/"rig.json")
    basis=load(args.capture/"measured-unity-to-blender.json")
    assert index["modelSha256"]==rig["sourceModelSha256"]==basis["sourceModelSha256"]
    assert basis["maxRestHeadErrorMeters"]<.001
    if args.output.resolve()==Path(bpy.data.filepath).resolve() or args.output.exists():
        raise ValueError("Choose a new blend file")
    arm=bpy.data.objects["Armature"]
    arm.animation_data_create()
    scene=bpy.context.scene
    scene.render.fps=index["fps"]
    scene.render.fps_base=1
    C=np.array(basis["unityToBlender"]).reshape(4,4)
    unity={b["name"]:b for b in rig["bones"]}
    b_rest={}
    corr={}
    names=index["bones"]
    for n in names:
        b=arm.data.bones[n]
        assert b.use_inherit_rotation and b.inherit_scale=="FULL"
        b_rest[n]=np.array(arm.matrix_world @ b.matrix_local)
        urest=np.array(unity[n]["restWorld"]).reshape(4,4)
        corr[n]=np.linalg.inv(C@urest)@b_rest[n]
        if np.linalg.norm((C@urest)[:3,3]-b_rest[n][:3,3])>.001:
            raise ValueError("Authoring bone head differs from exported bind pose: "+n)
        arm.pose.bones[n].rotation_mode="QUATERNION"
    bpy.context.view_layer.objects.active=arm
    for o in bpy.context.selected_objects:
        o.select_set(False)
    arm.select_set(True)
    largest_error=0.
    library_actions={}
    for action_meta in index["actions"]:
        path=args.library/action_meta["file"]
        if hashlib.sha256(path.read_bytes()).hexdigest()!=action_meta["sha256"]:
            raise ValueError("Track hash mismatch: "+str(path))
        records=np.fromfile(path,dtype="<f4").reshape(action_meta["frames"],1+7*len(names))
        frames=1.+records[:,0].astype(float)*index["fps"]
        tracks=records[:,1:].reshape(len(frames),len(names),7).astype(float)
        label=action_meta["id"]+" · "+action_meta["name"]
        action=bpy.data.actions.new(label)
        action.use_fake_user=True
        action["action_id"]=action_meta["id"]
        action["source_clip"]=action_meta["sourceClip"]
        action["duration_seconds"]=action_meta["duration"]
        action["loop"]=action_meta["loop"]
        arm.animation_data.action=action
        library_actions[action_meta["id"]]=action
        sample_indices=np.unique([0,len(frames)//2,len(frames)-1])
        expected={}
        for j,n in enumerate(names):
            bone=arm.pose.bones[n]
            parent=bone.parent.name if bone.parent else None
            local=matrices(tracks[:,j])
            rest=b_rest[n]
            if parent:
                if parent not in corr:
                    raise ValueError("Missing animated ancestor: "+parent)
                left=np.linalg.inv(rest)@b_rest[parent]@np.linalg.inv(corr[parent])
                unity_world=expected[parent]@np.linalg.inv(corr[parent])@local[sample_indices]
            else:
                unity_parent=rig["bones"][unity[n]["parentIndex"]]
                root=np.array(unity_parent["restWorld"]).reshape(4,4)
                left=np.linalg.inv(rest)@C@root
                unity_world=C@root@local[sample_indices]
            channels=left@local@corr[n]
            expected[n]=unity_world@corr[n]
            q=np.array([tuple(Matrix(m[:3,:3].tolist()).to_quaternion()) for m in channels])
            flip=np.sum(q[1:]*q[:-1],axis=1)<0
            q[1:]*=np.cumprod(np.where(flip,-1,1))[:,None]
            write_channels(action,bone,"location",frames,channels[:,:3,3])
            write_channels(action,bone,"rotation_quaternion",frames,q)
            bone.scale=(1,1,1)
        for k,idx in enumerate(sample_indices):
            f=frames[idx]
            scene.frame_set(int(f),subframe=float(f-int(f)))
            for n in names:
                actual=np.array(arm.matrix_world@arm.pose.bones[n].matrix)
                largest_error=max(largest_error,float(np.max(abs(actual-expected[n][k]))))
        if largest_error>4e-4:
            raise ValueError("Blender evaluated pose diverged: "+action_meta["id"]+" "+str(largest_error))
        print("Baked",label,flush=True)
    arm.animation_data.action=library_actions["action.003"]
    scene.frame_start=1
    scene.frame_end=int(np.ceil(arm.animation_data.action.frame_range[1]))
    scene.frame_set(1)
    args.output.parent.mkdir(parents=True,exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=str(args.output.resolve()),compress=True)
    print("Checked",len(library_actions),"actions; max evaluated world matrix error",largest_error,flush=True)


if __name__=="__main__":
    main()
