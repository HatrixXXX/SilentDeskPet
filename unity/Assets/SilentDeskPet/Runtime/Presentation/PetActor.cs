using System;
using System.Collections.Generic;
using System.IO;
using SilentDeskPet.Core;
using SilentDeskPet.Avatar;
using UniVRM10;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRM10.MToon10;

namespace SilentDeskPet.Presentation
{
    // One context per visible character. The fixed prefab, animation clips and
    // contact tables are shared; animation, expression, spring and fit state are not.
    public sealed partial class PetActor : MonoBehaviour
    {
        sealed class Geometry
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Baked;
            public MeshCollider Collider;
            public Material[] Originals, Fades;
            public Color[] Colors;
            public int[] TriangleMaterials;
        }
        readonly List<Geometry> geometry=new List<Geometry>();
        readonly Dictionary<string,int> hashes=new Dictionary<string,int>();
        readonly System.Random random=new System.Random();
        readonly MusicTempo musicTempo=new MusicTempo();
        AppSettings settings;
        Animator animator;
        Vrm10Instance vrm;
        SilentContactSolver contacts;
        QMotionPlayer qMotion;
        QClothRig qCloth;
        int clothRenderFrame=-1;
        bool clothPosePending;
        bool posePaused;
        internal string AppliedQAction { get; private set; }
        internal int ClothParticles=>qCloth?.ParticleCount??0;
        internal float ClothDisplacement=>qCloth?.LastDisplacement??0;
        AvatarGaze gaze;
        Transform model, dragPivot;
        Vector3 originalScale, originalPosition, restAnchor;
        float originalHeight, originalWidth, visualHeight, opacity=1, localTime, actionAge, until=-1;
        float expressionUntil, nextTyping, nextDance, lastTransient=-100;
        float locomotionWeight,locomotionTarget;
        string manualExpression;
        bool held,hovered,preview,initialized;
        ActionDefinition action;
        AnimatorControllerPlayable controller;
        PlayableGraph graph;
        Vector3 lastHitPoint;
        double nextBake;
        int evaluatedFrame=-1;
        public int Id {get;private set;}
        public bool IsMain {get;private set;}
        public DesktopPoint Position {get;set;}
        public bool IsHeld=>held;
        public bool IsBusy=>held||preview;
        public bool IsRetiring {get;set;}
        public bool GazeAllowed {get;set;}=true;
        public bool PassiveReactionsAllowed {get;set;}=true;
        public bool IsPreviewing=>preview;
        public string CurrentMotion {get;private set;}="Idle";
        public float StandingAspect=>originalWidth/Mathf.Max(.0001f,originalHeight);
        public float NativeDuration=>action==null?0:action.Duration/ActionPlaybackRate(action);
        public string CurrentActionId=>action?.Id;
        public event Action<string> ActionCompleted;
        public Bounds WorldBounds {get {var b=new Bounds();bool first=true;foreach(var g in geometry)if(Visible(g.Renderer)){if(first){b=g.Renderer.bounds;first=false;}else b.Encapsulate(g.Renderer.bounds);}return b;}}

