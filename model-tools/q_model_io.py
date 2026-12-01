"""VRM surfaces and JSON data used by the Q model authoring tools."""
import json
import struct

import numpy as np
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import dijkstra


def load_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def save_json(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")), encoding="utf8")


class Vrm:
    def __init__(self, path):
        self.bytes = bytearray(path.read_bytes())
        size = struct.unpack_from("<I", self.bytes, 12)[0]
        self.doc = json.loads(self.bytes[20:20 + size])
        self.offset = 28 + size
        self.nodes = self.doc["nodes"]
        self.index = {node.get("name"): i for i, node in enumerate(self.nodes)}

    def accessor(self, index):
        a = self.doc["accessors"][index]
        view = self.doc["bufferViews"][a["bufferView"]]
        assert "byteStride" not in view
        dtype = {5120: "i1", 5121: "u1", 5123: "<u2", 5125: "<u4", 5126: "<f4"}[a["componentType"]]
        cols = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}[a["type"]]
        offset = self.offset + a.get("byteOffset", 0) + view.get("byteOffset", 0)
        return np.frombuffer(self.bytes, dtype, a["count"] * cols, offset).reshape(-1, cols)


class Surface:
    def __init__(self, vrm, name):
        o = vrm.nodes[vrm.index[name]]
        p, = vrm.doc["meshes"][o["mesh"]]["primitives"]
        self.joint_ids = np.array(vrm.doc["skins"][o["skin"]]["joints"])
        self.joint_names = [vrm.nodes[i]["name"] for i in self.joint_ids]
        attrs = p["attributes"]
        self.joints = vrm.accessor(attrs["JOINTS_0"])
        self.values = vrm.accessor(attrs["WEIGHTS_0"])
        v = vrm.accessor(attrs["POSITION"]) * [-1., 1., 1.]
        # Collapse UV splits only for topology. Write back to every original corner.
        _, self.first, self.inv = np.unique(v.round(6), axis=0, return_index=True, return_inverse=True)
        self.pos = v[self.first]
        tri = self.inv[vrm.accessor(p["indices"]).reshape(-1, 3)]
        edges, counts = np.unique(np.sort(np.concatenate([tri[:, [0, 1]], tri[:, [1, 2]], tri[:, [2, 0]]]), axis=1), axis=0, return_counts=True)
        self.open = np.unique(edges[counts == 1])
        edges = edges[edges[:, 0] != edges[:, 1]]
        length = np.linalg.norm(self.pos[edges[:, 0]] - self.pos[edges[:, 1]], axis=1)
        self.graph = coo_matrix((length, edges.T), shape=(len(self.pos),) * 2).tocsr()
        self.weights = np.zeros((len(self.pos), len(self.joint_names)))
        np.add.at(self.weights, (np.arange(len(self.pos))[:, None], self.joints[self.first]), self.values[self.first])

    def spread(self, border, radius):
        dist, _, source = dijkstra(self.graph, directed=False, indices=border, min_only=True, return_predecessors=True)
        t = np.clip(1 - dist / radius, 0, 1)
        return t * t * (3 - 2 * t), source
