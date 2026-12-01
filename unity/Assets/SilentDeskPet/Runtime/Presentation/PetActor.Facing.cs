using System;
using SilentDeskPet.Avatar;
using UniVRM10;
using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed partial class PetActor
    {
        Transform facingHead, facingNeck, facingChest;
        bool facingSuppressedForTurn;
        [Serializable] sealed class EyeOffset
        {
            public string modelSha256;
            public int vertexCount;
            public int[] indices;
            public float[] weights;
            public float downMeters;
        }
        SkinnedMeshRenderer facingEyeSkin;
        Mesh facingEyeMesh;
        int facingEyeShape;

        void CalibrateStandingFacing()
        {
            if(qMotion==null)return;
            facingHead=qMotion.Bone("Head");facingNeck=qMotion.Bone("Neck");facingChest=qMotion.Bone("Chest");
            if(facingChest==null)return;
            // Measure on the authored standing pose, after the import orientation has been corrected.
            var forward=facingChest.forward;
            float yaw=Mathf.Atan2(forward.x,-forward.z)*Mathf.Rad2Deg;
            model.RotateAround(transform.position,Vector3.up,yaw);
            var resource=Resources.Load<TextAsset>("QEyeOffset");
            var profile=resource==null?null:JsonUtility.FromJson<EyeOffset>(resource.text);
            var identity=model.GetComponent<FixedAvatarSource>();
            if(profile==null || identity==null || !string.Equals(profile.modelSha256,identity.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Eye offset and fixed character do not match.");
            if(profile.indices==null || profile.weights==null || profile.indices.Length!=profile.weights.Length ||
                profile.downMeters<0 || profile.downMeters>.003f)
                throw new InvalidOperationException("Invalid resting eye offset profile.");
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())
                if(skin.name=="Q.Body")facingEyeSkin=skin;
            if(facingEyeSkin==null || facingEyeSkin.sharedMesh.vertexCount!=profile.vertexCount)
                throw new InvalidOperationException("Eye offset vertex layout does not match the body mesh.");
            facingEyeMesh=Instantiate(facingEyeSkin.sharedMesh);
            facingEyeMesh.name="Silent calibrated eyes";
            var delta=new Vector3[profile.vertexCount];
            for(int i=0;i<profile.indices.Length;i++)
            {
                if(profile.indices[i]<0 || profile.indices[i]>=delta.Length || float.IsNaN(profile.weights[i]) ||
                    profile.weights[i]<0 || profile.weights[i]>1)
                    throw new InvalidOperationException("Invalid resting eye offset vertex.");
                delta[profile.indices[i]]=Vector3.down*(profile.downMeters*profile.weights[i]);
            }
            facingEyeShape=facingEyeMesh.blendShapeCount;
            facingEyeMesh.AddBlendShapeFrame("Facing.LookDown",100,delta,null,null);
            facingEyeSkin.sharedMesh=facingEyeMesh;
        }

        void ApplyRestingEyes()
        {
            if(facingEyeSkin==null)return;
            // This model has painted iris geometry and no eye bones. Preserve the authored closed lids exactly.
            float blink=vrm.Runtime.Expression.GetWeight(ExpressionKey.Blink);
            facingEyeSkin.SetBlendShapeWeight(facingEyeShape,100*(1-Mathf.Clamp01(blink)));
        }

        void DisposeFacing()
        {
            if(facingEyeMesh!=null)Destroy(facingEyeMesh);
        }
        void ApplyFacingPose(string track)
        {
            facingSuppressedForTurn=false;
            if(facingHead==null)return;
            string id=track??"neutral";
            if(id=="action.026" || id=="action.027")
            {
                facingSuppressedForTurn=true;
                return;
            }
            float frontWeight=1;
            bool turns=id=="action.001" || id=="action.006" || id=="action.014" || id=="action.019" ||
                id=="action.043" || id=="action.044" || id=="action.053" || id=="action.054" ||
                id=="action.056";
            if(turns && facingChest!=null)
            {
                var chestFwd=dragPivot!=null?dragPivot.InverseTransformDirection(facingChest.forward):facingChest.forward;
                float chestYaw=Mathf.Atan2(chestFwd.x,-chestFwd.z)*Mathf.Rad2Deg;
                frontWeight=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(30,60,Mathf.Abs(chestYaw)));
                facingSuppressedForTurn=Mathf.Abs(chestYaw)>55;
            }

            // Correct in the pivot's frame so dragging can still tilt the whole character.
            var localFwd=dragPivot!=null?dragPivot.InverseTransformDirection(facingHead.forward):facingHead.forward;
            var localUp=dragPivot!=null?dragPivot.InverseTransformDirection(facingHead.up):facingHead.up;
            var worldUp=dragPivot!=null?dragPivot.up:Vector3.up;
            float currentYaw=Mathf.Atan2(localFwd.x,-localFwd.z)*Mathf.Rad2Deg;
            float elevation=Mathf.Asin(Mathf.Clamp(localFwd.y,-1,1))*Mathf.Rad2Deg;
            bool bow=id=="action.007" || id=="action.016";
            bool invertedBow=localUp.y<0 && localFwd.y<0;
            bool lifted=(bow && elevation < -35) || (invertedBow && frontWeight>0);
            if(lifted)
            {
                // Lift across the vertical singularity before measuring the remaining yaw.
                float targetPitch=-35f*Mathf.Deg2Rad;
                float targetHeading=Mathf.LerpAngle(currentYaw,0,frontWeight)*Mathf.Deg2Rad;
                var targetLocal=new Vector3(Mathf.Sin(targetHeading)*Mathf.Cos(targetPitch),Mathf.Sin(targetPitch),-Mathf.Cos(targetHeading)*Mathf.Cos(targetPitch));
                Vector3 targetWorld=dragPivot!=null?dragPivot.TransformDirection(targetLocal):targetLocal;
                Quaternion current=facingHead.rotation;
                Quaternion correction=Quaternion.FromToRotation(facingHead.forward,targetWorld);
                if(facingNeck!=null)
                    facingNeck.rotation=Quaternion.RotateTowards(Quaternion.identity,correction,8)*facingNeck.rotation;
                facingHead.rotation=correction*current;
                localFwd=dragPivot!=null?dragPivot.InverseTransformDirection(facingHead.forward):facingHead.forward;
                currentYaw=Mathf.Atan2(localFwd.x,-localFwd.z)*Mathf.Rad2Deg;
                elevation=Mathf.Asin(Mathf.Clamp(localFwd.y,-1,1))*Mathf.Rad2Deg;
            }

            float horiz=Mathf.Sqrt(localFwd.x*localFwd.x+localFwd.z*localFwd.z);
            float horizWeight=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.15f,.35f,horiz));
            float desiredYaw=0;
            float neededYaw=Mathf.DeltaAngle(desiredYaw,currentYaw);
            float deltaYaw=neededYaw*frontWeight*horizWeight;
            if(facingNeck!=null)
                facingNeck.rotation=Quaternion.AngleAxis(deltaYaw*.25f,worldUp)*facingNeck.rotation;
            // Neck's rotation already carries Head through the first quarter of the correction.
            facingHead.rotation=Quaternion.AngleAxis(deltaYaw*(facingNeck!=null?.75f:1),worldUp)*facingHead.rotation;

            localFwd=dragPivot!=null?dragPivot.InverseTransformDirection(facingHead.forward):facingHead.forward;
            currentYaw=Mathf.Atan2(localFwd.x,-localFwd.z)*Mathf.Rad2Deg;
            elevation=Mathf.Asin(Mathf.Clamp(localFwd.y,-1,1))*Mathf.Rad2Deg;
            bool restingLook=id=="neutral" || id=="action.003" || id=="action.004" ||
                id=="action.005" || id=="action.009" || id=="action.029" || id=="action.030" ||
                id=="action.039" || id=="action.043" ||
                id=="action.045" || id=="action.046" || id=="action.048" || id=="action.049" ||
                id=="action.052" || id=="action.054" || id=="action.055";
            if(!lifted && restingLook && Mathf.Abs(currentYaw)<60)
            {
                // Keep the downward bias in the corrected heading so it cannot reintroduce yaw.
                float desiredElevation=elevation-3*Mathf.InverseLerp(-30,-15,elevation)*frontWeight;
                float pitch=desiredElevation*Mathf.Deg2Rad, heading=currentYaw*Mathf.Deg2Rad;
                var target=new Vector3(Mathf.Sin(heading)*Mathf.Cos(pitch),Mathf.Sin(pitch),-Mathf.Cos(heading)*Mathf.Cos(pitch));
                if(dragPivot!=null)target=dragPivot.TransformDirection(target);
                Quaternion current=facingHead.rotation;
                Quaternion correction=Quaternion.FromToRotation(facingHead.forward,target);
                if(facingNeck!=null)
                    facingNeck.rotation=Quaternion.RotateTowards(Quaternion.identity,correction,8)*facingNeck.rotation;
                facingHead.rotation=correction*current;
            }

        }
    }
}
