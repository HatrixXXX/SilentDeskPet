"""Preserve the Q intro run-in and blend its ending into the front-facing stand."""
import argparse
import hashlib
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation

from author_q_transitions import Rig
from q_model_io import load_json, save_json


UP = np.array([0., 1., 0.])


def smooth_quintic(u):
    return u**3 * (10 + u * (-15 + 6 * u))


def check_catalog(body, index):
    if len(index['actions']) != 40:
        raise ValueError('The body catalog must contain 41 actions.')
    for row in index['actions']:
        if hashlib.sha256((body / row['file']).read_bytes()).hexdigest() != row['sha256']:
            raise ValueError('Track checksum mismatch: ' + row['id'])


def main():
    root = Path(__file__).resolve().parents[1]
    work = root / '.tmp/model-tools/intro'
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--skeleton', type=Path, default=work / 'skeleton.json')
    args = parser.parse_args()
    body = root / 'unity/Assets/StreamingAssets/QMotion'
    model = root / 'models' / 'Silent-Q-Candidate-v008.vrm'
    index = load_json(body / 'index.json')
    check_catalog(body, index)
    if hashlib.sha256(model.read_bytes()).hexdigest() != index['modelSha256']:
        raise ValueError('Model hash differs from the body catalog.')
    row = next(r for r in index['actions'] if r['id'] == 'action.001')
    if index['fps'] != 30 or row['frames'] != 307 or index['bones'][0] != 'Hips':
        raise ValueError('Expected the 307-frame, 30 fps intro with Hips first.')
    source = work / 'source-action.001.qmotion'
    work.mkdir(parents=True, exist_ok=True)
    if not source.exists():
        with source.open('xb') as stream:
            stream.write((body / row['file']).read_bytes())
    raw = np.frombuffer(source.read_bytes(), '<f4').reshape(
        row['frames'], 1 + 7 * len(index['bones'])).astype(float)
    times = raw[:, 0]
    if (not np.isfinite(raw).all() or not np.all(np.diff(times) > 0)
            or not np.isclose(times[75], 2.50)
            or not np.isclose(times[-1], 10.183349609375)
            or not np.isclose(times[-1], row['duration'])):
        raise ValueError('Unexpected source intro samples or duration.')
    orig_poses = raw[:, 1:].reshape(len(times), -1, 7)
    poses = orig_poses.copy()
    rig = Rig(model, index['bones'])
    land_idx = 75
    p0 = orig_poses[0, 0, :3].copy()
    p_land_orig = orig_poses[land_idx, 0, :3].copy()
    if -(p_land_orig[0] - p0[0]) <= 0.35:
        theta_walk = np.deg2rad(-55.0)
        r_walk = Rotation.from_rotvec(UP * theta_walk)
        p_land_rot = p0 + r_walk.apply(p_land_orig - p0)
        p_land_rot[1] = p_land_orig[1]
        for i, t in enumerate(times):
            orig_pos = orig_poses[i, 0, :3]
            orig_quat = orig_poses[i, 0, 3:]
            if t <= 2.50:
                r = r_walk
                pos = p0 + r.apply(orig_pos - p0)
            else:
                u = np.clip((t - 2.50) / 0.80, 0.0, 1.0)
                theta = theta_walk * (1.0 - smooth_quintic(u))
                r = Rotation.from_rotvec(UP * theta)
                pos = p_land_rot + r.apply(orig_pos - p_land_orig)
            poses[i, 0, :3] = [pos[0], orig_pos[1], pos[2]]
            poses[i, 0, 3:] = (r * Rotation.from_quat(orig_quat)).as_quat()

    stand_row = next(r for r in index['actions'] if r['id'] == 'action.003')
    stand = np.fromfile(body / stand_row['file'], '<f4',
                        count=1 + 7 * len(index['bones']))[1:].reshape(-1, 7).astype(float)
    end_start = 8.88
    anchor_idx = np.argmin(np.abs(times - end_start))
    anchor_xz = poses[anchor_idx, 0, [0, 2]].copy()
    for i in np.flatnonzero(times > end_start):
        u = np.clip((times[i] - end_start) / (times[-1] - end_start), 0.0, 1.0)
        w = smooth_quintic(u)
        q = poses[i, :, 3:]
        target = np.where(np.sum(q * stand[:, 3:], axis=1, keepdims=True) < 0,
                          -stand[:, 3:], stand[:, 3:])
        start_rotation = Rotation.from_quat(q)
        delta = start_rotation.inv() * Rotation.from_quat(target)
        q[:] = (start_rotation * Rotation.from_rotvec(w * delta.as_rotvec())).as_quat()
        poses[i, 0, [0, 2]] = (1 - w) * poses[i, 0, [0, 2]] + w * anchor_xz
        poses[i, 0, 1] = (1 - w) * orig_poses[i, 0, 1] + w * stand[0, 1]

    # Keep quaternion signs continuous at the blend boundary and throughout the tail.
    q = poses[:, :, 3:]
    flip = np.sum(q[1:] * q[:-1], axis=2) < 0
    q[1:] *= np.cumprod(np.where(flip, -1., 1.), axis=0)[:, :, None]
    exported = np.column_stack((times, poses.reshape(len(times), -1))).astype('<f4')
    baked = exported[:, 1:].reshape(len(times), -1, 7).astype(float)
    adjacent_dot = np.sum(baked[1:, 0, 3:] * baked[:-1, 0, 3:], axis=1)
    if not np.isfinite(exported).all() or np.any(adjacent_dot < 0):
        raise ValueError('Invalid exported poses or discontinuous Hips quaternion signs.')
    final_world = rig.world(baked[-1])
    final_yaws = {}
    for name in ('Chest', 'Head'):
        bone = rig.index[name]
        rest_front = np.linalg.solve(rig.rest[bone, :3, :3], np.array([0., 0., 1.]))
        front = final_world[bone, :3, :3] @ rest_front
        final_yaws[name] = np.rad2deg(np.arctan2(-front[0], front[2]))
    if any(abs(yaw) > 2 for yaw in final_yaws.values()):
        raise ValueError(f'Intro must end facing the screen: {final_yaws}')
    data = exported.tobytes()
    (body / row['file']).write_bytes(data)
    row['sha256'] = hashlib.sha256(data).hexdigest()
    save_json(body / 'index.json', index)
    check_catalog(body, load_json(body / 'index.json'))
    save_json(args.skeleton, dict(restWorld={n: m.tolist() for n, m in zip(rig.bones, rig.rest)},
                                 rootParentWorld=rig.root.tolist()))
    print(f'action.001: {len(times)} frames, {times[-1]:.9f} s, {index["fps"]} fps')
    for i in (land_idx, len(times) - 1):
        dx = -(baked[i, 0, 0] - baked[0, 0, 0])
        print(f't = {times[i]:.5f} s: scr_dX = {dx:+.9f} m')
    # The avatar faces +Z in bind space; the desktop camera maps world -X to right.
    chest = rig.index['Chest']
    rest_front = np.linalg.solve(rig.rest[chest, :3, :3], np.array([0., 0., 1.]))
    front = np.array([rig.world(p)[chest, :3, :3] @ rest_front
                      for p in baked[(times >= .50) & (times <= 2.50)]])
    yaw = np.rad2deg(np.arctan2(-front[:, 0], front[:, 2]))
    print(f'Chest screen yaw, 0.50..2.50 s: {yaw.min():+.6f}..{yaw.max():+.6f} deg (positive = screen right)')
    for name, yaw in final_yaws.items():
        print(f't = {times[-1]:.5f} s: {name} screen yaw = {yaw:+.6f} deg')
    print(f'Hips quaternion minimum adjacent dot: {adjacent_dot.min():.9f}')
    print('QMotion catalog: 41 actions; all SHA256 checksums match.')


if __name__ == '__main__':
    main()
