"""Apply the exported Q seam weights and bake the new transition takes in the editable rig."""
import argparse
import json
import sys
from pathlib import Path

import bpy
import numpy as np
from mathutils import Matrix,Quaternion,Vector
from mathutils.kdtree import KDTree

sys.path.insert(0, str(Path(__file__).parent))
from bake_q_library import matrices, write_channels


def read(path):
    return json.loads(path.read_text(encoding="utf8"))


def apply_weights(rows):
    for name, edits in rows.items():
        obj = bpy.data.objects[name]
        tree = KDTree(len(edits))
        for i, entry in enumerate(edits):
            x, y, z = entry["p"]
            tree.insert((-x, -z, y), i)
        tree.balance()
        bones = bpy.data.objects["Armature"].data.bones
        changed = set()
        for v in obj.data.vertices:
            _, i, distance = tree.find(obj.matrix_world @ v.co)
            if distance > .000002:
                continue
            entry = edits[i]
            for group in list(v.groups):
                g = obj.vertex_groups[group.group]
                if g.name in bones:
                    g.remove([v.index])
            for bone, weight in zip(entry["bones"], entry["weights"]):
                if weight <= 0:
                    continue
                g = obj.vertex_groups.get(bone) or obj.vertex_groups.new(name=bone)
                g.add([v.index], weight, "REPLACE")
            changed.add(i)
        if len(changed) != len(edits):
            raise ValueError(f"{name}: {len(edits)-len(changed)} bindings absent in editable model")


def apply_geometry(parts):
    for name,edits in parts.items():
        obj=bpy.data.objects[name];mesh=obj.data
        tree=KDTree(len(edits))
        for i,e in enumerate(edits):
            x,y,z=e["p"];tree.insert((-x,-z,y),i)
        tree.balance()
        normals=[n.vector.copy() for n in mesh.corner_normals] if mesh.has_custom_normals else None
        rotations={};matched=set()
        inverse=obj.matrix_world.inverted().to_3x3()
        for v in mesh.vertices:
            _,i,d=tree.find(obj.matrix_world@v.co)
            if d>.000002:continue
            matched.add(i);e=edits[i];x,y,z=e["delta"]
            v.co+=inverse@Vector((-x,-z,y))
            if "normalRotation" in e:
                x,y,z=e["normalRotation"];axis=inverse@Vector((x,z,-y))
                if axis.length>1e-8:rotations[v.index]=Quaternion(axis.normalized(),axis.length)
        if len(matched)!=len(edits):raise ValueError("Unmatched geometry edits on "+name)
        if normals:
            for loop,n in zip(mesh.loops,normals):
                q=rotations.get(loop.vertex_index)
                if q:n.rotate(q)
            mesh.normals_split_custom_set(normals)
        mesh.update()