        public static PetActor Create(GameObject prefab,int id,bool main)
        {
            if(prefab==null)throw new ArgumentNullException(nameof(prefab));
            var root=new GameObject("Silent pet "+id);var actor=root.AddComponent<PetActor>();
            try {actor.Initialize(prefab,id,main);return actor;}
            catch {Destroy(root);throw;}
        }
        public bool CatalogPlayback { get; private set; }
        public void Configure(AppSettings configuration)
        {
            settings=configuration;
            if(!CatalogPlayback)return;
            bool lostSupport=attached && !CanUseSurface(taskbar);
            if(lostSupport)
            {
                attached=false;
                supportBeforePreview=null;
            }
            if(!preview)
            {
                if(Walking && settings!=null && !settings.MovementEnabled)
                {
                    NeedsWalkDestination=false;
                    SelectCompanionAction(false);
                }
                else if(lostSupport || !Enabled(action))SelectCompanionAction(!lostSupport);
            }
        }
        public void StartCatalogPlayback()
        {
            CatalogPlayback=true;
            var intro = ActionCatalog.Find("action.001");
            if (Enabled(intro)) Play(intro,"Intro"); else SelectCompanionAction();
        }
        void Initialize(GameObject prefab,int id,bool main)
        {
            Id=id;IsMain=main;
            dragPivot=new GameObject("Drag tilt pivot").transform;
            dragPivot.SetParent(transform,false);
            model=Instantiate(prefab,dragPivot,false).transform;
            animator=model.GetComponentInChildren<Animator>(true);
            vrm=model.GetComponentInChildren<Vrm10Instance>(true);
            if(animator==null||!animator.isHuman||animator.runtimeAnimatorController==null||vrm==null)
                throw new InvalidOperationException("The fixed humanoid prefab was not generated correctly.");
            animator.applyRootMotion=false;animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
            vrm.UpdateType=Vrm10Instance.UpdateTypes.None;
            var motionController=NativeMotionLibrary.ControllerFor(animator.runtimeAnimatorController);
            // The manual graph must be the only writer for this Animator.
            animator.runtimeAnimatorController=null;
            var identity=model.GetComponent<FixedAvatarSource>();
            if(identity!=null&&identity.UsesQMotion)
            {
                if(vrm.Runtime.ControlRig!=null)throw new InvalidOperationException("Q tracks require direct skin-bone output.");
                qMotion=new QMotionPlayer(model,identity.Sha256,Path.Combine(Application.streamingAssetsPath,"QMotion"));
                string transitions=Path.Combine(Application.streamingAssetsPath,"QTransitions");
                if(Directory.Exists(transitions))
                {
                    qTransitions=new QMotionPlayer(model,identity.Sha256,transitions);
                    LoadSupport(transitions, identity.Sha256);
                }
                var profile=Resources.Load<TextAsset>("QCloth");
                if(profile==null)throw new FileNotFoundException("Missing fixed Q cloth profile.");
                qCloth=new QClothRig(model,identity.Sha256,profile.text);
                Camera.onPreCull+=ApplyClothBeforeRender;
            }
            graph=PlayableGraph.Create("Silent actor "+id);graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            controller=AnimatorControllerPlayable.Create(graph,motionController);
            var output=AnimationPlayableOutput.Create(graph,"Silent fixed motions",animator);output.SetSourcePlayable(controller);
            foreach(var item in ActionCatalog.All){int h=Animator.StringToHash("Base Layer."+NativeMotionLibrary.StateName(item.Id));if(!controller.HasState(0,h))throw new InvalidOperationException("Missing fixed action "+item.Id);hashes.Add(item.Id,h);}
            controller.SetLayerWeight(1,0);
            graph.Play();graph.Evaluate(0);
            var runtime=vrm.Runtime;
            if(qMotion==null)
            {
                contacts=model.gameObject.AddComponent<SilentContactSolver>();
                if(!contacts.Bind(animator))throw new InvalidOperationException("The v011 contact controller cannot bind this fixed model.");
            }
            gaze=new AvatarGaze(animator);
            int layer=LayerMask.NameToLayer("Characters");if(layer<0)layer=8;
            foreach(var child in model.GetComponentsInChildren<Transform>(true))child.gameObject.layer=layer;
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(skin.sharedMesh==null)continue;
                skin.updateWhenOffscreen=true;
                var item=new Geometry {Renderer=skin,Baked=new Mesh {name="Silent hit "+id},Originals=skin.sharedMaterials};
                item.Baked.MarkDynamic();geometry.Add(item);
            }
            if(geometry.Count==0)throw new InvalidOperationException("The fixed Silent prefab has no renderable skin.");
            // A VRM humanoid faces its local +Z. The desktop camera looks along
            // +Z too. Use the actual shoulder basis before playing any action.
            var right=vrm.Humanoid.GetBoneTransform(HumanBodyBones.RightUpperArm);
            var left=vrm.Humanoid.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            var neutralFront=Vector3.Cross(right.position-left.position,Vector3.up);
            if(neutralFront.sqrMagnitude>.000001f)
                model.RotateAround(model.position,Vector3.up,Vector3.SignedAngle(neutralFront,Vector3.back,Vector3.up));
            Bounds rest=MeasureGeometry();if(rest.size.y<.001f)throw new InvalidOperationException("The fixed model has empty bounds.");
            originalHeight=rest.size.y;originalWidth=rest.size.x;
            originalScale=model.localScale;originalPosition=model.localPosition;
            restAnchor=model.InverseTransformPoint(new Vector3(rest.center.x,rest.min.y,rest.center.z));
            CaptureStandingPose();
            CalibrateStandingFacing();
            initialized=true;SetVisualHeight(originalHeight);
        }
        public void SetVisualHeight(float height)
        {
            if(!initialized||float.IsNaN(height)||float.IsInfinity(height)||height<=0)return;
            ResetClothMotion();
            var tilt=dragPivot.localRotation;
            dragPivot.localRotation=Quaternion.identity;
            dragPivot.localPosition=Vector3.up*(height*.5f);
            visualHeight=height;model.localPosition=originalPosition;model.localScale=originalScale*(height/originalHeight);
            model.position+=transform.position-model.TransformPoint(restAnchor);
            dragPivot.localRotation=tilt;nextBake=0;
        }
        bool Enabled(ActionDefinition value){return value!=null&&(settings==null||settings.DisabledActionIds==null||!settings.DisabledActionIds.Contains(value.Id));}
        bool ExpressionEnabled(string name)
        {
            foreach(var value in ActionCatalog.All)if(value.Manual==name)return Enabled(value);
            return true;
        }
        ActionDefinition Choose(string category,string state=null)
        {
            var choices=new List<ActionDefinition>();
            foreach(var item in ActionCatalog.All)if(Enabled(item)&&(item.Trigger==category || item.Category==category)&&(state==null||item.BaseState==state||item.FaceState==state||item.WalkState==state))choices.Add(item);
            return choices.Count==0?null:choices[random.Next(choices.Count)];
        }
        void Play(ActionDefinition value,string semantic,float duration=-1)
        {
            if(value==null)
            {
                value=Choose("idle");semantic="Idle";duration=-1;
                if(value==null){StandStill();return;}
            }
            BeginTransition(value,semantic);
            action=value;CurrentMotion=semantic;actionAge=0;
            until=duration>=0?Mathf.Max(.05f,duration):value.Duration;
            controller.CrossFadeInFixedTime(hashes[value.Id],.20f,0,0);
            locomotionTarget=value.SourceLayer==4?1:0;
            if(value.SourceLayer==4)controller.CrossFadeInFixedTime(Animator.StringToHash("Locomotion."+NativeMotionLibrary.StateName(value.Id)),.15f,1,0);
            else controller.CrossFadeInFixedTime(Animator.StringToHash("Locomotion.None"),.15f,1,0);
            nextBake=0;
        }
        public void SetMotion(string name,float duration=-1,bool force=false)
        {
            if(CatalogPlayback||!initialized||string.IsNullOrEmpty(name)||(!force&&(held||preview)))return;
            string category="idle",state=null,semantic=name;
            switch(name)
            {
                case "Held":case "Dangle":case "Drag":category="drag";semantic="Drag";break;
                case "Dance":category="dance";state="Dance";break;
                case "Intro":case "Wave":category="intro";semantic="Intro";break;
                case "Lie":case "Sleep":category="sleep";semantic="Sleep";break;
                case "Sit":case "SitFidget":case "WindowSit":case "TaskbarSit":category="sit";state="WindowSit";semantic="WindowSit";break;
                case "Walk":category="walk";state="Walk Right";semantic="Walk";break;
                case "WalkRight":category="walk";state="Walk Right";break;
                case "WalkLeft":category="walk";state="Walk Left";break;
                case "HideLeft":category="edge";state="Hide Left";break;
                case "HideRight":category="edge";state="Hide Right";break;
                case "HeadPat":case "HairStroke":case "Touch":category="hover";state="Head Pat";semantic="HeadPat";break;
                default:semantic="Idle";break;
            }
            Play(Choose(category,state),semantic,duration);
        }
        public void PreviewAction(string id)
        {
            if(!initialized||held)return;var value=ActionCatalog.Find(id);if(value==null)return;
            if(!preview && attached)supportBeforePreview=action;
            preview=true;Play(value,"Preview",value.Duration);
        }
        public void StopPreview()
        {
            if(!preview)return;
            preview=false;
            var restore=supportBeforePreview;supportBeforePreview=null;
            if(attached && !(rhythmActive && HasEnabledDance) && restore!=null && Enabled(restore))Play(restore,SupportedMotion(restore));
            else if(CatalogPlayback)SelectCompanionAction();
            else SetMotion("Idle",-1,true);
        }
        public void SetHeld(bool value)
        {
            if(held==value)return;held=value;ResetClothMotion();
            if(CatalogPlayback)
            {
                preview=false;
                if(value) { attached=false;supportBeforePreview=null;SelectCompanionAction(); }
                else SelectCompanionAction();
                return;
            }
            preview=false;
            SetMotion(value?"Drag":"Idle",-1,true);SetExpression(value?"Surprised":"Relaxed",.65f);
        }
        public void SetHovered(bool value)
        {
            hovered = value;
        }
        public void SetExpression(string name,float duration=2)
        {
            if(name!="Blink" || !ExpressionEnabled(name)){manualExpression=null;expressionUntil=0;return;}
            manualExpression=name;expressionUntil=duration<0?float.PositiveInfinity:localTime+Mathf.Max(.05f,duration);
        }
        public void React(string name)
        {
            if(!initialized || CatalogPlayback)return;
            switch((name??"").ToLowerInvariant())
            {
                case "greeting":case "clone":SetMotion("Intro",-1,true);break;
                case "hover":SetHovered(true);break;
                case "click":SetExpression("Relaxed",.8f);break;
                case "hold":SetExpression("Surprised",.8f);break;
                case "drag":SetHeld(true);break;
                case "drop":SetHeld(false);break;
                case "sleep":SetMotion("Sleep",-1,true);break;
                case "wake":SetMotion("Idle",-1,true);break;
                case "typing":SetExpression("Relaxed",.5f);break;
                case "music":SetMotion("Dance");break;
            }
        }
        public void UpdateVisual(float dt,double now,AudioFeatures audio,float typingIntensity,Vector3 cursorWorld,bool paused)
        {
            if(posePaused&&!paused)ResetClothMotion();
            posePaused=paused;
            if(!initialized||paused||evaluatedFrame==Time.frameCount)return;
            evaluatedFrame=Time.frameCount;
            AdvancePose(dt,now,audio,typingIntensity,cursorWorld);
        }
        internal Action PoseEvaluated;
        internal AnimatorControllerPlayable Controller=>controller;
        internal void AdvancePose(float dt,double now,AudioFeatures audio,float typingIntensity,Vector3 cursorWorld)
        {
            dt=Mathf.Clamp(dt,0,.1f);localTime+=dt;
            bool passive=!CatalogPlayback&&PassiveReactionsAllowed&&!held&&!preview&&!IsRetiring;
            bool fresh=now-audio.Timestamp<.6&&now>=audio.Timestamp;
            bool reliableBeat=passive&&fresh&&audio.Rms>.0018f&&audio.BeatConfidence>=.45f;
            bool dancePose=action!=null&&action.Trigger=="dance";
            float tempo=musicTempo.Step(dt,audio.TempoBpm,audio.BeatConfidence,CatalogPlayback ? rhythmActive : reliableBeat,dancePose,false);
            if(action!=null)actionAge+=dt*tempo*ActionPlaybackRate(action);
            if(CatalogPlayback && !preview) UpdateCompanionPriority();
            if(until>=0&&actionAge>=until && transitionId==null)
            {
                string finished=action.Id;
                if(preview)StopPreview();
                else if(CatalogPlayback && Walking)actionAge=Mathf.Repeat(actionAge,Mathf.Max(.05f,action.Duration));
                else if(CatalogPlayback && CurrentMotion=="Intro")FinishIntroduction();
                else if(CatalogPlayback)SelectCompanionAction();
                else if(held&&CurrentMotion!="Drag")SetMotion("Drag",-1,true);
                else if(held||CurrentMotion=="Walk"||CurrentMotion=="WalkLeft"||CurrentMotion=="WalkRight"||(CurrentMotion=="Dance"&&reliableBeat)||CurrentMotion=="Sleep"||CurrentMotion=="WindowSit"||CurrentMotion=="TaskbarSit")
                {
                    if(!Enabled(action))SetMotion(CurrentMotion,-1,true);
                    else if(action.Loop){actionAge=Mathf.Repeat(actionAge,Mathf.Max(.05f,until));until=action.Duration;}
                    else Play(action,CurrentMotion);
                }
                else SetMotion("Idle",-1,true);
                ActionCompleted?.Invoke(finished);
            }
            if(passive&&typingIntensity>.08f&&localTime>=nextTyping){SetExpression("Relaxed",.45f);nextTyping=localTime+2.2f;}
            if(reliableBeat&&CurrentMotion!="Dance"&&localTime>=nextDance)
            {SetMotion("Dance");nextDance=localTime+Mathf.Max(3,NativeDuration);}
            else if(passive&&fresh&&audio.Onset>.2f&&audio.Peak>.06f&&localTime-lastTransient>3)
            {SetExpression("Surprised",.65f);lastTransient=localTime;}
            // The native graph overwrites the previous frame's final VRM bone matrices.
            if(transitionId!=null && transitionTime+dt>=transitionLength)qMotion.CapturePose();
            ApplyDragTilt(dt);
            contacts?.BeforePose();gaze.Restore();
            locomotionWeight=Mathf.MoveTowards(locomotionWeight,locomotionTarget,dt/.20f);
            controller.SetLayerWeight(1,locomotionWeight);controller.SetSpeed(action==null?0:(dancePose?tempo:1)*ActionPlaybackRate(action));graph.Evaluate(action==null?0:dt);
            if(qMotion!=null) ApplyCompanionPose(dt);
            else if(action==null)ApplyStandingPose();
            PoseEvaluated?.Invoke();
            bool gazeBlocked=action!=null && (action.Id=="action.018" || action.Id=="action.020");
            bool track=GazeAllowed
                && (settings==null||settings.GazeEnabled)
                && !held
                && transitionId==null
                && (action==null||action.Trigger=="idle"||action.Trigger=="sit")
                && !facingSuppressedForTurn
                && !gazeBlocked;
            gaze.Apply(cursorWorld,track,dt);
            var expression=vrm.Runtime.Expression;NativeFaceLibrary.Clear(expression);
            // Blink timing continues across body changes.
            if(manualExpression!=null && localTime<expressionUntil) ApplyManual(expression,manualExpression,1);
            SilentExpressions.AfterNativeFace(vrm,expression,false,false,false);
            vrm.Runtime.LookAt.SetYawPitchManually(track?gaze.Yaw:0,track?gaze.Pitch:0);
            vrm.Runtime.Process();
            ApplyRestingEyes();
            contacts?.AfterPose(Camera.main);
            if(qCloth!=null){qCloth.SetPose();clothPosePending=true;}
        }
        public void ResetClothMotion(){qCloth?.ClearMotion();}
        void OnEnable(){ResetClothMotion();}
        void ApplyClothBeforeRender(Camera camera)
        {
            if(!isActiveAndEnabled||posePaused||!clothPosePending||clothRenderFrame==Time.frameCount)return;
            qCloth.Apply();clothPosePending=false;
            clothRenderFrame=Time.frameCount;
        }
        static void ApplyManual(Vrm10RuntimeExpression expression,string name,float strength)
        {
            if(name=="Blink")expression.SetWeight(ExpressionKey.Blink,strength);
        }
        public void SetOpacity(float value)
        {
            opacity=Mathf.Clamp01(value);
            foreach(var item in geometry)
            {
                if(opacity>=.999f){item.Renderer.sharedMaterials=item.Originals;continue;}
                if(item.Fades==null)
                {
                    item.Fades=new Material[item.Originals.Length];item.Colors=new Color[item.Fades.Length];
                    for(int i=0;i<item.Fades.Length;i++)
                    {
                        var material=item.Fades[i]=new Material(item.Originals[i]);material.name=item.Originals[i].name+" fade";
                        var context=new MToon10Context(material);item.Colors[i]=context.BaseColorFactorSrgb;
                        context.AlphaMode=MToon10AlphaMode.Transparent;
                        context.TransparentWithZWriteMode=MToon10TransparentWithZWriteMode.Off;context.Validate();
                    }
                }
                for(int i=0;i<item.Fades.Length;i++){var color=item.Colors[i];color.a*=opacity;new MToon10Context(item.Fades[i]).BaseColorFactorSrgb=color;}
                item.Renderer.sharedMaterials=item.Fades;
            }
        }
        static bool Visible(Renderer renderer)=>renderer!=null&&renderer.enabled&&!renderer.forceRenderingOff&&renderer.gameObject.activeInHierarchy;
        Bounds MeasureGeometry()
        {
            Bounds result=new Bounds();bool first=true;
            foreach(var item in geometry){item.Renderer.BakeMesh(item.Baked,false);foreach(var p in item.Baked.vertices){var world=item.Renderer.transform.TransformPoint(p);if(first){result=new Bounds(world,Vector3.zero);first=false;}else result.Encapsulate(world);}}
            return result;
        }
        public Rect ScreenBounds(Camera camera)
        {
            if(!initialized||camera==null)return Rect.zero;var bounds=WorldBounds;float left=float.PositiveInfinity,bottom=float.PositiveInfinity,right=float.NegativeInfinity,top=float.NegativeInfinity;
            for(int i=0;i<8;i++){var p=camera.WorldToScreenPoint(new Vector3((i&1)==0?bounds.min.x:bounds.max.x,(i&2)==0?bounds.min.y:bounds.max.y,(i&4)==0?bounds.min.z:bounds.max.z));if(p.z<0)continue;left=Mathf.Min(left,p.x);right=Mathf.Max(right,p.x);bottom=Mathf.Min(bottom,p.y);top=Mathf.Max(top,p.y);}
            return float.IsInfinity(left)?Rect.zero:Rect.MinMaxRect(left,bottom,right,top);
        }
        void BakeHits()
        {
            foreach(var item in geometry)
            {
                if(item.Collider==null){var go=new GameObject("Silent hit mesh");go.transform.SetParent(transform,false);item.Collider=go.AddComponent<MeshCollider>();}
                item.Collider.transform.SetPositionAndRotation(item.Renderer.transform.position,item.Renderer.transform.rotation);
                item.Collider.transform.localScale=Vector3.one;
                item.Renderer.BakeMesh(item.Baked,false);item.Collider.sharedMesh=null;item.Collider.sharedMesh=item.Baked;
                if(item.TriangleMaterials==null){var list=new List<int>();for(int s=0;s<item.Baked.subMeshCount;s++){int count=item.Baked.GetTriangles(s).Length/3;for(int i=0;i<count;i++)list.Add(s);}item.TriangleMaterials=list.ToArray();}
            }
        }
        public bool HitTest(Camera camera,Vector2 screen)
        {
            if(!initialized||opacity<.02f||camera==null||!ScreenBounds(camera).Contains(screen))return false;
            double now=Time.realtimeSinceStartupAsDouble;if(now>=nextBake){BakeHits();nextBake=now+1.0/30;}
            foreach(var item in geometry)
                if(item.Collider!=null&&item.Renderer!=null)
                {
                    item.Collider.transform.SetPositionAndRotation(item.Renderer.transform.position,item.Renderer.transform.rotation);
                    item.Collider.transform.localScale=Vector3.one;
                }
            Physics.SyncTransforms();var ray=camera.ScreenPointToRay(screen);
            foreach(var item in geometry)
            {
                if(!Visible(item.Renderer)||item.Collider==null)continue;
                var current=ray;
                for(int attempts=0;attempts<4;attempts++)
                {
                    if(!item.Collider.Raycast(current,out var hit,camera.farClipPlane))break;
                    int slot=hit.triangleIndex>=0&&hit.triangleIndex<item.TriangleMaterials.Length?item.TriangleMaterials[hit.triangleIndex]:0;
                    if(FixedAlphaMasks.Opaque(item.Originals[Mathf.Clamp(slot,0,item.Originals.Length-1)],hit.textureCoord)) {lastHitPoint=hit.point;return true;}
                    current=new Ray(hit.point+ray.direction*.0001f,ray.direction);
                }
            }
            return false;
        }
        void OnDestroy()
        {
            DisposeFacing();
            if(qCloth!=null){Camera.onPreCull-=ApplyClothBeforeRender;qCloth.Dispose();}
            if(graph.IsValid())graph.Destroy();
            if(vrm!=null)vrm.DisposeRuntime();
            foreach(var item in geometry){if(item.Collider!=null){item.Collider.sharedMesh=null;Destroy(item.Collider.gameObject);}if(item.Baked!=null)Destroy(item.Baked);if(item.Fades!=null)foreach(var mat in item.Fades)Destroy(mat);}
            geometry.Clear();
        }
    }
}
