"""Build the small resting iris offset for Silent's fixed Q body. Keep blink edges stationary."""
import argparse
import hashlib
import json
from pathlib import Path

import numpy as np

from q_model_io import Vrm


def smooth(value):
    value = np.clip(value, 0, 1)
    return value * value * (3 - 2 * value)


def prepare(model, output):
    vrm = Vrm(model)
    node = vrm.nodes[vrm.index['Q.Body']]
    mesh = vrm.doc['meshes'][node['mesh']]
    primitive, = mesh['primitives']
    positions = vrm.accessor(primitive['attributes']['POSITION'])
    x, y, z = positions.T
    weights = (smooth((.11 - abs(x)) / .015) * smooth((abs(x) - .025) / .012) *
               smooth((y - .572) / .012) * smooth((.644 - y) / .014) * smooth((z - .108) / .01))
    names = mesh['extras']['targetNames']
    for name in ('Blink.L', 'Blink.R'):
        target = primitive['targets'][names.index(name)]
        weights[np.linalg.norm(vrm.accessor(target['POSITION']), axis=1) > 1e-8] = 0
    indices = np.flatnonzero(weights > 0)
    profile = dict(modelSha256=hashlib.sha256(bytes(vrm.bytes)).hexdigest(), vertexCount=len(positions),
                   indices=indices.tolist(), weights=weights[indices].tolist(), downMeters=.0025)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(profile), encoding='utf8')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('model', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    prepare(args.model, args.output)
