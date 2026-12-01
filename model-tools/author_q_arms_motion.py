"""Soften wrist flexion and relax upper-arm abduction in the Q motion library."""
import argparse
import hashlib
import shutil
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation

from author_q_arms_sleeves import smoothstep
from author_q_transitions import Rig, unit
from q_model_io import load_json, save_json

PALM_AXIS = np.array([0., 1., 0.])
DOWN = -PALM_AXIS
SIDES = ("L", "R")
KEEP_ELBOW = {18, 20, 21, 22, 29, 30, *range(44, 57)}
LIMIT = .132


def soften_wrist(quat, raised):
    rotation = Rotation.from_quat(quat)
    palm = rotation.apply(PALM_AXIS)
    bend = np.arccos(np.clip(palm[1], -1, 1))
    axis = np.cross(PALM_AXIS, palm)
    axis = unit(axis) if np.linalg.norm(axis) > 1e-9 else np.array([1., 0., 0.])
    swing = Rotation.from_rotvec(axis*bend)
    twist = (swing.inv()*rotation).as_rotvec()
    twist_angle = np.linalg.norm(twist)
    threshold = np.radians(85)
    if twist_angle > threshold:
        # Leave a small, smooth tail above 85 degrees.
        tail = np.radians(2)
        twist *= (threshold + tail*np.tanh((twist_angle-threshold)/tail))/twist_angle
    cap, scale = np.radians([10+12*raised, 30+15*raised])
    new_bend = cap*np.tanh(bend/scale)
    new_rotation = Rotation.from_rotvec(axis*new_bend)*Rotation.from_rotvec(twist)
    return new_rotation.as_quat(), np.degrees([bend, new_bend])


def relax_upper(pose, rig, world, upper, elbow, chest, direction, hand_y):
    chest_y = chest[1, 3]
    abduction = np.degrees(np.arccos(np.clip(-direction[1], -1, 1)))
    hang = smoothstep(-.35, -.65, direction[1])*smoothstep(chest_y+.02, chest_y-.06, hand_y)
    angle = np.radians(min(.45*max(0, abduction-32), 14)*hang)
    if angle == 0:
        return
    axis = unit(np.cross(direction, DOWN))
    origin = world[upper, :3, 3]
    offset = elbow-origin
    chest_x = chest[:3, 0]

    def clearance(rotation):
        return abs(chest_x @ (origin + rotation.apply(offset) - chest[:3, 3]))

    if clearance(Rotation.identity()) < LIMIT:
        return
    rotation = Rotation.from_rotvec(axis*angle)
    if clearance(rotation) < LIMIT:
        low, high = 0., angle
        for _ in range(20):
            mid = (low+high)/2
            if clearance(Rotation.from_rotvec(axis*mid)) >= LIMIT:
                low = mid
            else:
                high = mid
        rotation = Rotation.from_rotvec(axis*low)
    parent = Rotation.from_matrix(world[rig.parents[upper], :3, :3])
    pose[upper, 3:] = (parent.inv()*rotation*parent*Rotation.from_quat(pose[upper, 3:])).as_quat()


def edit_take(rig, poses, number, loop):
    quats = poses[:, :, 3:]
    start = quats[0].copy()
    end = quats[-1].copy()
    same = np.minimum(np.linalg.norm(start-end, axis=1), np.linalg.norm(start+end, axis=1)) <= 1e-5
    wrists = []
    for pose in poses:
        world = rig.world(pose)
        chest = world[rig.index["Chest"]]
        for side in SIDES:
            upper, elbow, hand = (rig.index[f"{bone}.{side}"] for bone in ("UpperArm", "Forearm", "Hand"))
            p_elbow = world[elbow, :3, 3]
            hand_y = world[hand, 1, 3]
            direction = unit(p_elbow-world[upper, :3, 3])
            raised = max(smoothstep(chest[1, 3]-.02, chest[1, 3]+.08, hand_y),
                         smoothstep(-.55, -.15, direction[1]))
            pose[hand, 3:], angles = soften_wrist(pose[hand, 3:], raised)
            wrists.append(angles)
            if number not in KEEP_ELBOW:
                relax_upper(pose, rig, world, upper, p_elbow, chest, direction, hand_y)
    if loop:
        quats[-1, same] = quats[0, same]
    flip = np.sum(quats[1:]*quats[:-1], axis=2) < 0
    quats[1:] *= np.cumprod(np.where(flip, -1., 1.), axis=0)[:, :, None]
    after = Rotation.from_quat(quats[:, [rig.index[f"Hand.{side}"] for side in SIDES]]
                               .reshape(-1, 4)).apply(PALM_AXIS)
    angles = np.array(wrists)
    angles[:, 1] = np.degrees(np.arccos(np.clip(after[:, 1], -1, 1)))
    return angles


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("model", "body", "backup"):
        parser.add_argument("--"+key, type=Path, required=True)
    args = parser.parse_args()
    if not args.backup.exists():
        shutil.copytree(args.body, args.backup)
    index = load_json(args.backup / "index.json")
    if len(index["actions"]) != 40:
        raise ValueError("Expected 40 Q motion takes")
    index["modelSha256"] = hashlib.sha256(args.model.read_bytes()).hexdigest()
    rig = Rig(args.model, index["bones"])
    outputs, natural, seam = {}, [], {}
    for meta in index["actions"]:
        name = meta["file"]
        source = (args.backup / name).read_bytes()
        if hashlib.sha256(source).hexdigest() != meta["sha256"]:
            raise ValueError(f"Backup hash mismatch: {name}")
        number = int(meta["id"].split(".")[1])
        raw = np.frombuffer(source, dtype="<f4").copy().reshape(meta["frames"], -1)
        poses = raw[:, 1:].reshape(len(raw), len(rig.bones), 7)
        angles = edit_take(rig, poses, number, meta["loop"])
        if number not in KEEP_ELBOW and number not in (1, 37, 38):
            natural.append(angles)
        if number in (1, 3):
            seam[number] = rig.world(poses[-1 if number == 1 else 0])
        outputs[name] = raw.tobytes()
        meta["sha256"] = hashlib.sha256(outputs[name]).hexdigest()
        before, after = angles.mean(axis=0)
        print(f"{meta['id']} mean wrist bend {before:.2f}° -> {after:.2f}°, "
              f"peak {angles[:, 0].max():.2f}° -> {angles[:, 1].max():.2f}° {meta['sha256']}")

    def yaw(matrix):
        return np.degrees(np.arctan2(matrix[0, 2], matrix[2, 2]))

    for bone in ("Chest", "Head"):
        j = rig.index[bone]
        difference = (yaw(seam[1][j])-yaw(seam[3][j])+180) % 360 - 180
        print(f"001 last / 003 first {bone} world yaw difference {difference:.3f}°")
        if abs(difference) > 2:
            raise ValueError(f"{bone} yaw difference exceeds 2 degrees")
    before, after = np.concatenate(natural).mean(axis=0)
    print(f"Natural idle/walk mean wrist bend {before:.2f}° -> {after:.2f}°")
    if after > 12:
        raise ValueError("Natural idle/walk mean wrist bend exceeds 12 degrees")
    for name, source in outputs.items():
        (args.body / name).write_bytes(source)
    save_json(args.body / "index.json", index)
    print(f"VRM SHA256 {index['modelSha256']}; {len(outputs)} takes updated, 1 preserved")


if __name__ == "__main__":
    main()
