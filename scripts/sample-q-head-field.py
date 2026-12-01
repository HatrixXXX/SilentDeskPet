"""Sample the connected head shell of the editable candidate into a contact field."""
from collections import deque
from pathlib import Path
import argparse
import hashlib
import struct
import sys

import bpy
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree


ROOT=Path(__file__).resolve().parent.parent
parser=argparse.ArgumentParser()
parser.add_argument("--step",type=float,default=.008)
parser.add_argument("--runtime-field",type=Path)
parser.add_argument("--vrm",type=Path,default=ROOT / "models/Silent-Q-Candidate-v008.vrm")
args=parser.parse_args(sys.argv[sys.argv.index("--")+1:] if "--" in sys.argv else [])
obj=bpy.data.objects["Q.Body"]
mesh=obj.data
points=[obj.matrix_world@v.co for v in mesh.vertices]
neighbors=[[] for p in points]
coincident={}
for i,p in enumerate(points):
    key=tuple(round(v,6) for v in p)
    old=coincident.setdefault(key,i)
    if old!=i:
        neighbors[i].append(old);neighbors[old].append(i)
for edge in mesh.edges:
    a,b=edge.vertices
    neighbors[a].append(b);neighbors[b].append(a)
seed=max(range(len(points)),key=lambda i:points[i].z)
seen={seed};queue=deque([seed])
while queue:
    for neighbor in neighbors[queue.popleft()]:
        if neighbor not in seen:
            seen.add(neighbor);queue.append(neighbor)
faces=[list(poly.vertices) for poly in mesh.polygons if poly.vertices[0] in seen]
assert len(faces)>6000
# Build in Unity rest space. The reflection reverses handedness and winding.
world=[(-p.x,p.z,-p.y) for p in points]
tree=BVHTree.FromPolygons(world,[face[::-1] for face in faces],all_triangles=True)
shell=np.array([world[i] for i in seen])
step=args.step
origin=np.floor((shell.min(0)-.05)/step)*step
shape=np.ceil((shell.max(0)+.05-origin)/step).astype(int)+1
field=np.empty(shape,dtype=np.float32)
votes=np.zeros(shape,dtype=np.uint8)
# The source has layered, sometimes inward-facing face and hair surfaces.
# Determine inside by ray parity from three axes instead of nearest normals.
for axis in range(3):
    other=[k for k in range(3) if k!=axis]
    ray=Vector([float(k==axis) for k in range(3)])
    for ij in np.ndindex(*(shape[k] for k in other)):
        xyz=origin.copy()
        for k,i in zip(other,ij):xyz[k]+=i*step
        # Tiny offset avoids rays passing through shared triangle corners.
        xyz[other[0]]+=.000071
        xyz[other[1]]+=.000039
        pos=Vector(xyz.tolist())
        hits=[]
        while True:
            loc,_,_,_=tree.ray_cast(pos,ray)
            if loc is None:break
            hits.append(loc[axis])
            pos=loc+ray*.00005
        if len(hits)<2:continue
        line=origin[axis]+np.arange(shape[axis])*step
        occupied=np.searchsorted(hits,line)%2==1
        occupied&=(line>hits[0])&(line<hits[-1])
        kslice=[slice(None)]*3
        for k,i in zip(other,ij):kslice[k]=i
        votes[tuple(kslice)]+=occupied.astype(np.uint8)
for idx in np.ndindex(*shape):
    q=Vector((origin+step*np.array(idx)).tolist())
    loc,normal,face,distance=tree.find_nearest(q)
    field[idx]=distance*(-1 if votes[idx]>=2 else 1)
if args.runtime_field:
    with args.vrm.open('rb') as source:
        model_hash=hashlib.file_digest(source,'sha256').digest()
    with args.runtime_field.open('wb') as output:
        output.write(b'QHD1'+model_hash+struct.pack('<3i4f',*shape,*origin,step))
        output.write(np.rint(field*10000).astype('<i2').tobytes())
else:
    out=ROOT/".cache/model-tools/q-head-surface.npz"
    out.parent.mkdir(parents=True,exist_ok=True)
    np.savez_compressed(out,dist=field,origin=origin,step=step,faces=len(faces))
print("head shell",len(faces),"triangles",shape,field.min(),field.max())
