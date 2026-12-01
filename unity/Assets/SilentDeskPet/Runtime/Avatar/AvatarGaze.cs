using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // Head/spine offsets are relative to this frame's authored pose and are
    // restored before animation. Secondary bones remain owned by VRM springbone.
    internal sealed class AvatarGaze
    {
        readonly Transform head, neck, spine;
        Quaternion oldHead, oldNeck, oldSpine, drawnHead, drawnNeck, drawnSpine;
        bool applied;
        float yaw,pitch;
        public float Yaw => yaw;
        public float Pitch => pitch;
        public AvatarGaze(Animator animator)
        {
            head=animator.GetBoneTransform(HumanBodyBones.Head);
            neck=animator.GetBoneTransform(HumanBodyBones.Neck);
            spine=animator.GetBoneTransform(HumanBodyBones.Spine);
        }
        public void Restore()
        {
            if(!applied)return;
            Restore(head,oldHead,drawnHead);Restore(neck,oldNeck,drawnNeck);Restore(spine,oldSpine,drawnSpine);applied=false;
        }
        static void Restore(Transform bone,Quaternion source,Quaternion drawn)
        {
            if(bone!=null && Mathf.Abs(Quaternion.Dot(bone.localRotation,drawn))>.99999f)bone.localRotation=source;
        }
        public void Apply(Vector3 point,bool enabled,float dt)
        {
            if(head==null)return;
            // Screen offsets must not inherit the model's standing-yaw calibration or depth.
            float dx=point.x-head.position.x,dy=point.y-head.position.y;
            const float refDistX=1.15f,refDistY=.80f;
            float normX=(2f/Mathf.PI)*Mathf.Atan(dx/refDistX);
            float normY=(2f/Mathf.PI)*Mathf.Atan(dy/refDistY);
            float targetYaw=enabled ? normX*32f:0;
            float targetPitch=enabled ? normY*26f:0;
            float k=1-Mathf.Exp(-dt*9);
            yaw=Mathf.Lerp(yaw,targetYaw,k);pitch=Mathf.Lerp(pitch,targetPitch,k);
            oldHead=head.localRotation;if(neck!=null)oldNeck=neck.localRotation;if(spine!=null)oldSpine=spine.localRotation;
            // Parent first: inherited rotations plus each child's world-space increment total 100%.
            if(spine!=null)Apply(spine,yaw*.10f,pitch*.08f);
            if(neck!=null)Apply(neck,yaw*.22f,pitch*.27f);
            Apply(head,yaw*.68f,pitch*.65f);
            drawnHead=head.localRotation;if(neck!=null)drawnNeck=neck.localRotation;if(spine!=null)drawnSpine=spine.localRotation;
            applied=true;
        }
        static void Apply(Transform bone,float yaw,float pitch)
        {
            var world=Quaternion.AngleAxis(-yaw,Vector3.up)*Quaternion.AngleAxis(pitch,Vector3.right);
            bone.rotation=world*bone.rotation;
        }
    }
}
