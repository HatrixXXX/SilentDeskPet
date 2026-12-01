using System;
using System.Collections.Generic;
using SilentDeskPet.Core;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // Fixed shipped motion data only. Native AnimationClip objects must never
    // pass through Object.Instantiate or Editor asset serialization: that drops
    // their player-baked muscle payload. Actors share these immutable objects;
    // every actor still owns its AnimatorControllerPlayable and graph state.
    public static class NativeMotionLibrary
    {
        public const string ResourceFolder = "NativeActions";
        static readonly IReadOnlyList<string> names = BuildNames();
        static readonly Dictionary<string, AnimationClip> originals = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
        static RuntimeAnimatorController template;
        static AnimatorOverrideController sharedController;

        public static IReadOnlyList<string> ClipNames => names;
        public static string StateName(string actionId) => actionId.Replace('.', '_');
        static IReadOnlyList<string> BuildNames()
        {
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var action in ActionCatalog.All)
                if (action.SourceLayer == 0 || action.SourceLayer == 4) unique.Add(action.ClipName);
            var result = new List<string>(unique);
            result.Sort(StringComparer.Ordinal);
            return result.AsReadOnly();
        }
        static void RequireFixedName(string name)
        {
            for (int i = 0; i < names.Count; i++) if (string.Equals(name, names[i], StringComparison.Ordinal)) return;
            throw new ArgumentException("Unknown fixed native motion: " + name, nameof(name));
        }

        // Also used by the Editor's technical validation. The caller owns the
        // returned original when invoking this method directly, outside cache.
        public static AnimationClip ReadOriginal(byte[] bytes, string name)
        {
            RequireFixedName(name);
            var bundle = AssetBundle.LoadFromMemory(bytes);
            if (bundle == null) throw new InvalidOperationException("Cannot load fixed native motion bundle: " + name);
            bool retained = false;
            try
            {
                var clips = bundle.LoadAllAssets<AnimationClip>();
                if (clips.Length != 1 || clips[0].name != name)
                    throw new InvalidOperationException("Unexpected animation in fixed bundle: " + name);
                var clip = clips[0];
                if (!clip.humanMotion || clip.legacy || clip.empty || clip.length <= 0)
                    throw new InvalidOperationException("Fixed native motion lost its humanoid muscle data: " + name);
                retained = true;
                return clip;
            }
            finally
            {
                // Unload the archive, retaining the exact loaded clip object.
                bundle.Unload(!retained);
            }
        }
        public static AnimationClip GetOriginal(string name)
        {
            RequireFixedName(name);
            if (originals.TryGetValue(name, out var loaded) && loaded != null) return loaded;
            var data = Resources.Load<TextAsset>(ResourceFolder + "/" + name);
            if (data == null) throw new InvalidOperationException("Missing shipped native motion bundle: " + name);
            try
            {
                loaded = ReadOriginal(data.bytes, name);
                originals[name] = loaded;
                return loaded;
            }
            finally { Resources.UnloadAsset(data); }
        }
        public static AnimatorOverrideController ControllerFor(RuntimeAnimatorController source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (sharedController != null)
            {
                if (source != template && source != sharedController)
                    throw new InvalidOperationException("The fixed avatar must use its generated motion controller.");
                return sharedController;
            }
            var result = new AnimatorOverrideController(source) { name = "Silent native motions" };
            try
            {
                var replacements = new List<KeyValuePair<AnimationClip, AnimationClip>>(result.overridesCount);
                result.GetOverrides(replacements);
                var used = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < replacements.Count; i++)
                {
                    var placeholder = replacements[i].Key;
                    if (placeholder == null) throw new InvalidOperationException("The fixed motion controller contains an empty placeholder.");
                    replacements[i] = new KeyValuePair<AnimationClip, AnimationClip>(placeholder, GetOriginal(placeholder.name));
                    used.Add(placeholder.name);
                }
                if (used.Count != names.Count)
                    throw new InvalidOperationException("The generated controller does not cover all fixed native motions.");
                result.ApplyOverrides(replacements);
                template = source;
                sharedController = result;
                return result;
            }
            catch
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(result);
                else UnityEngine.Object.DestroyImmediate(result);
                throw;
            }
        }
    }
}