def bake(arm, folder, index, skeleton):
    # C maps Unity world coordinates into the original Blender authoring frame.
    C = np.array([[-1.,0,0,0],[0,0,-1.,0],[0,1.,0,0],[0,0,0,1.]])
    rest = {b.name: np.asarray(arm.matrix_world @ b.matrix_local) for b in arm.data.bones}
    unity = {n: np.array(m) for n, m in skeleton["restWorld"].items()}
    corr = {n: np.linalg.inv(C @ unity[n]) @ rest[n] for n in index["bones"]}
    for n in corr:
        if np.linalg.norm((C @ unity[n])[:3,3] - rest[n][:3,3]) > .001:
            raise ValueError("Bind mismatch: " + n)
    scenes = bpy.context.scene
    largest_error = 0.
    for meta in index["actions"]:
        raw = np.fromfile(folder / meta["file"], "<f4").reshape(meta["frames"], -1)
        frames = 1 + raw[:,0].astype(float) * index["fps"]
        pose = raw[:,1:].reshape(len(frames), -1, 7)
        action = bpy.data.actions.new(meta["id"] + " · " + meta["name"])
        action.use_fake_user = True
        action["action_id"] = meta["id"]
        action["duration_seconds"] = meta["duration"]
        action["source_clip"] = meta.get("sourceClip", "")
        action["loop"] = meta["loop"]
        arm.animation_data.action = action
        for j, n in enumerate(index["bones"]):
            bone = arm.pose.bones[n]
            local = matrices(pose[:,j,:].astype(float))
            parent = bone.parent
            left = np.linalg.inv(rest[n]) @ (rest[parent.name] @ np.linalg.inv(corr[parent.name]) if parent else C @ skeleton["rootParentWorld"])
            channels = left @ local @ corr[n]
            rot = np.array([tuple(Matrix(m[:3,:3].tolist()).to_quaternion()) for m in channels])
            flip = np.sum(rot[1:] * rot[:-1], axis=1) < 0
            rot[1:] *= np.cumprod(np.where(flip,-1.,1.))[:,None]
            bone.rotation_mode = "QUATERNION"
            write_channels(action, bone, "location", frames, channels[:,:3,3])
            write_channels(action, bone, "rotation_quaternion", frames, rot)
        for f in (0, len(frames)//2, len(frames)-1):
            scenes.frame_set(int(frames[f]), subframe=float(frames[f] % 1))
            expected = {}
            for j, n in enumerate(index["bones"]):
                parent = arm.pose.bones[n].parent
                up = expected[parent.name] if parent else np.array(skeleton["rootParentWorld"])
                expected[n] = up @ matrices(pose[f,j:j+1,:].astype(float))[0]
                actual = np.array(arm.matrix_world @ arm.pose.bones[n].matrix)
                error = float(np.max(np.abs(actual-C @ expected[n] @ corr[n])))
                largest_error = max(largest_error, error)
                if error > .0005:
                    raise ValueError("Pose differs: " + n + " " + meta["id"])
        print("Baked", action.name, "frames", len(frames), "duration", meta["duration"], flush=True)
    print("Baked", len(index["actions"]), "takes; max evaluated world matrix error", largest_error, flush=True)


def main():
    ap = argparse.ArgumentParser()
    for key in ["edits", "geometry", "robe-atlas", "output", "transitions", "skeleton", "body-index", "new-body"]:
        ap.add_argument("--"+key, type=Path, required=key == "output")
    ap.add_argument("--body-actions", nargs="+", help="Replace only these body action IDs; retain other curves.")
    a = ap.parse_args(sys.argv[sys.argv.index("--")+1:])
    if a.output.resolve() == Path(bpy.data.filepath).resolve():
        raise ValueError("Choose a separate output")
    if a.edits:
        apply_weights(read(a.edits))
    if a.geometry:
        apply_geometry(read(a.geometry))
    if a.robe_atlas:
        slots=bpy.data.objects["Q.Robe"].data.materials
        mat=slots[0].copy();mat.name="Q.Robe.Fabric";slots[0]=mat
        image=bpy.data.images.load(str(a.robe_atlas.resolve()),check_existing=False)
        image.name="Q Robe Fabric";image.pack()
        q=mat.vrm_addon_extension.mtoon1
        previous=q.pbr_metallic_roughness.base_color_texture.index.source
        for node in mat.node_tree.nodes:
            if node.type=="TEX_IMAGE" and node.image==previous:node.image=image
        q.pbr_metallic_roughness.base_color_texture.index.source=image
        q.extensions.vrmc_materials_mtoon.shade_multiply_texture.index.source=image
        image.filepath="//Q Robe Fabric.png"
    if a.transitions:
        body = read(a.body_index)
        allowed = {row["id"] for row in body["actions"]}
        transitions = read(a.transitions/"index.json")
        arm = bpy.data.objects["Armature"]
        arm.animation_data.action = None
        replacements = read(a.new_body/"index.json") if a.new_body else {"actions":[]}
        if a.body_actions:
            requested = set(a.body_actions)
            if requested - {r["id"] for r in replacements["actions"]}:
                raise ValueError("Requested body action is absent from the replacement index")
            replacements["actions"] = [r for r in replacements["actions"] if r["id"] in requested]
        to_replace = {r["id"] for r in replacements["actions"]}
        to_replace.update(r["id"] for r in transitions["actions"])
        allowed.update(r["id"] for r in transitions["actions"])
        removed = []
        for action in list(bpy.data.actions):
            aid = action.get("action_id")
            if aid and aid.startswith(("action.", "transition.")) and (aid not in allowed or aid in to_replace):
                removed.append(aid)
                bpy.data.actions.remove(action)
        print("Removed obsolete/replaced takes", sorted(removed), flush=True)
        metadata = {row["id"]:row for row in body["actions"]}
        for action in bpy.data.actions:
            row = metadata.get(action.get("action_id"))
            if row:
                action.name = row["id"] + " · " + row["name"]
                action["duration_seconds"] = row["duration"]
        skeleton = read(a.skeleton)
        if a.new_body:
            bake(arm, a.new_body, replacements, skeleton)
        bake(arm, a.transitions, transitions, skeleton)
        arm.animation_data.action = next(act for act in bpy.data.actions if act.get("action_id") == "action.003")
        bpy.context.scene.frame_set(1)
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(a.output.resolve()), compress=True)


if __name__ == "__main__":
    main()
