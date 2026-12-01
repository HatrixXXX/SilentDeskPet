"""Add hip ease to the Q robe and its simulation mesh, preserving every sewn corner."""
import argparse
import hashlib
import json
import struct
from pathlib import Path

import numpy as np
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation

from q_model_io import Vrm,Surface,load_json,save_json


def ease(x):
    t=np.clip(x,0,1)
    return t*t*(3-2*t)


def allowance(pos,pin,width):
    x,y,z=pos.T
    radial=pos.copy();radial[:,1]=0;radial[:,2]-=.033
    radial/=np.maximum(np.linalg.norm(radial,axis=1),1e-9)[:,None]
    falloff=ease((y-.146)/.036)*ease((.309-y)/.040)*ease((abs(x)-.032)/.055)
    return radial*(width*falloff*(1-pin))[:,None]


def normal_rotations(pos,tri):
    area=np.cross(pos[tri[:,1]]-pos[tri[:,0]],pos[tri[:,2]]-pos[tri[:,0]])
    n=np.zeros_like(pos)
    for c in range(3):np.add.at(n,tri[:,c],area)
    return n/np.maximum(np.linalg.norm(n,axis=1),1e-9)[:,None]


def glb_bytes(vrm):
    binary=bytes(vrm.bytes[vrm.offset:])
    encoded=json.dumps(vrm.doc,ensure_ascii=False,separators=(",",":")).encode("utf8")
    encoded+=b" "*(-len(encoded)%4)
    return struct.pack("<4sII",b"glTF",2,28+len(encoded)+len(binary))+struct.pack("<I4s",len(encoded),b"JSON")+encoded+struct.pack("<I4s",len(binary),b"BIN\0")+binary


def main():
    p=argparse.ArgumentParser(description=__doc__)
    for k in ["model","out","contracts","out-contracts","edits"]:
        p.add_argument("--"+k,type=Path,required=True)
    p.add_argument("--width-mm",type=float,default=12.)
    a=p.parse_args()
    vm=Vrm(a.model);surf=Surface(vm,"Q.Robe")
    if vm.doc["asset"].get("extras",{}).get("QHipEaseMeters"):raise ValueError("Robe already has hip ease")
    width=a.width_mm/1000
    node=vm.nodes[vm.index["Q.Robe"]];prim=vm.doc["meshes"][node["mesh"]]["primitives"][0]
    xyz=vm.accessor(prim["attributes"]["POSITION"]);norm=vm.accessor(prim["attributes"]["NORMAL"])
    tri=surf.inv[vm.accessor(prim["indices"]).reshape(-1,3)]
    pin,_=surf.spread(surf.open,.009);delta=allowance(surf.pos,pin,width)
    before=normal_rotations(surf.pos,tri);after=normal_rotations(surf.pos+delta,tri)
    cross=np.cross(before,after);mag=np.linalg.norm(cross,axis=1)
    axis=cross/np.maximum(mag,1e-9)[:,None];rv=axis*np.arctan2(mag,(before*after).sum(1))[:,None]
    to_gltf=np.array([-1,1,1])
    xyz[:]+=delta[surf.inv]*to_gltf
    norm[:]=Rotation.from_rotvec(rv[surf.inv]).apply(norm*to_gltf)*to_gltf
    desc=vm.doc["accessors"][prim["attributes"]["POSITION"]]
    desc["min"]=xyz.min(0).tolist();desc["max"]=xyz.max(0).tolist()
    vm.doc["asset"].setdefault("extras",{})["QHipEaseMeters"]=width
    raw=glb_bytes(vm);a.out.write_bytes(raw);sha=hashlib.sha256(raw).hexdigest()
    edited=np.flatnonzero((np.linalg.norm(delta,axis=1)>0)|(np.linalg.norm(rv,axis=1)>.000001))
    author={"Q.Robe":[dict(p=surf.pos[i].tolist(),delta=delta[i].tolist(),normalRotation=rv[i].tolist()) for i in edited]}
    tree=cKDTree(surf.pos);transform=np.array([[-1,0,0],[0,0,1],[0,-1,0]])
    for kind in ["contract","unity-cloth"]:
        file="q-candidate-v008."+kind+".json";data=load_json(a.contracts/file)
        assert data["modelSha256"]==hashlib.sha256(a.model.read_bytes()).hexdigest()
        data["modelSha256"]=sha
        cloth=next(x for x in data["cloths"] if x["id"]=="Q.Robe")
        old=np.array(cloth["positions"]);proxy=old@transform.T if kind=="contract" else old
        distance,nearest=tree.query(proxy,k=4);weights=1/np.maximum(distance,.0001)**2;weights/=weights.sum(1)[:,None]
        dp=allowance(proxy,np.sum(weights*pin[nearest],axis=1),width)
        moved=old+(dp@transform if kind=="contract" else dp)
        for surface in [cloth,*cloth["renderFollowers"]]:
            bindings=surface["renderBindings"];ids=np.array(cloth["triangles"])[[b["triangle"] for b in bindings]]
            bary=np.array([b["barycentric"] for b in bindings])[:,:,None];offset=np.array([b["restOffset"] for b in bindings])
            base=(old[ids]*bary).sum(1)
            if surface is cloth:
                native=(base+offset)@transform.T if kind=="contract" else base+offset
                dist,match=tree.query(native);assert np.max(dist)<1e-5
                offset+=delta[match]@transform if kind=="contract" else delta[match]
            offset+=base-(moved[ids]*bary).sum(1)
            for b,row in zip(bindings,offset):b["restOffset"]=row.tolist()
        cloth["positions"]=moved.tolist()
        if kind=="contract":
            author[cloth["proxyObject"]]=[dict(p=v.tolist(),delta=dp[i].tolist()) for i,v in enumerate(proxy) if np.linalg.norm(dp[i])>0]
            data["restGeometryChange"]["hipSideEaseMeters"]=width
        save_json(a.out_contracts/file,data)
    rest=load_json(a.contracts/"q-candidate-v008-imported-rest.json");rest["sourceModelSha256"]=sha
    save_json(a.out_contracts/"q-candidate-v008-imported-rest.json",rest)
    save_json(a.edits,author)
    print("VRM",sha,"maximum panel ease",np.linalg.norm(delta,axis=1).max(),"m")


if __name__=="__main__":main()
