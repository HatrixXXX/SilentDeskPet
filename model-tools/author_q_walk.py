"""Author symmetric Q walk cycles and derive phase-aligned desktop travel."""
import argparse
import hashlib
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation

from author_q_transitions import Rig, align, unit, smooth, feet_travel
from q_model_io import load_json, save_json


UP = np.array([0., 1., 0.])
FLOOR_Y = .004
WALK_FRAMES = 35


def foot_phase(s):
    D = .54
    step_half = .095
    m = -2. * (1. - D) / D
    if s < D:
        along = step_half * (1. - 2. * s / D)
        lift = 0.
    else:
        u = (s - D) / (1. - D)
        p = (2. * m - 4.) * u**3 + (6. - 3. * m) * u**2 + m * u - 1.
        along = step_half * p
        lift = .042 * (np.sin(np.pi * u) ** 1.2)
    # Periodic C1 pitch with a smooth flat-foot window during mid-stance.
    base_pitch = .14 * np.cos(2. * np.pi * s) - .16 * np.sin(2. * np.pi * s)
    flat_window = smooth((s - .06) / .08) * (1. - smooth((s - .38) / .08))
    pitch = float(base_pitch * (1. - .85 * flat_window))
    return along, FLOOR_Y + lift, float(pitch)


def yaw_between(source, target):
    source = unit(np.array([source[0], 0., source[2]]))
    target = unit(np.array([target[0], 0., target[2]]))
    angle = np.arctan2(np.dot(UP, np.cross(source, target)), np.dot(source, target))
    return Rotation.from_rotvec(UP * angle)


def forward(rig, pose):
    world = rig.world(pose)
    across = world[rig.index['UpperArm.R'], :3, 3] - world[rig.index['UpperArm.L'], :3, 3]
    return unit(np.cross(across, UP))


def set_world_rotation(rig, pose, bone, rotation):
    j = rig.index[bone]
    parent = rig.parents[j]
    up = Rotation.from_matrix(rig.world(pose)[parent, :3, :3]) if parent >= 0 else Rotation.identity()
    pose[j, 3:] = (up.inv() * rotation).as_quat()


def solve_leg(rig, pose, side, sole, foot_rot, pole_dir):
    chain = ['Thigh.' + side, 'Shin.' + side, 'Foot.' + side]
    world = rig.world(pose)
    a, b, c = (world[rig.index[n], :3, 3].copy() for n in chain)
    l1, l2 = np.linalg.norm(b - a), np.linalg.norm(c - b)
    target = sole - foot_rot.apply(rig.offset[chain[2]])
    d = target - a
    ray = unit(d)
    length = np.clip(np.linalg.norm(d), abs(l1 - l2) + .002, l1 + l2 - .002)
    c_goal = a + ray * length
    along = (l1*l1 - l2*l2 + length*length) / (2. * length)
    plane = unit(pole_dir - ray * np.dot(pole_dir, ray))
    knee = a + ray * along + plane * np.sqrt(max(0., l1*l1 - along*along))
    rig.rotate_world(pose, chain[0], align(b - a, knee - a))
    world = rig.world(pose)
    b, c = (world[rig.index[n], :3, 3] for n in chain[1:])
    rig.rotate_world(pose, chain[1], align(c - b, c_goal - b))
    set_world_rotation(rig, pose, chain[2], foot_rot)
    return float(np.linalg.norm(c_goal - target))


def symmetric_upper(rig, source):
    """Average the authored upper pose with its bind-space bilateral reflection."""
    pose = source.copy()
    rig.rotate_world(pose, 'Hips', yaw_between(forward(rig, pose), [0., 0., 1.]))
    world = rig.world(pose)
    mirror = np.diag([-1., 1., 1.])
    rotations = []
    for j, name in enumerate(rig.bones):
        other = name[:-1] + ('R' if name.endswith('.L') else 'L') if name.endswith(('.L', '.R')) else name
        k = rig.index[other]
        reflected = mirror @ world[k, :3, :3] @ rig.rest[k, :3, :3].T @ mirror @ rig.rest[j, :3, :3]
        original = Rotation.from_matrix(world[j, :3, :3])
        delta = original.inv() * Rotation.from_matrix(reflected)
        rotations.append(original * Rotation.from_rotvec(delta.as_rotvec() * .5))
    for name, rotation in zip(rig.bones, rotations):
        set_world_rotation(rig, pose, name, rotation)
    return pose


