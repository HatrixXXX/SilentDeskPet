"""Author the Q sleeve rest meshes, skinning and coarse cloth constraints."""
import argparse
import hashlib
from pathlib import Path

import numpy as np
from scipy.sparse.csgraph import dijkstra
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation

from fit_q_robe import glb_bytes, normal_rotations
from q_model_io import Vrm, Surface, load_json, save_json

ROOT = Path(__file__).resolve().parents[1]
MODEL = ROOT / "models" / "Silent-Q-Candidate-v008.vrm"
CONTRACTS = ROOT / "scripts/data/model-data"
PREFIX = "q-candidate-v008"
SIDES = ("L", "R")
TRANSFORM = np.array([[-1, 0, 0], [0, 0, 1], [0, -1, 0]])
REFLECT = np.array([-1, 1, 1])


def smoothstep(a, b, x):
    t = np.clip((x-a)/(b-a), 0, 1)
    return t*t*(3-2*t)


def sleeve_weights(ax):
    chest = 1 - smoothstep(.088, .132, ax)
    shoulder = (1 - chest) * (1 - smoothstep(.115, .162, ax))
    forearm = smoothstep(.180, .225, ax)
    upper = np.maximum(0, 1 - chest - shoulder - forearm)
    weights = np.column_stack((chest, shoulder, upper, forearm))
    return weights / weights.sum(axis=1, keepdims=True)


def sleeve_geometry(surf, tri):
    pos = surf.pos
    ax = abs(pos[:, 0])
    graph = surf.graph.maximum(surf.graph.T).tocsr()
    graph.data[:] = 1
    hops = dijkstra(graph, directed=False, indices=surf.open, unweighted=True, min_only=True)
    root = hops == 0
    free = (hops > 0) & (hops < 5)
    degree = np.maximum(1, graph.sum(axis=1).A1)
    ax_new = ax.copy()
    ax_new[root] = .068
    for _ in range(40):
        ax_new[free] = ((graph @ ax_new) / degree)[free]

    old_blend = smoothstep(.085, .145, ax)
    old_center = np.column_stack((.456*(1-old_blend) + .4588*old_blend,
                                  .052*(1-old_blend) + .074*old_blend))
    radial = pos[:, 1:] - old_center
    radius = np.linalg.norm(radial, axis=1)
    direction = radial / np.maximum(radius[:, None], 1e-9)
    # Reflection reverses the glTF triangle winding.
    normals = -normal_rotations(pos, tri)
    lining = ((normals[:, 1:] * direction).sum(axis=1) <= -.1) & (ax_new > .185)
    outer = ~lining
    blend = smoothstep(.068, .155, ax_new)
    center = np.column_stack((.459*(1-blend) + .4588*blend,
                              .024*(1-blend) + .074*blend))
    circular = (.045 - .004*smoothstep(.150, .195, ax_new)
                + .006*smoothstep(.205, .245, ax_new))
    target = np.column_stack((.053*(1-blend) + circular*blend,
                              .064*(1-blend) + circular*blend))
    alpha = (1 - .15*blend[outer])[:, None]
    new = pos.copy()
    new[:, 0] = np.sign(pos[:, 0]) * ax_new
    new[outer, 1:] = pos[outer, 1:]*(1-alpha) + (center[outer] + direction[outer]*target[outer])*alpha
    new[lining, 1:] = center[lining] + direction[lining]*np.clip(radius[lining, None], .028, .035)

    yz = new[:, 1:]
    for factor in (.35, -.36)*3:
        yz[~root] += factor * (graph @ yz / degree[:, None] - yz)[~root]
    return new


def write_geometry(vrm, surf, attrs, tri, new, selected):
    pos = surf.pos
    before = normal_rotations(pos, tri)
    after = normal_rotations(new, tri)
    cross = np.cross(before, after)
    mag = np.linalg.norm(cross, axis=1)
    angles = np.arctan2(mag, (before*after).sum(axis=1))
    rotations = np.zeros_like(pos)
    rotations[selected] = (cross * (angles / np.maximum(mag, 1e-12))[:, None])[selected]
    delta = new - pos
    corners = selected[surf.inv]
    indices = surf.inv[corners]
    xyz = vrm.accessor(attrs["POSITION"])
    normals = vrm.accessor(attrs["NORMAL"])
    xyz[corners] = new[indices]*REFLECT
    normals[corners] = Rotation.from_rotvec(rotations[indices]).apply(normals[corners]*REFLECT)*REFLECT
    vrm.doc["accessors"][attrs["POSITION"]].update(min=xyz.min(axis=0).tolist(), max=xyz.max(axis=0).tolist())
    return geometry_rows(pos, delta, rotations)


def surface_mesh(vrm, name):
    surf = Surface(vrm, name)
    node = vrm.nodes[vrm.index[name]]
    primitive, = vrm.doc["meshes"][node["mesh"]]["primitives"]
    tri = surf.inv[vrm.accessor(primitive["indices"]).reshape(-1, 3)]
    return surf, primitive["attributes"], tri


def weight_rows(pos, names, weights):
    return [dict(p=p.tolist(), bones=list(bones), weights=w.tolist())
            for p, bones, w in zip(pos, names, weights)]


def geometry_rows(pos, delta, rotations):
    edited = np.flatnonzero(np.any(delta != 0, axis=1) | np.any(rotations != 0, axis=1))
    return [dict(p=pos[i].tolist(), delta=delta[i].tolist(), normalRotation=rotations[i].tolist())
            for i in edited]


