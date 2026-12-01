using System;
using System.Collections.Generic;
using UnityEngine;
using UniVRM10;

namespace SilentDeskPet.Avatar
{
    // Source coefficients are the native compressed UniversalBlendshapes curves.
    // No Mate scripts, scene objects, voice packs or chat runtime are required.
    internal static class NativeFaceLibrary
    {
        [Serializable] public sealed class Key { public float time, a, b, c, value; }
        [Serializable] public sealed class Channel { public string name; public float constant; public Key[] keys; }
        [Serializable] public sealed class Clip { public string name; public float duration; public Channel[] channels; }
        [Serializable] sealed class Document { public Clip[] clips; }
        static Dictionary<string, Clip> clips;
        static readonly Dictionary<string, string> states = new Dictionary<string, string>(StringComparer.Ordinal) {
            {"Face Loop","FACE_IDLE_1"}, {"Faceloop","FACE_RESET"}, {"Drag","FACE_DRAG"},
            {"Head Pat","FACE_SMILE"}, {"Intime Region","FACE_INTIME"}, {"Hair Stroke","FACE_HAIR_STROKE"}
        };
        static readonly Dictionary<string, ExpressionKey> expressions = new Dictionary<string, ExpressionKey>(StringComparer.Ordinal) {
            {"Blink",ExpressionKey.Blink}, {"Blink_L",ExpressionKey.BlinkLeft}, {"Blink_R",ExpressionKey.BlinkRight},
            {"Fun",ExpressionKey.Relaxed}, {"Angry",ExpressionKey.Angry}, {"Sorrow",ExpressionKey.Sad}
        };
        public static string NameForState(string name) { return name != null && states.TryGetValue(name,out var clip) ? clip : "FACE_IDLE_1"; }
        static void Load()
        {
            if (clips != null) return;
            var json = Resources.Load<TextAsset>("NativeFaces");
            if (json == null) throw new InvalidOperationException("The fixed native expression curves are missing.");
            clips = new Dictionary<string, Clip>(StringComparer.Ordinal);
            foreach (var clip in JsonUtility.FromJson<Document>(json.text).clips) clips.Add(clip.name,clip);
        }
        public static float Sample(Channel channel,float time)
        {
            var keys=channel.keys;
            if(keys==null || keys.Length==0)return channel.constant;
            int index=keys.Length-1;
            while(index>0 && keys[index].time>time)index--;
            var key=keys[index];float t=Mathf.Max(0,time-key.time);
            return ((key.a*t+key.b)*t+key.c)*t+key.value;
        }
        public static void Apply(Vrm10RuntimeExpression target,string clipName,float time,bool loop=true)
        {
            Load();
            if(target==null || clipName==null || !clips.TryGetValue(clipName,out var clip))return;
            time=loop && clip.duration>.001f ? Mathf.Repeat(time,clip.duration) : Mathf.Clamp(time,0,clip.duration);
            float relaxed = 0;
            foreach(var channel in clip.channels)
            {
                // The shipped avatar has one relaxed smile. Both native smile
                // channels use it, including the held smile during a hair stroke.
                if(channel.name=="Joy" || channel.name=="Fun")
                    relaxed=Mathf.Max(relaxed,Mathf.Clamp01(Sample(channel,time)));
                else if(expressions.TryGetValue(channel.name,out var key))
                    target.SetWeight(key,Mathf.Clamp01(Sample(channel,time)));
            }
            target.SetWeight(ExpressionKey.Relaxed,relaxed);
        }
        public static void Clear(Vrm10RuntimeExpression target)
        {
            SilentExpressions.SuppressSpeech(target);
            foreach(var entry in expressions)target.SetWeight(entry.Value,0);
            target.SetWeight(ExpressionKey.Surprised,0);
            target.SetWeight(ExpressionKey.Happy,0);
        }
    }
}
