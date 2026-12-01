using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed partial class PetActor
    {
        const float DragTiltDegrees = 30f;
        float dragTiltProgress;
        Vector2 dragSway, dragSwaySpeed;
        internal Vector2 SampledDragVelocity { get; private set; }

        // Screen right/down are positive; speed is measured in character heights per second.
        public void SetDragVelocity(Vector2 velocity)
        {
            SampledDragVelocity=velocity;
        }

        void ApplyDragTilt(float deltaSeconds)
        {
            if(dragPivot==null)return;
            bool dragging=action!=null&&(CurrentMotion=="Drag" || preview&&action.Trigger=="drag");
            dragTiltProgress=Mathf.MoveTowards(dragTiltProgress,dragging?1f:0f,deltaSeconds/.26f);
            float weight=Mathf.SmoothStep(0,1,dragTiltProgress);
            Vector2 velocity=dragging&&held?SampledDragVelocity:Vector2.zero;
            if(velocity.sqrMagnitude<.0009f)velocity=Vector2.zero;
            var target=new Vector2(Mathf.Clamp(velocity.x*7,-18,18),Mathf.Clamp(velocity.y*4,-10,10));
            // A damped spring lets the body trail a pull, then swing back once when it stops.
            // Small steps keep the same response at 15, 30 and 60 FPS.
            for(float remaining=Mathf.Min(deltaSeconds,.3f);remaining>0;)
            {
                float step=Mathf.Min(remaining,1f/120);
                dragSwaySpeed+=((target-dragSway)*196f-dragSwaySpeed*16.8f)*step;
                dragSway+=dragSwaySpeed*step;
                if(Mathf.Abs(dragSway.x)>22){dragSway.x=Mathf.Clamp(dragSway.x,-22,22);dragSwaySpeed.x=0;}
                if(Mathf.Abs(dragSway.y)>12){dragSway.y=Mathf.Clamp(dragSway.y,-12,12);dragSwaySpeed.y=0;}
                remaining-=step;
            }
            if(!dragging&&dragTiltProgress==0){dragSway=dragSwaySpeed=Vector2.zero;}
            var sway=dragSway*weight;
            var camera=Camera.main;
            Vector3 up=camera!=null?transform.InverseTransformDirection(camera.transform.up):Vector3.up;
            Vector3 right=camera!=null?transform.InverseTransformDirection(camera.transform.right):Vector3.right;
            Vector3 forward=camera!=null?transform.InverseTransformDirection(camera.transform.forward):Vector3.forward;
            dragPivot.localRotation=Quaternion.AngleAxis(-sway.x,forward)*
                Quaternion.AngleAxis(sway.y,right)*Quaternion.AngleAxis(DragTiltDegrees*weight+sway.x*.55f,up);
        }
    }
}