def author(rig, stand, upper, times, duration, fwd):
    lat_left = np.cross(fwd, UP)
    turn = yaw_between([0., 0., 1.], fwd)
    stand_turn = yaw_between(forward(rig, stand), fwd)
    stand_world = rig.world(stand)
    flat = {s: stand_turn * Rotation.from_matrix(stand_world[rig.index['Foot.' + s], :3, :3]) for s in ('L', 'R')}
    base = upper.copy()
    rig.rotate_world(base, 'Hips', turn)
    # An upright pelvis keeps the same leg reach envelope on both sides.
    set_world_rotation(rig, base, 'Hips', turn * Rotation.from_matrix(rig.rest[rig.index['Hips'], :3, :3]))
    poses, clamped = [], []
    for time in times:
        t = float(time / duration)
        pose = base.copy()
        pose[rig.index['Hips'], :3] = (lat_left * (.011 * np.sin(2. * np.pi * t))
                                             + fwd * (.002 * np.sin(4. * np.pi * t)))
        pose[rig.index['Hips'], 1] = .227 - .008 * np.cos(4. * np.pi * t)
        rig.rotate_world(pose, 'Spine', Rotation.from_rotvec(UP * (.035 * np.sin(2. * np.pi * t))))
        rig.rotate_world(pose, 'Chest', Rotation.from_rotvec(UP * (-.055 * np.sin(2. * np.pi * t))))
        rig.rotate_world(pose, 'Head', Rotation.from_rotvec(UP * (.020 * np.sin(2. * np.pi * t))))
        for side, sign, phase in [('L', 1., t % 1.), ('R', -1., (t + .5) % 1.)]:
            swing = np.cos(2. * np.pi * phase)
            rig.rotate_world(pose, 'UpperArm.' + side, Rotation.from_rotvec(lat_left * (-.20 * swing)))
            rig.rotate_world(pose, 'Forearm.' + side, Rotation.from_rotvec(lat_left * (.06 * swing)))
            along, sole_y, pitch = foot_phase(phase)
            sole = fwd * along + sign * .068 * lat_left + UP * sole_y
            rotation = Rotation.from_rotvec(lat_left * pitch) * flat[side]
            clamped.append(solve_leg(rig, pose, side, sole, rotation, unit(fwd + .14 * sign * lat_left)))
        poses.append(pose)
    poses = np.array(poses)
    # Keep quaternion signs continuous before restoring the identical endpoint.
    q = poses[:, :, 3:]
    flip = np.sum(q[1:] * q[:-1], axis=2) < 0
    q[1:] *= np.cumprod(np.where(flip, -1., 1.), axis=0)[:, :, None]
    poses[-1] = poses[0].copy()
    return poses, max(clamped)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    root = Path(__file__).resolve().parents[1]
    parser.add_argument('--model', type=Path, default=root / 'models' / 'Silent-Q-Candidate-v008.vrm')
    parser.add_argument('--body', type=Path, default=root / 'unity/Assets/StreamingAssets/QMotion')
    parser.add_argument('--locomotion', type=Path, default=root / 'unity/Assets/StreamingAssets/QTransitions/locomotion.json')
    parser.add_argument('--skeleton', type=Path)
    args = parser.parse_args()
    index = load_json(args.body / 'index.json')
    if len(index['actions']) != 40:
        raise ValueError('The Stage 2.5 body catalog must contain 41 actions.')
    if hashlib.sha256(args.model.read_bytes()).hexdigest() != index['modelSha256']:
        raise ValueError('Model hash differs from the body catalog.')
    rows = {r['id']: r for r in index['actions']}
    def read(aid):
        row = rows[aid]
        data = (args.body / row['file']).read_bytes()
        if hashlib.sha256(data).hexdigest() != row['sha256']:
            raise ValueError('Track checksum mismatch: ' + aid)
        raw = np.frombuffer(data, '<f4').reshape(row['frames'], -1).astype(float)
        return raw[:, 0], raw[:, 1:].reshape(len(raw), -1, 7)
    rig = Rig(args.model, index['bones'])
    stand = read('action.003')[1][0]
    upper = symmetric_upper(rig, read('action.026')[1][0])
    locomotion = load_json(args.locomotion)
    tracks = {}
    times = np.arange(WALK_FRAMES) / 30.0
    duration = float(times[-1])
    for aid, fwd in [('action.026', np.array([1., 0., 0.])), ('action.027', np.array([-1., 0., 0.]))]:
        meta = rows[aid]
        read(aid)
        meta['frames'] = len(times)
        meta['duration'] = duration
        poses, clamp = author(rig, stand, upper, times, duration, fwd)
        raw = np.column_stack((times, poses.reshape(len(times), -1))).astype('<f4')
        data = raw.tobytes()
        (args.body / meta['file']).write_bytes(data)
        meta['sha256'] = hashlib.sha256(data).hexdigest()
        # Derive metadata and report heights from the same float32 poses we export.
        baked = raw[:, 1:].reshape(len(times), -1, 7).astype(float)
        track = feet_travel(rig, meta, times, baked)
        tracks[aid] = track
        print(aid, 'strideMeters', format(track['strideMeters'], '.9f'), 'maxReachClampMeters', format(clamp, '.9f'))
        for side in ('L', 'R'):
            heights = np.array([rig.contact(p, 'Foot.' + side)[1] for p in baked])
            print(' ', side, 'soleMinMeters', format(heights.min(), '.9f'),
                  'soleMaxMeters', format(heights.max(), '.9f'),
                  'liftAboveFloorMeters', format(heights.max() - FLOOR_Y, '.9f'))
    locomotion['actions'] = [tracks.get(row['id'], row) for row in locomotion['actions']]
    save_json(args.locomotion, locomotion)
    save_json(args.body / 'index.json', index)
    for row in index['actions']:
        if hashlib.sha256((args.body / row['file']).read_bytes()).hexdigest() != row['sha256']:
            raise ValueError('Export checksum mismatch: ' + row['id'])
    if args.skeleton:
        save_json(args.skeleton, dict(restWorld={n: m.tolist() for n, m in zip(rig.bones, rig.rest)},
                                     rootParentWorld=rig.root.tolist()))
    print('QMotion catalog: 41 actions; all SHA256 checksums match.')


if __name__ == '__main__':
    main()
