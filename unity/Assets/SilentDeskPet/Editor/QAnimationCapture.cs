using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SilentDeskPet.Avatar;
using SilentDeskPet.Core;
using UniGLTF;
using UniVRM10;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SilentDeskPet.Editor
{
    // This authoring tool drives original bundle clips, never serialized copies.
    // Keep it outside Assets while editing; the parent installs the stable file.
    public static class QAnimationCapture
    {
        const string ProjectRoot = "E:/Buffer/SilentDeskPet";
        const string SupportedVrmVersion = "0.128.3";

        [Serializable] sealed class PackageVersion { public string version; }
        [Serializable] sealed class BoneInfo
        {
            public int index, parentIndex;
            public string name, path, humanoid, controlPath;
            public float[] restWorld, restLocal, restPosition, restRotation, restScale;
            public float[] controlRestWorld, controlRestLocal;
        }
        [Serializable] sealed class RigInfo
        {
            public string schema = "SilentDeskPet.QMotionRig.v1";
            public string stage, sourceModelSha256, matrixLayout = "row-major; column vectors; translation at [3,7,11]";
            public string units = "meter", coordinates = "Unity left-handed: +X right, +Y up, +Z forward";
            public string quaternionLayout = "x,y,z,w";
            public float[] unityToCanonicalBlender = { 1,0,0,0, 0,0,1,0, 0,1,0,0, 0,0,0,1 };
            public string basisNotice = "Canonical Blender is right-handed X-right/Y-forward/Z-up. Align this basis to the actual Blender model; do not assume its authored front or bone roll.";
            public BoneInfo[] bones;
        }
        [Serializable] sealed class BonePose
        {
            public float[] world, local, position, rotation, scale;
        }
        [Serializable] sealed class Frame
        {
            public string actionId, clip;
            public int frame;
            public double wallTime, unwrappedClipTime, clipTime, phase;
            public BonePose[] poses;
        }
        [Serializable] sealed class MotionInfo
        {
            public string actionId, name, clip, sourceBundleSha256, framesFile, durationNote;
            public int sourceLayer, sourceId, frameCount;
            public bool loop;
            public float speed, clipLength, clipFrameRate, previewDuration;
            public double bodyCycleDuration, sampledDuration;
            public float maxWorldMatrixChangeFromFirstFrame;
        }
        [Serializable] sealed class Manifest
        {
            public string schema = "SilentDeskPet.QMotionCapture.v1";
            public string stage, status = "incomplete", unityVersion, vrmVersion, modelPath, modelSha256, createdUtc;
            public string pipeline = "Original bundle AnimationClip -> AnimationClipPlayable -> UniVRM humanoid control rig -> original control-rig transfer -> actual skin-bone transforms";
            public string transfer = "UniVRM 0.128.3 Vrm10RuntimeControlRig.Process (internal method, invoked without reimplementation)";
            public string rigFile = "rig.json", error;
            public bool clipCloned = false, clipSerialized = false, runtimeContactRepair = false;
            public bool springs = false, constraints = false, gaze = false, expressions = false, footIK = false, rootMotion = false;
            public int fps;
            public List<MotionInfo> motions = new List<MotionInfo>();
        }
        sealed class SavedTransform
        {
            public Transform target;
            public Vector3 position, scale;
            public Quaternion rotation;
            public SavedTransform(Transform value)
            { target = value; position = value.localPosition; rotation = value.localRotation; scale = value.localScale; }
            public void Restore()
            { target.localPosition = position; target.localRotation = rotation; target.localScale = scale; }
        }

        [MenuItem("SilentDeskPet/Q adaptation/Capture original first batch")]
        public static void Run()
        {
            try
            {
                Capture();
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }

        static void Capture()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Capture runs in Edit Mode in a separate authoring scene.");
            string modelPath = Path.GetFullPath(Arg("-sdpCaptureModel", Path.Combine(Application.dataPath, "SilentDeskPet/Source/Silent.vrm")));
            string stage = Arg("-sdpCaptureStage", "baseline");
            if (stage != "baseline" && stage != "candidate-raw") throw new ArgumentException("Stage must be baseline or candidate-raw; this tool does not perform adaptation.");
            int fps = int.Parse(Arg("-sdpCaptureFps", "30"), CultureInfo.InvariantCulture);
            if (fps < 1 || fps > 120) throw new ArgumentOutOfRangeException("fps");
            string output = Path.GetFullPath(Arg("-sdpCaptureOut", Path.Combine(ProjectRoot, "ModelWork/QAdaptation/Motions/Captures/" + stage + "-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ"))));
            string owned = Path.GetFullPath(Path.Combine(ProjectRoot, "ModelWork/QAdaptation/Motions")) + Path.DirectorySeparatorChar;
            if (!output.StartsWith(owned, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Capture output must be inside the owned Motions directory.");
            if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()) throw new IOException("Refusing to overwrite an existing capture: " + output);
            if (!File.Exists(modelPath)) throw new FileNotFoundException("VRM source does not exist.", modelPath);
            string package = Path.GetFullPath(Path.Combine(Application.dataPath, "../Packages/com.vrmc.vrm/package.json"));
            string vrmVersion = JsonUtility.FromJson<PackageVersion>(File.ReadAllText(package)).version;
            if (vrmVersion != SupportedVrmVersion) throw new InvalidOperationException("Review the native control-rig API before using another UniVRM version.");
            var transfer = typeof(Vrm10RuntimeControlRig).GetMethod("Process", BindingFlags.Instance | BindingFlags.NonPublic);
            if (transfer == null || transfer.GetParameters().Length != 0) throw new MissingMethodException("The pinned UniVRM control-rig transfer is unavailable.");
            var actions = SelectActions();
            Directory.CreateDirectory(output);
            var manifest = new Manifest { stage = stage, unityVersion = Application.unityVersion, vrmVersion = vrmVersion,
                modelPath = modelPath, modelSha256 = HashFile(modelPath), createdUtc = DateTime.UtcNow.ToString("o"), fps = fps };
            string manifestPath = Path.Combine(output, "manifest.json");
            WriteJson(manifestPath, manifest);
            Vrm10Instance model = null;
            Vrm10RuntimeControlRig control = null;
            UnityEngine.Avatar generatedAvatar = null;
            GameObject controlRoot = null;
            Scene previewScene = default;
            try
            {
                previewScene = EditorSceneManager.NewPreviewScene();
                // No Vrm10Runtime is constructed: no expressions, LookAt, constraints,
                // secondary motion, or application repairs can alter this body baseline.
                model = Vrm10.LoadPathAsync(modelPath, canLoadVrm0X: true,
                    controlRigGenerationOption: ControlRigGenerationOption.None,
                    showMeshes: false, awaitCaller: new ImmediateCaller(),
                    springboneRuntime: new Vrm10NopSpringboneRuntime()).GetAwaiter().GetResult();
                if (model == null) throw new InvalidOperationException("VRM import returned no model.");
                SceneManager.MoveGameObjectToScene(model.gameObject, previewScene);
                model.UpdateType = Vrm10Instance.UpdateTypes.None;
                model.enabled = false;
                var bones = CollectSkinBones(model);
                control = new Vrm10RuntimeControlRig(model.Humanoid, model.transform);
                var animator = control.ControlRigAnimator;
                if (animator == null || animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman)
                    throw new InvalidOperationException("The generated control rig has no valid humanoid Avatar.");
                generatedAvatar = animator.avatar;
                controlRoot = control.GetBoneTransform(HumanBodyBones.Hips).parent.gameObject;
                animator.runtimeAnimatorController = null;
                animator.applyRootMotion = false;
                animator.fireEvents = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.enabled = true;
                var saved = model.GetComponentsInChildren<Transform>(true).Select(t => new SavedTransform(t)).ToArray();
                var rig = BuildRig(model, control, bones, stage, manifest.modelSha256);
                WriteJson(Path.Combine(output, "rig.json"), rig);
                foreach (var action in actions)
                {
                    foreach (var state in saved) state.Restore();
                    MotionInfo motion = CaptureMotion(action, model, control, animator, bones, transfer, fps, output);
                    manifest.motions.Add(motion);
                    WriteJson(manifestPath, manifest);
                    Debug.Log("Q baseline captured " + action.Id + " / " + action.ClipName + ": " + motion.frameCount + " frames");
                }
                manifest.status = "complete";
            }
            catch (Exception error)
            {
                manifest.status = "failed";
                manifest.error = error.GetType().Name + ": " + error.Message;
                throw;
            }
            finally
            {
                WriteJson(manifestPath, manifest);
                // UniVRM's control.Dispose uses runtime Destroy. Explicit authoring
                // cleanup avoids that deferred-destruction API in Edit Mode.
                if (generatedAvatar != null) Object.DestroyImmediate(generatedAvatar);
                if (controlRoot != null) Object.DestroyImmediate(controlRoot);
                if (model != null) Object.DestroyImmediate(model.gameObject);
                if (previewScene.IsValid()) EditorSceneManager.ClosePreviewScene(previewScene);
            }
            Debug.Log("Q capture complete (raw " + stage + ", not adapted): " + output);
        }

        static MotionInfo CaptureMotion(ActionDefinition action, Vrm10Instance model, Vrm10RuntimeControlRig control,
            Animator animator, Transform[] bones, MethodInfo transfer, int fps, string output)
        {
            string bundlePath = Path.Combine(Application.dataPath, "SilentDeskPet/SourceActions/" + action.ClipName + ".bundle.bytes");
            byte[] bytes = File.ReadAllBytes(bundlePath);
            AnimationClip clip = NativeMotionLibrary.ReadOriginal(bytes, action.ClipName);
            var graph = PlayableGraph.Create("Q native capture " + action.Id);
            try
            {
                if (!(action.Speed > 0) || !(action.Duration > 0)) throw new InvalidDataException("Invalid native action timing.");
                var info = new MotionInfo { actionId = action.Id, name = action.Name, clip = action.ClipName,
                    sourceLayer = action.SourceLayer, sourceId = action.SourceId, sourceBundleSha256 = Hash(bytes),
                    clipLength = clip.length, clipFrameRate = clip.frameRate, speed = action.Speed, loop = action.Loop,
                    previewDuration = action.Duration, bodyCycleDuration = clip.length / (double)action.Speed,
                    sampledDuration = action.Duration, frameCount = (int)Math.Ceiling(action.Duration * (double)fps) + 1,
                    framesFile = action.Id + ".frames.jsonl",
                    durationNote = action.ClipName == "PET_POSE_3" ? "Body clip is 5 seconds; capture the catalog's 10.0333338-second preview with body wrapping at 5 seconds." : "Catalog wall-clock duration; clip time = wall time * original speed, wrapped/clamped by action.Loop." };
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false);
                playable.SetApplyPlayableIK(false);
                playable.SetDuration(double.MaxValue);
                var outputPlayable = AnimationPlayableOutput.Create(graph, "Raw original humanoid", animator);
                outputPlayable.SetSourcePlayable(playable);
                graph.Play();
                var frame = new Frame { actionId = action.Id, clip = action.ClipName, poses = new BonePose[bones.Length] };
                float[][] firstWorld = new float[bones.Length][];
                for (int b = 0; b < bones.Length; b++) frame.poses[b] = new BonePose();
                using (var writer = new StreamWriter(Path.Combine(output, info.framesFile), false, new UTF8Encoding(false), 65536))
                {
                    for (int index = 0; index < info.frameCount; index++)
                    {
                        double wall = Math.Min(index / (double)fps, info.sampledDuration);
                        double unwrapped = wall * action.Speed;
                        double time = action.Loop ? unwrapped % clip.length : Math.Min(unwrapped, Math.Max(0, clip.length - 0.000001));
                        playable.SetTime(time);
                        graph.Evaluate(0);
                        transfer.Invoke(control, null);
                        frame.frame = index; frame.wallTime = wall; frame.unwrappedClipTime = unwrapped;
                        frame.clipTime = time; frame.phase = time / clip.length;
                        for (int b = 0; b < bones.Length; b++)
                        {
                            var t = bones[b]; var pose = frame.poses[b];
                            pose.world = Matrix(t.localToWorldMatrix);
                            pose.local = Matrix(Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale));
                            pose.position = Vector(t.localPosition); pose.rotation = QuaternionValues(t.localRotation); pose.scale = Vector(t.localScale);
                            if (index == 0) firstWorld[b] = (float[])pose.world.Clone();
                            else for (int element = 0; element < 16; element++) info.maxWorldMatrixChangeFromFirstFrame = Mathf.Max(info.maxWorldMatrixChangeFromFirstFrame, Mathf.Abs(pose.world[element] - firstWorld[b][element]));
                        }
                        writer.WriteLine(JsonUtility.ToJson(frame));
                    }
                }
                return info;
            }
            finally
            {
                if (graph.IsValid()) graph.Destroy();
                Object.DestroyImmediate(clip);
            }
        }

        static Transform[] CollectSkinBones(Vrm10Instance model)
        {
            var needed = new HashSet<Transform> { model.transform };
            foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var bone in renderer.bones) AddAncestors(needed, bone, model.transform);
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                if (model.TryGetBoneTransform((HumanBodyBones)i, out var bone)) AddAncestors(needed, bone, model.transform);
            var result = model.GetComponentsInChildren<Transform>(true).Where(needed.Contains).ToArray();
            if (result.Length < 16) throw new InvalidOperationException("The source has too few actual skin bones for a humanoid capture.");
            return result;
        }
        static void AddAncestors(HashSet<Transform> needed, Transform value, Transform root)
        {
            while (value != null) { needed.Add(value); if (value == root) return; value = value.parent; }
        }
        static RigInfo BuildRig(Vrm10Instance model, Vrm10RuntimeControlRig control, Transform[] bones, string stage, string hash)
        {
            var indices = bones.Select((t, index) => new { t, index }).ToDictionary(x => x.t, x => x.index);
            var humanoids = new Dictionary<Transform, HumanBodyBones>();
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                if (model.TryGetBoneTransform((HumanBodyBones)i, out var bone)) humanoids[bone] = (HumanBodyBones)i;
            var rig = new RigInfo { stage = stage, sourceModelSha256 = hash, bones = new BoneInfo[bones.Length] };
            for (int i = 0; i < bones.Length; i++)
            {
                var t = bones[i];
                var record = new BoneInfo { index = i, parentIndex = t.parent != null && indices.TryGetValue(t.parent, out int parent) ? parent : -1,
                    name = t.name, path = TransformPath(t, model.transform), humanoid = "", controlPath = "",
                    restWorld = Matrix(t.localToWorldMatrix), restLocal = Matrix(Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale)),
                    restPosition = Vector(t.localPosition), restRotation = QuaternionValues(t.localRotation), restScale = Vector(t.localScale) };
                if (humanoids.TryGetValue(t, out var human))
                {
                    record.humanoid = human.ToString();
                    var driven = control.GetBoneTransform(human);
                    if (driven != null) { record.controlPath = TransformPath(driven, model.transform); record.controlRestWorld = Matrix(driven.localToWorldMatrix); record.controlRestLocal = Matrix(Matrix4x4.TRS(driven.localPosition, driven.localRotation, driven.localScale)); }
                }
                rig.bones[i] = record;
            }
            return rig;
        }
        static List<ActionDefinition> SelectActions()
        {
            var body = ActionCatalog.All.Where(a => a.SourceLayer == 0 || a.SourceLayer == 4).ToList();
            string requested = Arg("-sdpCaptureActions", "");
            if (!string.IsNullOrWhiteSpace(requested))
            {
                var result = new List<ActionDefinition>();
                foreach (string id in requested.Split(',')) result.Add(body.Single(a => a.Id == id.Trim()));
                if (result.Select(a => a.Id).Distinct().Count() != result.Count) throw new ArgumentException("Duplicate requested body action IDs.");
                return result;
            }
            if (Environment.GetCommandLineArgs().Contains("-sdpCaptureAll")) return body;
            string[] clips = { "PET_IDLE_2", "PET_WALK_RIGHT", "PET_INTRO", "PET_SIT_01" };
            var first = clips.Select(name => body.First(a => a.ClipName == name)).ToList();
            first.Add(body.First(a => a.Category == "dance"));
            return first;
        }
        static string TransformPath(Transform value, Transform root)
        {
            var pieces = new List<string>();
            while (value != null) { pieces.Add(Uri.EscapeDataString(value.name) + "#" + value.GetSiblingIndex()); if (value == root) break; value = value.parent; }
            pieces.Reverse(); return string.Join("/", pieces);
        }
        static string Arg(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
        }
        static float[] Matrix(Matrix4x4 value)
        {
            var result = new float[16];
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) { float v = value[r, c]; if (float.IsNaN(v) || float.IsInfinity(v)) throw new InvalidDataException("Nonfinite bone matrix."); result[r * 4 + c] = v; }
            return result;
        }
        static float[] Vector(Vector3 value) => new[] { value.x, value.y, value.z };
        static float[] QuaternionValues(Quaternion value) => new[] { value.x, value.y, value.z, value.w };
        static string HashFile(string path) { using (var stream = File.OpenRead(path)) using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static string Hash(byte[] data) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }
        static void WriteJson(string path, object value) => File.WriteAllText(path, JsonUtility.ToJson(value, true), new UTF8Encoding(false));
    }
}
