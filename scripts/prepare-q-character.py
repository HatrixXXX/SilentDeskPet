"""Prepare the cloth contract for Unity's JsonUtility. Use the exact exported VRM."""

import argparse
import hashlib
import json
from pathlib import Path


def vector(xyz):
    return dict(zip(("x", "y", "z"), xyz, strict=True))


def surface(name, bindings, points, triangles, offset):
    mapping = []
    for bind in bindings:
        tri = triangles[bind["triangle"]]
        weights = bind["barycentric"]
        rest = [d + sum(w * points[i][j] for i, w in zip(tri, weights))
                for j, d in enumerate(bind["restOffset"])]
        mapping.append(dict(a=tri[0]+offset, b=tri[1]+offset, c=tri[2]+offset,
                            weights=vector(weights), rest=vector(rest),
                            seamPin=bind.get("seamPin", 0)))
    return dict(name=name, vertices=mapping)


def prepare(model, contract):
    with model.open("rb") as stream:
        sha = hashlib.file_digest(stream, "sha256").hexdigest()
    data = json.loads(contract.read_text(encoding="utf-8-sig"))
    if sha != data["modelSha256"] or not data["disableLegacyContactSolver"]:
        raise ValueError("Cloth contract does not match the input VRM")
    points, faces, surfaces = [], [], []
    for cloth in data["cloths"]:
        start = len(points)
        positions = cloth["positions"]
        triangles = cloth["triangles"]
        for pos, weights, pinned, limit in zip(positions, cloth["skinWeights"],
                                               cloth["pinned"], cloth["maxDistance"], strict=True):
            points.append(dict(rest=vector(pos), skin=weights, radius=0 if pinned else limit))
        for tri in triangles:
            faces.extend(i + start for i in tri)
        for s in [cloth, *cloth["renderFollowers"]]:
            surfaces.append(surface(s["renderNodeName"], s["renderBindings"], positions, triangles, start))
    capsules = [dict(name=c["id"], bone=c["bone"], a=vector(c["localA"]), b=vector(c["localB"]),
                     radius=c["radius"]) for c in data["colliders"]]
    return dict(modelSha256=sha, points=points, triangles=faces, surfaces=surfaces, capsules=capsules)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("model", "contract", "out"):
        parser.add_argument(key, type=Path)
    args = parser.parse_args()
    profile = prepare(args.model, args.contract)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(profile, separators=(",", ":")), encoding="utf-8")
