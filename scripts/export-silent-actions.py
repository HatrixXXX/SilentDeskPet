"""Prepare the fixed Silent avatar and selected native Mate motions for the editor build.

Uses the already installed, unmodified X3.3.0 assets. Source clips are never edited.
Only humanoid clips are wrapped as bundles; script-bound face curves are sampled
by NativeFaceLibrary, without depending on Mate's Assembly-CSharp or UI.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import math
from pathlib import Path
import shutil
import struct
import sys
import zlib
import base64
import io

ROOT = Path(__file__).resolve().parent.parent
for dependency_path in (
    ROOT / ".cache/portable-distribution/python",
    ROOT / ".cache/build/avatar-typetree/python",
):
    if dependency_path.is_dir():
        sys.path.insert(0, str(dependency_path))
import UnityPy
from UnityPy.helpers.Tpk import get_typetree
from UnityPy.helpers.TypeTreeNode import TypeTreeNode

FACE_STATES = {"Face Loop": 427, "Faceloop": 429, "Drag": 425,
               "Head Pat": 481, "Intime Region": 428, "Hair Stroke": 426}
CHANNELS = ["Blink", "Blink_L", "Blink_R", "LookUp", "LookDown", "LookLeft",
            "LookRight", "Neutral", "A", "I", "U", "E", "O", "Joy", "Angry", "Sorrow", "Fun"]
HASH_NAMES = {zlib.crc32(name.encode()): name for name in CHANNELS}


def enable_editor_typetrees(serialized):
    """Restore release-layout metadata without reserializing object payloads.

    The native player stripped these trees. Editor LoadFromMemory requires them
    even when the bundle and Editor use the same Unity version. TPK's release
    layout describes the existing player bytes; an Editor layout would not.
    """
    if serialized.unity_version != "6000.2.6f2" or serialized.header.version != 22:
        raise ValueError("Unexpected native bundle serialization version")
    if serialized.ref_types:
        raise ValueError("Unexpected managed reference types in native motion bundle")
    tpk = get_typetree()
    for typ in serialized.types:
        if typ.class_id not in (74, 142):
            raise ValueError(f"Unexpected native motion bundle class {typ.class_id}")
        if typ.node is None:
            info = tpk.ClassInformation[typ.class_id].getVersionedClass(serialized.version)
            if info is None or info.ReleaseRootNode is None:
                raise ValueError(f"No native release type tree for class {typ.class_id}")
            nodes = []
            stack = [(info.ReleaseRootNode, 0)]
            while stack:
                node_id, level = stack.pop(0)
                node = tpk.NodeBuffer[node_id]
                nodes.append(TypeTreeNode(
                    m_Level=level, m_Type=tpk.StringBuffer[node.TypeName],
                    m_Name=tpk.StringBuffer[node.Name], m_ByteSize=node.ByteSize,
                    m_Version=node.Version, m_Index=len(nodes),
                    m_TypeFlags=node.TypeFlags,
                    m_MetaFlag=node.MetaFlag if node.MetaFlag < 2**31 else node.MetaFlag - 2**32,
                    m_RefTypeHash=0,
                ))
                stack = [(child, level + 1) for child in node.SubNodes] + stack
            # UnityPy's generic TPK adapter omits TypeFlags/RefTypeHash, which
            # its blob writer needs. Keep TPK's actual array flags above.
            typ.node = TypeTreeNode.from_list(nodes)
        if typ.type_dependencies is None:
            typ.type_dependencies = ()
    serialized._enable_type_tree = True


def repair_native_bundle_typetrees(destination):
    """Repair the fixed exported library without requiring old Mate installs."""
    output = ROOT / "unity/Assets/SilentDeskPet/SourceActions"
    paths = sorted(output.glob("*.bundle.bytes"))
    rows = json.loads((ROOT / "scripts/data/actions.json").read_bytes())
    expected = {row["clip"] + ".bundle.bytes" for row in selectable_actions(rows)}
    if {path.name for path in paths} != expected:
        raise ValueError("Native bundles do not match the selected action catalog")
    staging = ROOT / ".tmp/action-typetree"
    backup = staging / "original-bundles"
    repaired = staging / "repaired-bundles"
    backup.mkdir(parents=True, exist_ok=True)
    repaired.mkdir(parents=True, exist_ok=True)
    records = []
    for path in paths:
        # Do not retain Windows file handles while atomically replacing bundles.
        env = UnityPy.load(path.read_bytes())
        bundle = next(iter(env.files.values()))
        if len(bundle.files) != 1:
            raise ValueError("Unexpected serialized file count in " + path.name)
        serialized = next(iter(bundle.files.values()))
        objects = list(env.objects)
        if sorted(obj.class_id for obj in objects) != [74, 142]:
            raise ValueError("Unexpected native object list in " + path.name)
        before = {obj.path_id: hashlib.sha256(obj.get_raw_data()).hexdigest() for obj in objects}
        clip = next(obj for obj in objects if obj.class_id == 74)
        name = clip.peek_name()
        if path.name != name + ".bundle.bytes":
            raise ValueError("Native bundle filename does not match its clip")
        was_enabled = serialized._enable_type_tree
        enable_editor_typetrees(serialized)
        blob = bundle.save(packer="lz4")
        candidate = repaired / path.name
        candidate.write_bytes(blob)
        check = UnityPy.load(candidate.read_bytes())
        check_file = next(iter(next(iter(check.files.values())).files.values()))
        if not check_file._enable_type_tree or any(typ.node is None for typ in check_file.types):
            raise ValueError("Type tree metadata was not saved for " + name)
        after = {obj.path_id: hashlib.sha256(obj.get_raw_data()).hexdigest() for obj in check.objects}
        if before != after:
            raise ValueError("Native object bytes changed while repairing " + name)
        # Also check that every injected tree consumes its existing object data.
        for obj in check.objects:
            obj.read_typetree(check_read=True)
        saved = backup / path.name
        if not saved.exists():
            shutil.copy2(path, saved)
        records.append(dict(name=name, type_trees_before=was_enabled,
                            bytes_before=path.stat().st_size, bytes_after=len(blob),
                            raw_object_sha256_before=before, raw_object_sha256_after=after,
                            clip_raw_sha256=before[clip.path_id]))
    # Do not replace any inputs until every metadata repair passes byte checks.
    for path in paths:
        (repaired / path.name).replace(path)
    destination.mkdir(parents=True, exist_ok=True)
    report = dict(unity_version="6000.2.6f2", unitypy_version=UnityPy.__version__,
                  bundles=len(records), native_clip_bytes_unchanged=True,
                  raw_container_bytes_unchanged=True, records=records)
    (destination / "bundle-typetree-repair.json").write_text(json.dumps(report, indent=2), encoding="utf8")
    print(json.dumps({key: value for key, value in report.items() if key != "records"}, indent=2))


def trigger(row):
    i = row["id"]
    if i == 21: return "drag"
    if i == 1: return "intro"
    if 44 <= i <= 56: return "dance"
    if i in (32, 35, 36): return "lie"
    if 28 <= i <= 34: return "sit"
    if i in (22, 24): return "hover"
    if i in (26, 27): return "walk"
    if i in (37, 38): return "edge"
    return "idle"


def cs(text): return json.dumps(text, ensure_ascii=False)


def selectable_actions(rows):
    priority = {"drag": 0, "intro": 1, "dance": 2, "sit": 2, "lie": 2}
    kept = [r for r in rows if 1 <= r["id"] <= 64 and r["id"] not in (2, 13, 22, 23, 24, 25, 28, 31, 32, 33, 34, 35, 36, 40, 41, 42, 57, 58, 59, 60, 61, 62, 63, 64)]
    return sorted(kept, key=lambda r: (priority.get(trigger(r), 3), r["id"]))


def make_catalog(rows, destination):
    text = '''// Fixed build catalog generated by scripts/export-silent-actions.py.
using System;
using System.Collections.Generic;
namespace SilentDeskPet.Core
{
    public sealed class ActionDefinition
    {
        public string Id, Name, Category, Trigger, ClipName, BaseState, FaceState, WalkState, Manual;
        public float Speed, Duration;
        public int SourceLayer, SourceId;
        public bool Loop;
    }
    public static class ActionCatalog
    {
        public static readonly IReadOnlyList<ActionDefinition> All = Array.AsReadOnly(new ActionDefinition[]
        {
'''
    for r in selectable_actions(rows):
        t = trigger(r)
        c = "sit" if t == "lie" else t if t in ("drag", "intro", "dance", "sit") else "idle"
        fields = dict(Id=f"action.{r['id']:03}", Name={17:'待机动作16',18:'待机动作17',19:'待机动作18',20:'待机动作19',39:'待机动作14',43:'待机动作15'}.get(r['id'], r['name']), Category=c, Trigger=t,
                      ClipName=r['clip'], BaseState=r['base'], FaceState=r['face'],
                      WalkState=r['walk'], Manual=r.get('manual', ''))
        init = ", ".join(f"{k}={cs(v)}" for k, v in fields.items())
        init += f", Speed={float(r['rate']):.9g}f, Duration={float(r['duration']):.9g}f"
        init += f", SourceLayer={r['layer']}, SourceId={r['id']}, Loop={'true' if r['loop'] else 'false'}"
        # C# requires a decimal suffix for integer floating constants.
        text += "            new ActionDefinition { " + init + " },\n"
    text += '''        });
        public static ActionDefinition Find(string id)
        {
            foreach (var value in All) if (string.Equals(value.Id,id,StringComparison.Ordinal)) return value;
            return null;
        }
    }
}
'''
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(text, encoding="utf-8")


def face_data(obj):
    d = obj.read_typetree()
    binds = d['m_ClipBindingConstant']['genericBindings']
    if not binds or any(b['typeID'] != 114 for b in binds):
        raise ValueError(f"Expected script-only expression channels: {d['m_Name']}")
    data = d['m_MuscleClip']['m_Clip']['data']
    streamed = data['m_StreamedClip']; dense = data['m_DenseClip']
    keys = [[] for _ in binds]
    raw = struct.pack('<' + 'I' * len(streamed['data']), *streamed['data'])
    cursor = 0
    while cursor < len(raw):
        time, count = struct.unpack_from('<fi', raw, cursor); cursor += 8
        if count < 0 or count > len(binds): raise ValueError('Invalid streamed expression frame')
        for _ in range(count):
            index, a, b, c, value = struct.unpack_from('<iffff', raw, cursor); cursor += 20
            if math.isfinite(time) and time >= 0:
                keys[index].append(dict(time=time, a=a, b=b, c=c, value=value))
    assert cursor == len(raw)
    stream_count = streamed['curveCount']; dense_count = dense['m_CurveCount']
    channels = []
    for index, bind in enumerate(binds):
        name = HASH_NAMES.get(bind['attribute'])
        if name is None: raise ValueError(f"Unknown expression field hash {bind['attribute']}")
        constant = 0.0
        if index >= stream_count + dense_count:
            constant = data['m_ConstantClip']['data'][index - stream_count - dense_count]
        elif index >= stream_count:
            # These seven stock expression clips currently contain no dense channels.
            raise ValueError('Dense expression tracks require an explicit decoder')
        channels.append(dict(name=name, constant=constant, keys=keys[index]))
    return dict(name=d['m_Name'], duration=d['m_MuscleClip']['m_StopTime'], channels=channels)


def export(destination):
    from PIL import Image
    asset_root = ROOT / "unity/Assets/SilentDeskPet"
    output = asset_root / "SourceActions"
    output.mkdir(parents=True, exist_ok=True)
    resource = asset_root / "Resources"
    resource.mkdir(parents=True, exist_ok=True)
    source = ROOT / ".tools/MateEngine-X3.3.0/MateEngineX_Data/sharedassets0.assets"
    native = UnityPy.load(str(source))
    clips = {o.path_id: o for o in native.objects if o.type.name == 'AnimationClip'}
    rows = json.loads((ROOT / "scripts/data/actions.json").read_bytes())
    rows = selectable_actions(rows)
    for r in rows:
        d = clips[r['pathid']].read_typetree()
        r['loop'] = bool(d['m_MuscleClip']['m_LoopTime'])
        if r['clip'] in ('PET_SIT_05', 'Happy'): raise ValueError('Removed motion was selected')
    make_catalog(rows, asset_root / "Runtime/Core/ActionCatalog.cs")
    template_path = ROOT / '.tools/MateEngine-Silent/MateEngineX_Data/StreamingAssets/CustomDances/compare_pet_intro.unity3d'
    if not template_path.is_file(): raise FileNotFoundError('Prepare the existing comparison clip template first')
    unique = sorted({r['pathid'] for r in rows})
    source_hashes = {}; bodies = []; faces = []
    ids = sorted(set(unique) | set(FACE_STATES.values()))
    # Keep the short, two-blink v011 correction used by the actual current player.
    silent = UnityPy.load(str(ROOT / '.tools/MateEngine-Silent/MateEngineX_Data/sharedassets0.assets'))
    short_blink = next(o for o in silent.objects if o.path_id == 427)
    for i in ids:
        obj = short_blink if i == 427 else clips[i]
        d = obj.read_typetree(); name = d['m_Name']; raw = obj.get_raw_data()
        source_hashes[name] = hashlib.sha256(raw).hexdigest()
        binds = d['m_ClipBindingConstant']['genericBindings']
        if binds and all(b['typeID'] == 114 for b in binds):
            faces.append(face_data(obj)); continue
        if any(b['script']['m_PathID'] for b in binds): raise ValueError('Unexpected script-bound body clip '+name)
        if d.get('m_Events'): raise ValueError('Unexpected external animation event '+name)
        env = UnityPy.load(str(template_path))
        container = next(o for o in env.objects if o.type.name == 'AssetBundle')
        track = next(o for o in env.objects if o.type.name == 'AnimationClip')
        info = container.read_typetree(); bundle_name = 'silent-' + name.lower() + '.bundle'
        info['m_Name'] = info['m_AssetBundleName'] = bundle_name
        info['m_Container'][0] = ('assets/silent/' + name.lower() + '.anim', info['m_Container'][0][1])
        container.save_typetree(info); track.set_raw_data(raw)
        bundle = next(iter(env.files.values()))
        serialized = next(iter(bundle.files.values()))
        cabinet = 'CAB-' + hashlib.md5(raw).hexdigest()
        serialized.name = cabinet
        bundle.files = {cabinet: serialized}
        enable_editor_typetrees(serialized)
        blob = bundle.save(packer='lz4')
        target = output / (name + '.bundle.bytes')
        target.write_bytes(blob)
        check = UnityPy.load(str(target))
        actual = next(o for o in check.objects if o.type.name == 'AnimationClip')
        assert actual.peek_name() == name and actual.get_raw_data() == raw
        bodies.append(dict(name=name, bundle=target.name, sha256=hashlib.sha256(blob).hexdigest(), bytes=len(blob)))
    (resource/'NativeFaces.json').write_text(json.dumps(dict(clips=faces), separators=(',',':')), encoding='utf8')
    model_dir = asset_root / "Source"
    model_dir.mkdir(parents=True, exist_ok=True)
    model_source = ROOT / "models/Silent-Q-Candidate-v008.vrm"
    shutil.copyfile(model_source, model_dir / "Silent.vrm")
    model_bytes = (model_dir/'Silent.vrm').read_bytes()
    json_length = struct.unpack_from('<I',model_bytes,12)[0]
    gltf = json.loads(model_bytes[20:20+json_length]); binary = model_bytes[28+json_length:]
    masks = []
    for material in gltf['materials']:
        image_index = gltf['textures'][material['pbrMetallicRoughness']['baseColorTexture']['index']]['source']
        view = gltf['bufferViews'][gltf['images'][image_index]['bufferView']]
        image = Image.open(io.BytesIO(binary[view.get('byteOffset',0):view.get('byteOffset',0)+view['byteLength']])).convert('RGBA')
        alpha = image.getchannel('A')
        if alpha.getextrema() == (255,255): continue
        masks.append(dict(material=material['name'],width=image.width,height=image.height,
                          alpha=base64.b64encode(alpha.tobytes()).decode('ascii')))
    (resource/'FixedAlphaMasks.json').write_text(json.dumps(dict(masks=masks), separators=(',',':')),encoding='utf8')
    report = dict(logical_actions=len(rows), body_clips=len(bodies), expression_clips=len(faces),
                  body_bundle_bytes=sum(b['bytes'] for b in bodies),
                  source_clip_sha256=source_hashes, bodies=bodies,
                  model_sha256=hashlib.sha256((model_dir/'Silent.vrm').read_bytes()).hexdigest())
    destination.mkdir(parents=True, exist_ok=True)
    (destination/'action-import.json').write_text(json.dumps(report,indent=2), encoding='utf8')
    print(json.dumps({k:v for k,v in report.items() if k not in ('source_clip_sha256','bodies')},indent=2))


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--evidence', type=Path, default=ROOT/'.cache/action-export')
    p.add_argument('--repair-typetrees', action='store_true',
                   help='Repair the selected native bundles; preserve every native object byte')
    args = p.parse_args()
    if args.repair_typetrees:
        repair_native_bundle_typetrees(args.evidence)
    else:
        export(args.evidence)
