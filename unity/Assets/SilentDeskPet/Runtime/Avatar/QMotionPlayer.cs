using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // The library stores poses on the actual skin bones after humanoid retargeting.
    // Frame times already include each Mate profile's playback speed.
    public sealed class QMotionPlayer
    {
        [Serializable] public sealed class Entry
        {
            public string id, file, sha256;
            public int frames;
            public float duration;
            public bool loop;
        }

        [Serializable] sealed class Index
        {
            public string schema, modelSha256;
            public string[] bones;
            public Entry[] actions;
        }

        sealed class Library
        {
            internal readonly Index Index;
            internal readonly Dictionary<string, Entry> Entries;
            internal readonly Dictionary<string, float[]> Clips = new Dictionary<string, float[]>();
            readonly string folder;

            internal Library(string folder, string hash)
            {
                this.folder = folder;
                Index = JsonUtility.FromJson<Index>(File.ReadAllText(Path.Combine(folder, "index.json")));
                if (Index == null || Index.schema != "SilentDeskPet.QMotion.v1" ||
                    !string.Equals(Index.modelSha256, hash, StringComparison.OrdinalIgnoreCase) ||
                    Index.bones == null || Index.bones.Length == 0 || Index.actions == null)
                    throw new InvalidDataException("Q motion library and character do not match.");
                Entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
                foreach (Entry entry in Index.actions) Entries.Add(entry.id, entry);
            }

            internal float[] Load(Entry clip)
            {
                if (Clips.TryGetValue(clip.id, out var data)) return data;
                string path = Path.GetFullPath(Path.Combine(folder, clip.file));
                if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid Q motion file name for " + clip.id);
                int stride = 1 + Index.bones.Length * 7;
                byte[] bytes = File.ReadAllBytes(path);
                if (clip.frames < 2 || bytes.Length != checked(clip.frames * stride * sizeof(float)))
                    throw new InvalidDataException("Invalid track length for " + clip.id);
                using (var sha=SHA256.Create())
                {
                    string hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                    if(!string.Equals(clip.sha256,hash,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Q track checksum mismatch for " + clip.id);
                }
                data = new float[bytes.Length / sizeof(float)];
                Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
                for (int i = 0; i < data.Length; ++i)
                    if (float.IsNaN(data[i]) || float.IsInfinity(data[i]))
                        throw new InvalidDataException("Nonfinite Q motion track in " + clip.id);
                for (int frame = 1; frame < clip.frames; ++frame)
                    if (data[frame * stride] <= data[(frame - 1) * stride])
                        throw new InvalidDataException("Invalid Q frame times in " + clip.id);
                if (data[0] != 0 || Mathf.Abs(data[(clip.frames - 1) * stride] - clip.duration) > .001f)
                    throw new InvalidDataException("Invalid Q clip duration for " + clip.id);
                Clips.Add(clip.id, data);
                return data;
            }
        }

        static readonly Dictionary<string, Library> libraries = new Dictionary<string, Library>();
        readonly Library library;
        readonly Transform[] bones;
        readonly Vector3[] outgoingPositions;
        readonly Quaternion[] outgoingRotations;
        public void CapturePose()
        {
            for (int i=0; i<bones.Length; i++)
            {
                outgoingPositions[i]=bones[i].localPosition;
                outgoingRotations[i]=bones[i].localRotation;
            }
        }
        public void BlendFromCapture(float amount)
        {
            if (amount >= 1) return;
            amount = Mathf.SmoothStep(0, 1, amount);
            for (int i=0; i<bones.Length; i++)
            {
                bones[i].localPosition = Vector3.Lerp(outgoingPositions[i], bones[i].localPosition, amount);
                bones[i].localRotation = Quaternion.Slerp(outgoingRotations[i], bones[i].localRotation, amount);
            }
        }
        public Vector3 PlanarOffset { get; private set; }
        public Transform RootBone => bones[0];
        internal Transform[] BodyBones => bones;
        public Transform Bone(string name)
        {
            for(int i=0;i<bones.Length;i++)if(library.Index.bones[i]==name)return bones[i];
            return null;
        }
        public float Duration(string id) => library.Entries.TryGetValue(id, out var entry) ? entry.duration : 0;

        public QMotionPlayer(Transform root, string hash, string directory)
        {
            string folder = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
            string key = folder + "|" + hash;
            if (!libraries.TryGetValue(key, out var loaded))
                libraries.Add(key, loaded = new Library(folder, hash));
            library = loaded;
            var actual = new HashSet<Transform>();
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var bone in skin.bones)
                    for (Transform t = bone; t != null && t != root; t = t.parent)
                        actual.Add(t);
            var names = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (Transform t in actual) names.Add(t.name, t);
            bones = library.Index.bones.Select(name => names.TryGetValue(name, out var t)
                ? t : throw new InvalidDataException("Missing Q motion skin bone " + name)).ToArray();
            outgoingPositions = new Vector3[bones.Length];
            outgoingRotations = new Quaternion[bones.Length];
        }

        public bool Apply(string actionId, float seconds)
        {
            if (!library.Entries.TryGetValue(actionId, out var clip)) return false;
            float[] values = library.Load(clip);
            int stride = 1 + bones.Length * 7;
            float t = clip.loop && seconds > clip.duration ? Mathf.Repeat(seconds, clip.duration) : Mathf.Clamp(seconds, 0, clip.duration);
            int lo = 0, hi = clip.frames - 1;
            while (hi - lo > 1)
            {
                int mid = lo + (hi - lo) / 2;
                if (values[mid * stride] <= t) lo = mid;
                else hi = mid;
            }
            int a = lo * stride, b = hi * stride;
            float f = Mathf.InverseLerp(values[a], values[b], t);
            for (int i = 0; i < bones.Length; ++i)
            {
                int p = a + 1 + i * 7, q = b + 1 + i * 7;
                var position = Vector3.LerpUnclamped(Position(values, p), Position(values, q), f);
                var rotation = Quaternion.SlerpUnclamped(Rotation(values, p + 3), Rotation(values, q + 3), f);
                if(i==0)
                {
                    var first=Position(values,1);
                    PlanarOffset=new Vector3(position.x-first.x,0,position.z-first.z);
                }
                bones[i].localPosition = position;
                bones[i].localRotation = rotation;
            }
            return true;
        }

        static Vector3 Position(float[] data, int i) => new Vector3(data[i], data[i+1], data[i+2]);
        static Quaternion Rotation(float[] data, int i) => new Quaternion(data[i], data[i+1], data[i+2], data[i+3]);
    }
}
