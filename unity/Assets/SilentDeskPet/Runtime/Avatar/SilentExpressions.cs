using System;
using System.Runtime.CompilerServices;
using UniVRM10;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public static class SilentExpressions
    {
        static readonly ExpressionKey Blink = ExpressionKey.Blink;
        static readonly ExpressionKey Left = ExpressionKey.BlinkLeft, Right = ExpressionKey.BlinkRight;
        static readonly ExpressionKey[] OtherEmotions = { ExpressionKey.Angry, ExpressionKey.Sad };
        static readonly ExpressionKey[] Visemes = { ExpressionKey.Aa, ExpressionKey.Ih, ExpressionKey.Ou, ExpressionKey.Ee, ExpressionKey.Oh };
        static readonly ConditionalWeakTable<Vrm10Instance, Face> faces = new ConditionalWeakTable<Vrm10Instance, Face>();

        sealed class Face
        {
            internal readonly ExpressionRhythm rhythm;

            internal Face(Vrm10Instance avatar)
            {
                rhythm = new ExpressionRhythm(unchecked(Environment.TickCount * 31 + avatar.GetInstanceID()), Time.realtimeSinceStartupAsDouble);
            }
        }

        static bool IsSilent(Vrm10Instance avatar)
        {
            if (avatar == null || avatar.Vrm == null || avatar.Vrm.Meta == null) return false;
            var meta = avatar.Vrm.Meta;
            return meta.Name == "Silent" && meta.Authors != null && meta.Authors.Contains("SilentDeskPet");
        }

        static Face GetFace(Vrm10Instance avatar)
        {
            if (faces.TryGetValue(avatar, out var face)) return face;
            face = new Face(avatar);
            faces.Add(avatar, face);
            return face;
        }

        internal static void SuppressSpeech(Vrm10RuntimeExpression input)
        {
            if (input == null) return;
            foreach (var key in Visemes) input.SetWeight(key, 0);
        }

        // Filters native inputs and adds per-character blink timing before the VRM expression mixer.
        public static void AfterNativeFace(Vrm10Instance avatar, Vrm10RuntimeExpression input, bool allowRelaxed=true, bool allowSurprised=true, bool allowAutoMood=true)
        {
            if (input == null) return;
            SuppressSpeech(input);
            if (!IsSilent(avatar)) return;
            input.SetWeight(ExpressionKey.Happy, 0);
            input.SetWeight(ExpressionKey.Relaxed, 0);
            input.SetWeight(ExpressionKey.Surprised, 0);
            foreach (var key in OtherEmotions) input.SetWeight(key, 0);
            input.SetWeight(Left, 0);
            input.SetWeight(Right, 0);
            float lidInput = input.GetWeight(Blink);
            var rhythm = GetFace(avatar).rhythm;
            rhythm.Step(Time.realtimeSinceStartupAsDouble, lidInput, false, false, false, false, false);
            if (rhythm.AutoBlink > lidInput) input.SetWeight(Blink, rhythm.AutoBlink);
            return;
        }
    }
}
