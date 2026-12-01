using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        // Positive toe pitch in the source clips exposes the rounded ball of this
        // character's foot. Keep the original foot yaw and both leg chains.
        sealed class PlantedFoot
        {
            internal Transform ankle, shin;
            internal Quaternion meshToFoot, source, drawn;
            internal Vector3 sourcePosition, drawnPosition;
            internal readonly Vector3[] solePoints = new Vector3[9];
            internal float restHeight;
            internal bool applied;
        }

        PlantedFoot[] plantedFeet;
        float plantWeight;
        int plantFrame;

        void BindFeet()
        {
            plantedFeet = null;
            plantWeight = 0f;
            plantFrame = -1;
            var feet = new PlantedFoot[2];
            for (int side = 0; side < feet.Length; side++)
            {
                string suffix = side == 0 ? ".L" : ".R";
                int ankle = BoneIndex("Foot" + suffix), shin = BoneIndex("Shin" + suffix);
                if (ankle < 0 || shin < 0) return;
                feet[side] = new PlantedFoot {
                    ankle = bones[ankle], shin = bones[shin], meshToFoot = bind[ankle].rotation,
                    restHeight = BindPosition(ankle).y
                };
                // Points on the actual heel, ball and outside edges. Nine support
                // directions cover the small range of yaw-preserving standing tilts.
                for (int sample = 0; sample < 9; sample++)
                {
                    var direction = new Vector3(.18f * (sample % 3 - 1), 1f, .18f * (sample / 3 - 1));
                    float lowest = 1e20f;
                    for (int i = 0; i < verts.Length; i++)
                    {
                        if (weights[i].boneIndex0 != ankle || weights[i].weight0 < .8f) continue;
                        float height = Vector3.Dot(verts[i], direction);
                        if (height >= lowest) continue;
                        lowest = height;
                        feet[side].solePoints[sample] = bind[ankle].MultiplyPoint3x4(verts[i]);
                    }
                    if (lowest == 1e20f) return;
                }
            }
            plantedFeet = feet;
        }

        void RestoreFeet()
        {
            if (plantedFeet == null) return;
            foreach (var foot in plantedFeet)
            {
                if (foot.applied && foot.ankle != null)
                {
                    if (Mathf.Abs(Quaternion.Dot(foot.ankle.localRotation, foot.drawn)) > .999999f)
                        foot.ankle.localRotation = foot.source;
                    if ((foot.ankle.localPosition - foot.drawnPosition).sqrMagnitude < 1e-10f)
                        foot.ankle.localPosition = foot.sourcePosition;
                }
                foot.applied = false;
            }
        }

        static float SoleHeight(PlantedFoot foot, Vector3 up)
        {
            float low = 1e20f;
            foreach (var p in foot.solePoints)
                low = Mathf.Min(low, Vector3.Dot(foot.ankle.TransformPoint(p), up));
            return low;
        }

        void FitFeet()
        {
            if (plantedFeet == null || skin == null) return;
            var mesh = skin.transform;
            var up = mesh.up;
            float maxLift = 0f, minLift = 1e20f, minimumShin = 1f;
            foreach (var foot in plantedFeet)
            {
                if (foot.ankle == null || foot.shin == null) return;
                float lift = mesh.InverseTransformPoint(foot.ankle.position).y - foot.restHeight;
                maxLift = Mathf.Max(maxLift, lift);
                minLift = Mathf.Min(minLift, lift);
                minimumShin = Mathf.Min(minimumShin, Vector3.Dot((foot.shin.position - foot.ankle.position).normalized, up));
            }
            float doubleSupport = (1f - Mathf.InverseLerp(.013f, .034f, maxLift)) *
                                  (1f - Mathf.InverseLerp(.019f, .040f, maxLift - minLift)) *
                                  Mathf.InverseLerp(.68f, .85f, minimumShin);
            if (plantFrame != Time.frameCount)
            {
                // No stale easing on a clip seek. Release a lifted foot immediately,
                // then settle smoothly back onto the floor on the next landing.
                plantWeight = plantFrame + 1 != Time.frameCount ? doubleSupport :
                    Mathf.Min(doubleSupport, plantWeight + 10f * Time.unscaledDeltaTime);
                plantFrame = Time.frameCount;
            }
            if (plantWeight < .001f) return;
            foreach (var foot in plantedFeet)
            {
                var soleFrame = foot.ankle.rotation * foot.meshToFoot;
                var forward = soleFrame * Vector3.forward;
                var level = (forward - up * Vector3.Dot(forward, up)).normalized;
                if (level.sqrMagnitude < .5f) continue;
                float currentPitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(forward, up), -1f, 1f)) * 57.29578f;
                // Extended toes, kicks and kneeling poses retain the source articulation.
                float flatStance = plantWeight * (1f - Mathf.InverseLerp(22f, 38f, Mathf.Abs(currentPitch)));
                if (flatStance < .001f) continue;
                var targetSole = Quaternion.LookRotation((level - .079f * up).normalized, up);
                var delta = targetSole * Quaternion.Inverse(soleFrame);
                foot.source = foot.ankle.localRotation;
                foot.sourcePosition = foot.ankle.localPosition;
                float support = SoleHeight(foot, up);
                float angle = 114.59156f * Mathf.Acos(Mathf.Clamp01(Mathf.Abs(delta.w)));
                foot.ankle.rotation = Quaternion.Slerp(Quaternion.identity, delta, Mathf.Clamp01(24f / Mathf.Max(angle, .001f))) *
                                      foot.ankle.rotation;
                foot.ankle.localRotation = Quaternion.Slerp(foot.source, foot.ankle.localRotation, flatStance);
                // The change of pitch pivots around the ankle. Translate only this
                // foot just enough to keep the support point where the clip put it.
                float shift = support - SoleHeight(foot, up);
                float maxShift = .018f * Vector3.Distance(mesh.TransformPoint(Vector3.up), mesh.position) * flatStance;
                foot.ankle.position += up * Mathf.Clamp(shift, -maxShift, maxShift);
                foot.drawn = foot.ankle.localRotation;
                foot.drawnPosition = foot.ankle.localPosition;
                foot.applied = true;
            }
        }
    }
}