def update_proxy(cloth, surf, delta, names, blender):
    old = np.array(cloth["positions"])
    proxy = old @ TRANSFORM.T if blender else old
    tree = cKDTree(surf.pos)
    distance, nearest = tree.query(proxy, k=4)
    blend = 1 / np.maximum(distance, .0001)**2
    blend /= blend.sum(axis=1, keepdims=True)
    dp = (delta[nearest]*blend[:, :, None]).sum(axis=1)
    moved = old + (dp @ TRANSFORM if blender else dp)
    triangles = np.array(cloth["triangles"])
    error = 0.
    for surface in [cloth, *cloth["renderFollowers"]]:
        bindings = surface["renderBindings"]
        ids = triangles[[entry["triangle"] for entry in bindings]]
        bary = np.array([entry["barycentric"] for entry in bindings])[:, :, None]
        offset = np.array([entry["restOffset"] for entry in bindings])
        base = (old[ids]*bary).sum(axis=1)
        if surface is cloth:
            native = (base+offset) @ TRANSFORM.T if blender else base+offset
            dist, match = tree.query(native)
            if dist.max() >= 1e-5:
                raise ValueError(f"{cloth['id']} source rest binding error: {dist.max():g} m")
            target = surf.pos[match] + delta[match]
            if blender:
                target = target @ TRANSFORM
        else:
            target = base + offset
        moved_base = (moved[ids]*bary).sum(axis=1)
        offset = target - moved_base
        error = max(error, float(np.linalg.norm(moved_base + offset - target, axis=1).max()))
        for entry, row in zip(bindings, offset):
            entry["restOffset"] = row.tolist()

    cloth["positions"] = moved.tolist()
    ax = abs((proxy + dp)[:, 0])
    weights = sleeve_weights(ax)
    weights[weights < 1e-4] = 0
    weights /= weights.sum(axis=1, keepdims=True)
    cloth["skinWeights"] = [
        [dict(bone=bone, weight=float(weight)) for bone, weight in zip(names, row) if weight]
        for row in weights
    ]
    cloth["pinned"] = (ax <= .128).tolist()
    cloth["maxDistance"] = (.022*smoothstep(.128, .228, ax)).tolist()
    if error >= 1e-5:
        raise ValueError(f"{cloth['id']} rest binding error: {error:g} m")
    print(f"{cloth['id']} binding error {error:.3g} m")
    return proxy, dp, weights


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model", type=Path, default=MODEL)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--contracts", type=Path, default=CONTRACTS)
    parser.add_argument("--out-contracts", type=Path)
    for key in ("edits", "geometry"):
        parser.add_argument("--"+key, type=Path, required=True)
    args = parser.parse_args()
    out = args.out or args.model
    out_contracts = args.out_contracts or args.contracts
    original = args.model.read_bytes()
    old_sha = hashlib.sha256(original).hexdigest()
    vrm = Vrm(args.model)
    extras = vrm.doc["asset"].setdefault("extras", {})
    fixed = extras.get("QArmholeSealed") == 1

    edits, geometry, sleeves = {}, {}, {}
    for side in (() if fixed else SIDES):
        name = f"Q.Sleeve.{side}"
        bones = ["Chest", f"Shoulder.{side}", f"UpperArm.{side}", f"Forearm.{side}"]
        surf, attrs, tri = surface_mesh(vrm, name)
        new = sleeve_geometry(surf, tri)
        delta = new - surf.pos
        ax = abs(surf.pos[:, 0])
        new_ax = abs(new[:, 0])
        weights = sleeve_weights(new_ax)
        surf.joints[:] = [surf.joint_names.index(bone) for bone in bones]
        surf.values[:] = weights[surf.inv]
        edits[name] = weight_rows(surf.pos, [bones]*len(weights), weights)
        geometry[name] = write_geometry(vrm, surf, attrs, tri, new, np.ones(len(ax), dtype=bool))
        sleeves[name] = surf, delta, bones
        root = surf.open
        x = new[root, 0]
        print(f"{name} inner edge ({len(root)} vertices) |x| "
              f"{ax[root].min()*1000:.2f} to {ax[root].max()*1000:.2f} mm "
              f"-> {new_ax[root].min()*1000:.2f} to {new_ax[root].max()*1000:.2f} mm "
              f"(signed X {x.min()*1000:.2f} to {x.max()*1000:.2f} mm)")

    extras["QArmholeSealed"] = 1
    raw = original if fixed else glb_bytes(vrm)
    sha = hashlib.sha256(raw).hexdigest()
    outputs = {}
    for kind in ("contract", "unity-cloth"):
        filename = f"{PREFIX}.{kind}.json"
        data = load_json(args.contracts / filename)
        if data["modelSha256"] != old_sha:
            raise ValueError(f"Source model SHA256 mismatch in {filename}")
        data["modelSha256"] = sha
        blender = kind == "contract"
        for cloth in data["cloths"]:
            name = cloth["id"]
            if name in sleeves:
                proxy, dp, weights = update_proxy(cloth, *sleeves[name], blender)
                if blender:
                    expected = name + ".ClothProxy"
                    if cloth["proxyObject"] != expected:
                        raise ValueError(f"Unexpected sleeve proxy: {cloth['proxyObject']}")
                    geometry[expected] = geometry_rows(proxy, dp, np.zeros_like(dp))
                    edits[expected] = weight_rows(proxy, [sleeves[name][2]]*len(weights), weights)
        outputs[filename] = data
    rest_file = f"{PREFIX}-imported-rest.json"
    rest = load_json(args.contracts / rest_file)
    rest["sourceModelSha256"] = sha
    outputs[rest_file] = rest
    if not fixed:
        save_json(args.edits, edits)
        save_json(args.geometry, geometry)
    for filename, data in outputs.items():
        save_json(out_contracts / filename, data)
    out.write_bytes(raw)
    print("VRM SHA256", sha)


if __name__ == "__main__":
    main()
