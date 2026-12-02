using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SilentDeskPet.Core;
using SilentDeskPet.Avatar;
using UniVRM10;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace SilentDeskPet.Editor
{
    public static class ProjectBuilder
    {
        const string Root="Assets/SilentDeskPet";
        const string Generated=Root+"/Generated";
        const string ModelPath=Root+"/Source/Silent.vrm";
        const string IconPath=Root+"/Source/AppIcon.png";
        const string PrefabPath=Root+"/Resources/SilentCharacter.prefab";
        const string ScenePath=Root+"/Scenes/Main.unity";
        const string Marker="SilentDeskPet.FixedVrm.Generated.v2";
        const string PlaceholderFolder=Generated+"/NativeActionPlaceholders";
        const string NativeResourceFolder=Root+"/Resources/"+NativeMotionLibrary.ResourceFolder;

        [MenuItem("SilentDeskPet/生成工程资源")]
        public static void Generate()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play Mode before generating fixed resources.");
            if(!File.Exists(AbsoluteAssetPath(ModelPath)))throw new FileNotFoundException("Run scripts/export-silent-actions.py before generating the fixed character.");
            EnsureFolder(Generated);EnsureFolder(PlaceholderFolder);EnsureFolder(NativeResourceFolder);EnsureFolder(Root+"/Scenes");
            ConfigurePlayer();ConfigureFonts();
            ConfigureIcon();
            AssetDatabase.ImportAsset(ModelPath,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
            var importer=AssetImporter.GetAtPath(ModelPath);
            if(importer==null)throw new InvalidOperationException("UniVRM 0.128.3 did not recognize the fixed VRM source.");
            var options=new SerializedObject(importer);
            var pipeline=options.FindProperty("RenderPipeline");if(pipeline!=null)pipeline.intValue=1;
            var migrate=options.FindProperty("MigrateToVrm1");if(migrate!=null)migrate.boolValue=false;
            if(options.ApplyModifiedPropertiesWithoutUndo())importer.SaveAndReimport();
            var source=AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if(source==null)throw new InvalidOperationException("The fixed VRM import has no prefab asset.");
            var clips=PrepareNativeMotions();
            var controller=CreateController(clips);
            CreatePrefab(source,controller);
            EnsureScene();AssetDatabase.SaveAssets();
            Debug.Log("Fixed current Silent model and "+ActionCatalog.All.Count+" motion profiles generated.");
        }
        static void ConfigureFonts()
        {
            const string primary=Root+"/Resources/Fonts/NotoSans-Regular.ttf";
            const string cjk=Root+"/Resources/Fonts/NotoSansCJKsc-Regular.otf";
            foreach(string path in new[]{cjk,primary})
            {
                if(!File.Exists(AbsoluteAssetPath(path)))throw new FileNotFoundException("The bundled multilingual font is missing: "+path);
                AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                var importer=AssetImporter.GetAtPath(path) as TrueTypeFontImporter;
                if(importer==null)throw new InvalidOperationException("Bundled font was not recognized: "+path);
                importer.includeFontData=true;importer.fontTextureCase=FontTextureCase.Dynamic;
                var cjkImporter=AssetImporter.GetAtPath(cjk) as TrueTypeFontImporter;
                if(cjkImporter==null)throw new InvalidOperationException("Bundled CJK font was not recognized.");
                // Unity derives fallback references from matching family names.
                // Setting references alone can be discarded on the next import.
                importer.fontNames=path==primary?new[]{importer.fontTTFName,cjkImporter.fontTTFName}:new[]{importer.fontTTFName};
                importer.fontReferences=path==primary?new[]{AssetDatabase.LoadAssetAtPath<Font>(cjk)}:Array.Empty<Font>();
                EditorUtility.SetDirty(importer);AssetDatabase.WriteImportSettingsIfDirty(path);
                importer.SaveAndReimport();
                if(AssetDatabase.LoadAssetAtPath<Font>(path)==null)throw new InvalidOperationException("Cannot load the bundled multilingual font: "+path);
            }
        }
        static void ConfigureIcon()
        {
            if (!File.Exists(AbsoluteAssetPath(IconPath)))
                throw new FileNotFoundException("The application icon is missing: " + IconPath);
            AssetDatabase.ImportAsset(IconPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(IconPath) as TextureImporter;
            if (importer == null) throw new InvalidOperationException("The application icon has no texture importer: " + IconPath);

            importer.textureType = TextureImporterType.Default;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.maxTextureSize = 1024;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.isReadable = true;
            EditorUtility.SetDirty(importer);
            AssetDatabase.WriteImportSettingsIfDirty(IconPath);
            importer.SaveAndReimport();

            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(IconPath);
            if (icon == null) throw new InvalidOperationException("Cannot load the application icon: " + IconPath);
            PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
            int[] sizes = PlayerSettings.GetIconSizes(NamedBuildTarget.Standalone, IconKind.Any);
            if (sizes != null && sizes.Length > 0)
            {
                var icons = new Texture2D[sizes.Length];
                for (int i = 0; i < icons.Length; i++) icons[i] = icon;
                PlayerSettings.SetIcons(NamedBuildTarget.Standalone, icons, IconKind.Any);
            }
        }
        static Dictionary<string,AnimationClip> PrepareNativeMotions()
        {
            var result=new Dictionary<string,AnimationClip>(StringComparer.Ordinal);
            string directory=AbsoluteAssetPath(Root+"/SourceActions");
            if(!Directory.Exists(directory))throw new DirectoryNotFoundException("Fixed native motion bundles are missing.");
            var files=Directory.GetFiles(directory,"*.bundle.bytes").OrderBy(p=>p,StringComparer.Ordinal).ToArray();
            if(files.Length!=NativeMotionLibrary.ClipNames.Count)throw new InvalidDataException("Unexpected fixed native motion bundle count.");
            foreach(string file in files)
            {
                string name=Path.GetFileName(file).Replace(".bundle.bytes","");
                byte[] bytes=File.ReadAllBytes(file);
                // Validate the original object. Cloning a player-baked clip in
                // the Editor discards its muscle data, so never persist it.
                var native=NativeMotionLibrary.ReadOriginal(bytes,name);
                try
                {
                    string resource=NativeResourceFolder+"/"+name+".bytes";
                    AssertOwnedIfExists(resource);
                    if(!File.Exists(AbsoluteAssetPath(resource))||!File.ReadAllBytes(AbsoluteAssetPath(resource)).SequenceEqual(bytes))
                    {
                        File.WriteAllBytes(AbsoluteAssetPath(resource),bytes);
                        AssetDatabase.ImportAsset(resource,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                        MarkOwned(resource);
                    }
                    string asset=PlaceholderFolder+"/"+name+".asset";
                    string old=Root+"/Resources/Actions/"+name+".asset";
                    if(File.Exists(AbsoluteAssetPath(old)))
                    {
                        AssertOwnedIfExists(old);
                        if(File.Exists(AbsoluteAssetPath(asset)))throw new InvalidDataException("Both legacy and placeholder motion assets exist: "+name);
                        string error=AssetDatabase.MoveAsset(old,asset);
                        if(!string.IsNullOrEmpty(error))throw new InvalidDataException("Cannot preserve legacy motion GUID: "+error);
                    }
                    AssertOwnedIfExists(asset);
                    var placeholder=AssetDatabase.LoadAssetAtPath<AnimationClip>(asset);
                    bool created=placeholder==null;
                    if(created)placeholder=new AnimationClip();
                    placeholder.name=name;placeholder.legacy=false;placeholder.frameRate=native.frameRate;
                    placeholder.ClearCurves();
                    var settings=AnimationUtility.GetAnimationClipSettings(placeholder);
                    settings.startTime=0;settings.stopTime=native.length;
                    settings.loopTime=AnimationUtility.GetAnimationClipSettings(native).loopTime;
                    AnimationUtility.SetAnimationClipSettings(placeholder,settings);
                    if(created)AssetDatabase.CreateAsset(placeholder,asset);
                    EditorUtility.SetDirty(placeholder);MarkOwned(asset);
                    result.Add(name,placeholder);
                }
                finally{Object.DestroyImmediate(native);}
            }
            if(!result.ContainsKey("PET_IDLE_2"))throw new InvalidDataException("The fallback native idle track is missing.");
            foreach(var action in ActionCatalog.All)
                if((action.SourceLayer==0||action.SourceLayer==4)&&!result.ContainsKey(action.ClipName))
                    throw new InvalidDataException("The selected native body track is missing: "+action.ClipName);
            return result;
        }
        static AnimatorController CreateController(Dictionary<string,AnimationClip> clips)
        {
            string path=Generated+"/Silent-v011.controller";
            var controller=AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if(controller==null){AssertOwnedIfExists(path);controller=AnimatorController.CreateAnimatorControllerAtPath(path);MarkOwned(path);}
            while(controller.layers.Length<2)controller.AddLayer(controller.layers.Length==0?"Base Layer":"Locomotion");
            var layers=controller.layers;
            layers[0].name="Base Layer";layers[0].defaultWeight=1;layers[0].iKPass=false;
            layers[1].name="Locomotion";layers[1].defaultWeight=1;layers[1].iKPass=false;
            controller.layers=layers;
            var body=layers[0].stateMachine;var walk=layers[1].stateMachine;
            var bodyNames=new HashSet<string>(ActionCatalog.All.Select(item=>NativeMotionLibrary.StateName(item.Id)),StringComparer.Ordinal);
            var walkNames=new HashSet<string>(ActionCatalog.All.Where(item=>item.SourceLayer==4).Select(item=>NativeMotionLibrary.StateName(item.Id)),StringComparer.Ordinal){"None"};
            foreach(var child in body.states)if(!bodyNames.Contains(child.state.name))body.RemoveState(child.state);
            foreach(var child in walk.states)if(!walkNames.Contains(child.state.name))walk.RemoveState(child.state);
            var empty=State(walk,"None");empty.motion=null;empty.writeDefaultValues=false;walk.defaultState=empty;
            foreach(var item in ActionCatalog.All)
            {
                var state=State(body,item.Id);
                bool fullBody=item.SourceLayer==0&&clips.ContainsKey(item.ClipName);
                state.motion=fullBody?clips[item.ClipName]:clips["PET_IDLE_2"];
                state.speed=fullBody?item.Speed:.4f;state.writeDefaultValues=true;state.iKOnFeet=false;
                if(item.Id=="action.003")body.defaultState=state;
                if(item.SourceLayer==4)
                {
                    var locomotion=State(walk,item.Id);locomotion.motion=clips[item.ClipName];locomotion.speed=item.Speed;
                    locomotion.writeDefaultValues=false;locomotion.iKOnFeet=false;
                }
                EditorUtility.SetDirty(state);
            }
            EditorUtility.SetDirty(body);EditorUtility.SetDirty(walk);EditorUtility.SetDirty(controller);
            return controller;
        }
        static AnimatorState State(AnimatorStateMachine machine,string name)
        {
            name=NativeMotionLibrary.StateName(name);
            var state=machine.states.Select(v=>v.state).FirstOrDefault(v=>v.name==name);
            return state==null?machine.AddState(name):state;
        }
        static void CreatePrefab(GameObject source,RuntimeAnimatorController controller)
        {
            AssertOwnedIfExists(PrefabPath);
            var model=(GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                model.name="SilentCharacter";
                var animator=model.GetComponent<Animator>();
                if(animator==null||!animator.isHuman||!animator.avatar.isValid)throw new InvalidOperationException("The fixed VRM did not import a valid humanoid avatar.");
                animator.runtimeAnimatorController=controller;animator.applyRootMotion=false;
                animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
                var vrm=model.GetComponent<Vrm10Instance>();if(vrm==null)throw new InvalidOperationException("The fixed avatar has no VRM runtime data.");
                vrm.UpdateType=Vrm10Instance.UpdateTypes.None;
                int layer=EnsureCharacterLayer();
                foreach(var child in model.GetComponentsInChildren<Transform>(true))child.gameObject.layer=layer;
                var identity=model.AddComponent<FixedAvatarSource>();
                using(var hash=SHA256.Create())
                using(var data=File.OpenRead(AbsoluteAssetPath(ModelPath)))
                    identity.Sha256=BitConverter.ToString(hash.ComputeHash(data)).Replace("-","").ToLowerInvariant();
                var skins=model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                identity.UsesQMotion=skins.Any(s=>s.name=="Q.Body");
                if(identity.UsesQMotion)ValidateQData(identity.Sha256);
                bool body=false;
                foreach(var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    renderer.enabled=true;renderer.updateWhenOffscreen=true;
                    renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;
                    if(renderer.sharedMesh==null||!renderer.sharedMesh.isReadable)throw new InvalidOperationException("Avatar meshes must retain read/write data for contact skinning.");
                    if(identity.UsesQMotion)body|=renderer.name=="Q.Body";
                    else if(renderer.name.IndexOf("Character",StringComparison.OrdinalIgnoreCase)>=0){SilentContactSolver.ValidateTopology(renderer.sharedMesh);body=true;}
                    foreach(var material in renderer.sharedMaterials)
                        if(material==null||material.shader==null||!material.shader.name.Contains("MToon"))throw new InvalidOperationException("The fixed model must retain its MToon10 materials.");
                    for(int i=0;i<renderer.sharedMesh.blendShapeCount;i++)if(renderer.sharedMesh.GetBlendShapeName(i)=="Happy")throw new InvalidOperationException("The removed Happy morph reappeared.");
                }
                if(!body)throw new InvalidOperationException("The fixed character surface is missing.");
                bool saved;PrefabUtility.SaveAsPrefabAsset(model,PrefabPath,out saved);
                if(!saved)throw new InvalidOperationException("Cannot save the fixed character prefab.");MarkOwned(PrefabPath);
            }
            finally{Object.DestroyImmediate(model);}
        }
        [Serializable] sealed class QAssetHeader
        {
            public string modelSha256;
            public string[] bones;
            public QMotionPlayer.Entry[] actions;
        }
        static void ValidateQData(string hash)
        {
            var bodies=ValidateTracks("QMotion",ActionCatalog.All.Select(a=>a.Id),hash);
            string[] transitions={"stand-sit","sit-stand"};
            var posture=ValidateTracks("QTransitions",transitions.Select(t=>"transition."+t),hash);
            if(!bodies.bones.SequenceEqual(posture.bones))
                throw new InvalidDataException("Body and transition bones differ");
            var folder=Path.Combine(Application.streamingAssetsPath,"QTransitions");
            foreach(string path in new[]{AbsoluteAssetPath(Root+"/Resources/QCloth.json"),
                Path.Combine(folder,"support.json"),Path.Combine(folder,"locomotion.json")})
                ReadQHeader(path,hash);
        }
        static QAssetHeader ReadQHeader(string path,string hash)
        {
            var value=JsonUtility.FromJson<QAssetHeader>(File.ReadAllText(path));
            if(value==null || !string.Equals(value.modelSha256,hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Q data does not match the fixed VRM source: "+path);
            return value;
        }
        static QAssetHeader ValidateTracks(string name,IEnumerable<string> expected,string hash)
        {
            string folder=Path.Combine(Application.streamingAssetsPath,name);
            var index=ReadQHeader(Path.Combine(folder,"index.json"),hash);
            var ids=new HashSet<string>(expected,StringComparer.Ordinal);
            if(index.bones==null || index.bones.Length!=49 || index.actions==null || ids.Count!=index.actions.Length ||
               !ids.SetEquals(index.actions.Select(a=>a.id)) || Directory.GetFiles(folder,"*.qmotion").Length!=ids.Count)
                throw new InvalidDataException("Unexpected Q motions in "+name);
            foreach(var track in index.actions)
            {
                string path=Path.Combine(folder,track.file);
                using(var sha=SHA256.Create())
                using(var data=File.OpenRead(path))
                    if(!string.Equals(BitConverter.ToString(sha.ComputeHash(data)).Replace("-",""),track.sha256,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Q motion checksum mismatch: "+path);
            }
            return index;
        }
        static void ConfigurePlayer()
        {
            PlayerSettings.SplashScreen.show=false;
            PlayerSettings.SplashScreen.showUnityLogo=false;
            PlayerSettings.companyName="SilentDeskPet";PlayerSettings.productName="Silent 桌宠";PlayerSettings.bundleVersion="1.0.0";
            PlayerSettings.runInBackground=true;PlayerSettings.resizableWindow=true;
            PlayerSettings.fullScreenMode=FullScreenMode.Windowed;PlayerSettings.allowFullscreenSwitch=false;
            PlayerSettings.defaultIsNativeResolution=false;PlayerSettings.defaultScreenWidth=32;PlayerSettings.defaultScreenHeight=32;
            PlayerSettings.useFlipModelSwapchain=false;PlayerSettings.usePlayerLog=false;PlayerSettings.enableFrameTimingStats=true;
            PlayerSettings.colorSpace=ColorSpace.Linear;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64,false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,new[]{GraphicsDeviceType.Direct3D11});
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone,ScriptingImplementation.Mono2x);
            PlayerSettings.SetApiCompatibilityLevel(NamedBuildTarget.Standalone,ApiCompatibilityLevel.NET_Standard);
            var setting=new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
            var input=setting.FindProperty("activeInputHandler");if(input!=null){input.intValue=2;setting.ApplyModifiedPropertiesWithoutUndo();}
            GraphicsSettings.defaultRenderPipeline=null;
            int original=QualitySettings.GetQualityLevel();
            for(int i=0;i<QualitySettings.names.Length;i++){QualitySettings.SetQualityLevel(i,false);QualitySettings.renderPipeline=null;QualitySettings.vSyncCount=0;QualitySettings.antiAliasing=0;QualitySettings.shadows=ShadowQuality.Disable;}
            QualitySettings.SetQualityLevel(original,false);Application.targetFrameRate=30;
            EditorUserBuildSettings.development=false;EditorUserBuildSettings.allowDebugging=false;EditorUserBuildSettings.connectProfiler=false;
        }
        static int EnsureCharacterLayer()
        {
            int found=LayerMask.NameToLayer("Characters");if(found>=0)return found;
            var tags=new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);var layers=tags.FindProperty("layers");
            for(int i=8;i<layers.arraySize;i++)if(string.IsNullOrEmpty(layers.GetArrayElementAtIndex(i).stringValue)){layers.GetArrayElementAtIndex(i).stringValue="Characters";tags.ApplyModifiedPropertiesWithoutUndo();return i;}
            throw new InvalidOperationException("No free character rendering layer is available.");
        }
        static void EnsureScene()
        {
            if(!File.Exists(AbsoluteAssetPath(ScenePath))){var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);if(!EditorSceneManager.SaveScene(scene,ScenePath))throw new InvalidOperationException("Cannot save the main scene.");}
            EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(ScenePath,true)};
        }
        [MenuItem("SilentDeskPet/构建 Windows 便携版")]
        public static void BuildWindows()
        {
            if(!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone,BuildTarget.StandaloneWindows64))throw new BuildFailedException("Windows x64 Mono build support is not installed.");
            Generate();
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string target=Environment.GetEnvironmentVariable("SILENT_BUILD_OUTPUT");if(string.IsNullOrEmpty(target))target=Path.Combine(root,"Builds/Windows");
            Directory.CreateDirectory(target);
            string mark=Path.Combine(target,".silentdeskpet-build-managed");
            if(Directory.EnumerateFileSystemEntries(target).Any()&&(!File.Exists(mark)||File.ReadAllText(mark).Trim()!=Marker))throw new BuildFailedException("Build directory is not owned by this builder: "+target);
            File.WriteAllText(mark,Marker,new UTF8Encoding(false));
            var options=new BuildPlayerOptions {scenes=new[]{ScenePath},locationPathName=Path.Combine(target,"SilentDeskPet.exe"),target=BuildTarget.StandaloneWindows64,options=BuildOptions.CompressWithLz4HC};
            var report=BuildPipeline.BuildPlayer(options);
            if(report.summary.result!=BuildResult.Succeeded)throw new BuildFailedException("Windows build failed: "+report.summary.totalErrors+" errors");
            if(!File.Exists(options.locationPathName)||!Directory.Exists(Path.Combine(target,"SilentDeskPet_Data")))throw new BuildFailedException("The player files are missing after the build.");
            Debug.Log("Silent standalone player generated: "+target+"; build bytes "+report.summary.totalSize);
        }
        static string AbsoluteAssetPath(string path)=>Path.GetFullPath(Path.Combine(Application.dataPath,"..",path));
        static void EnsureFolder(string folder)
        {
            var parts=folder.Split('/');string current=parts[0];
            for(int i=1;i<parts.Length;i++){string next=current+"/"+parts[i];if(!AssetDatabase.IsValidFolder(next))AssetDatabase.CreateFolder(current,parts[i]);current=next;}
        }
        static void AssertOwnedIfExists(string path)
        {
            if(File.Exists(AbsoluteAssetPath(path))&&AssetImporter.GetAtPath(path)?.userData!=Marker)throw new InvalidOperationException("Refusing to overwrite an unrelated asset: "+path);
        }
        static void MarkOwned(string path)
        {
            var importer=AssetImporter.GetAtPath(path);if(importer==null)throw new InvalidOperationException("Generated asset importer unavailable: "+path);importer.userData=Marker;importer.SaveAndReimport();
        }
    }
}
