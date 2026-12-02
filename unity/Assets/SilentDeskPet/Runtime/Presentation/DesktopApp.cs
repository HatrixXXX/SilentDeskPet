using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Kirurobo;
using SilentDeskPet.Audio;
using SilentDeskPet.Core;
using SilentDeskPet.Platform;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using DisplayInfo = SilentDeskPet.Core.DisplayInfo;

namespace SilentDeskPet.Presentation
{
    public sealed partial class DesktopApp : MonoBehaviour
    {
        private sealed class Pet
        {
            public PetActor Actor;
            public PetNavigator Navigator;
            public double NextChoice;
            public float RetireSeconds = -1;
            public bool RetireRequested;
            public string ArrivalMotion;
            public string WalkMotion;
            public int DepthSlot;
            public float Height;
            public float WidthRatio = .62f;
            public float WorldHeight;
            public string SurfaceId, HomeDisplay;
            public bool WasWalking, SettlingSeam;
            public string PendingPreview;
            public double SurfaceOffsetX;
            public Transform Hips;
            public Renderer[] Renderers;
            public readonly MaterialPropertyBlock Properties = new MaterialPropertyBlock();
            public float Width => Height * WidthRatio;
        }
        private readonly Dictionary<int, Pet> pets = new Dictionary<int, Pet>();
        private readonly List<DisplayInfo> editorDisplays = new List<DisplayInfo>();
        private readonly System.Random random = new System.Random();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly HashSet<int> busy = new HashSet<int>();
        private readonly InputRateLimiter typing = new InputRateLimiter();
        private IDesktopHost host;
        private UniWindowController window;
        private AtomicDocumentStore store;
        private UserDocument document;
        private CloneScheduler clones;
        private SystemAudioService audio;
        private BridgeServer bridge;
        private bool launchedBySts2;
        private double lastDamageReactionAt = -10, lastCombatReactionAt = -10;
        private string lastAudioStatus;
        private SettingsPanel settings;
        private GameObject character;
        private Camera view;
        private Mutex singleton;
        private IntPtr hwnd, oldForeground;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static IntPtr startupUnityWindow;
        private bool startupWindowCloaked;
#endif
        private Font font;
        private bool ownsFont;
        private string fatal, notice, saveError;
        private bool ready, dirty;
        private bool? lastThrough;
        private double saveAt;
        private double pressAt;
        private Pet pressed, hovered;
        private DesktopPoint pressPoint, pressFoot, lastDragPointer;
        private double lastDragSampleAt;
        private string grabbedSurface;
        private const double HoldToDragSeconds = .20;
        private bool panelPress, dismissPress;
        private bool previousLeft, previousRight, gestureMoved, dragging;
        private float typingIntensity;
        private IReadOnlyList<DisplayInfo> Displays => host != null && host.Displays.Count > 0 ? host.Displays : editorDisplays;
        private DesktopRect Virtual => host != null && host.Displays.Count > 0 ? host.VirtualBounds : new DesktopRect(0, 0, Screen.width, Screen.height);
        private double Now => clock.Elapsed.TotalSeconds;
        private AppSettings Config => document.Settings;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
        private static void ConfigureDpi()
        {
            DesktopHostFactory.EnablePerMonitorV2Awareness();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            IntPtr found = FindUnityPlayerWindow();
            if (found != IntPtr.Zero)
            {
                startupUnityWindow = found;
                ApplyHiddenStartupStyle(found);
            }
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Boot()
        {
            if (FindAnyObjectByType<DesktopApp>() == null)
            {
                var app = new GameObject("SilentDeskPet");
                DontDestroyOnLoad(app); app.AddComponent<DesktopApp>();
            }
        }

        private IEnumerator Start()
        {
            Application.runInBackground = true;
            launchedBySts2 = Array.IndexOf(Environment.GetCommandLineArgs(), "--launched-by-sts2") >= 0;
            try
            {
#if !UNITY_EDITOR
                singleton = new Mutex(true, "Local\\SilentDeskPet.UserSession", out bool first);
                if (!first) { Application.Quit(); yield break; }
#endif
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                hwnd = FindUnityPlayerWindow();
                if (hwnd == IntPtr.Zero) throw new InvalidOperationException("无法取得 Unity 桌面窗口句柄。");
                startupUnityWindow = hwnd;
                ApplyHiddenStartupStyle(hwnd);
                startupWindowCloaked = true;
#endif
                RuntimeFiles.StartLogging();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                RuntimeFiles.RegisterInstallation();
                bridge = new BridgeServer(); bridge.Start();
#endif
                store = new AtomicDocumentStore(RuntimeFiles.DataDirectory, new UnityTextSerializer());
                document = store.Load();
                SettingsValidation.Normalize(Config);
                notice = store.RecoveryNotice;
                clones = new CloneScheduler(Config);
                clones.Tick(Now, 0, true, busy);
                settings = new SettingsPanel(document) { SingleActorCatalog = true };
                settings.Changed += SettingsChanged;
                settings.Closed += CloseSettingsFocus;
                settings.PreviewRequested += PreviewAction;
                settings.PreviewStopped += StopPreview;
                settings.ExitRequested += ExitFromSettings;
                editorDisplays.Add(new DisplayInfo { Id = "Editor", Primary = true, Dpi = 96,
                    Bounds = new DesktopRect(0, 0, Screen.width, Screen.height), WorkArea = new DesktopRect(0, 0, Screen.width, Screen.height) });
                CreateCamera();
                character = Resources.Load<GameObject>("SilentCharacter");
                if (character == null) throw new FileNotFoundException("角色资源未完成导入。请在 Unity 菜单 SilentDeskPet → 生成工程资源 后运行。");
                host = DesktopHostFactory.Create();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                window = gameObject.AddComponent<UniWindowController>();
                window.targetWindowHandle = hwnd;
                window.isHitTestEnabled = false;
                window.hitTestType = UniWindowController.HitTestType.None;
                window.transparentType = UniWindowController.TransparentType.Alpha;
                window.isTransparent = true;
                window.isTopmost = true;
                window.allowDropFiles = false;
                ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
#endif
                host.KeyboardPulse += OnKeyboard;
                host.DisplayChanged += DisplayChanged;
                host.TrayCommand += TrayCommand;
                host.Wheel += OnWheel;
            }
            catch (Exception e) { Fail(e); }
            if (fatal != null) yield break;
            // UniWindowController must acquire its window before our native subclass is attached.
            yield return null;
            yield return null;
            try
            {
                host.Initialize(hwnd);
                host.SetInteractive(false);
                host.MoveResizeToVirtualDesktop();
            }
            catch (Exception e) { Fail(e); }
            if (fatal != null) yield break;

            // Let Unity apply the native resize before sizing and positioning the actor.
            yield return null;
            try
            {
                view.orthographicSize = Screen.height / 200f;
                Debug.Log("[Display] " + host.GetDisplayDiagnostics() + " screen=" + Screen.width + "x" + Screen.height);
                ApplySettings();
                {
                    audio = new SystemAudioService(); audio.Configure(Config.AudioSensitivity); audio.Enabled = true; audio.Start();
                }
                var display = Displays.FirstOrDefault(d => d.Primary) ?? Displays[0];
                var initial = new DesktopPoint(display.WorkArea.X + display.WorkArea.Width * .75,
                    display.WorkArea.Y + display.WorkArea.Height * .8);
                var saved = document.Pets.FirstOrDefault(p => p.IsMain);
                if (saved != null) initial = new DesktopPoint(saved.X, saved.Y);
                Spawn(0, initial);
                ready = true;
                Save();
            }
            catch (Exception e) { Fail(e); }
            if (fatal != null) yield break;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            if (startupWindowCloaked)
            {
                SetWindowCloaked(hwnd, false);
                startupWindowCloaked = false;
            }
#endif
            try
            {
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--open-settings") >= 0)
                    OpenSettings(pets[0].Actor.Position);
            }
            catch (Exception e) { Fail(e); }
        }

        private void CreateCamera()
        {
            foreach (var cam in FindObjectsByType<Camera>(FindObjectsSortMode.None)) cam.gameObject.SetActive(false);
            var cameraObject = new GameObject("DesktopCamera");
            cameraObject.tag = "MainCamera";
            view = cameraObject.AddComponent<Camera>();
            view.transform.position = new Vector3(0, 0, -30);
            view.orthographic = true; view.orthographicSize = Screen.height / 200f;
            view.clearFlags = CameraClearFlags.SolidColor; view.backgroundColor = new Color(0, 0, 0, 0);
            view.allowHDR = false; view.allowMSAA = false; view.nearClipPlane = .1f; view.farClipPlane = 500;
            var sun = new GameObject("SoftKey").AddComponent<Light>();
            sun.type = LightType.Directional; sun.color = new Color(1f, .96f, .86f); sun.intensity = 1.1f;
            sun.transform.rotation = Quaternion.Euler(35, -35, 0); sun.shadows = LightShadows.None;
            RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(.7f, .75f, .68f);
        }

        private void Update()
        {
            if (!ready || fatal != null) return;
            double now = Now;
            host.Tick();
            bool suspended = host.IsSuspended;
            if (ProcessBridgeEvents(now, suspended)) return;
            if (audio != null)
            {
                audio.Enabled = !suspended;
                audio.Tick(now);
                if (!string.Equals(audio.Status, lastAudioStatus, StringComparison.Ordinal))
                {
                    lastAudioStatus = audio.Status;
                    Debug.Log("[Audio] " + lastAudioStatus);
                }
            }
            view.orthographicSize = Screen.height / 200f;
            busy.Clear();
            foreach (var pet in pets.Values) if (pet.Actor.IsBusy || pet == pressed || pet.Actor.IsRetiring) busy.Add(pet.Actor.Id);
            if (!pets[0].Actor.CatalogPlayback)
                foreach (var command in clones.Tick(now, host.IdleSeconds, suspended, busy)) ApplyCommand(command);
            if (suspended) { hovered?.Actor.SetHovered(false); hovered = null; SetThrough(true); CancelPress(); }
            else HandlePointer(now, Cursor(), MouseDown(0), MouseDown(1));
            float dt = Mathf.Min(Time.unscaledDeltaTime, .1f);
            bool passive = !suspended && !settings.IsOpen && !Config.DoNotDisturb && !clones.SuppressReactions && pets.Count == 1;
            if (!passive) typingIntensity = 0;
            typingIntensity = Mathf.MoveTowards(typingIntensity, 0, dt * 1.5f);
            var features = audio != null ? audio.Latest : default(AudioFeatures);
            if (audio != null && audio.Session != audioSession) { danceGate.Reset(); audioSession=audio.Session; }
            bool dance = danceGate.Update(now, features, !suspended && audio!=null && audio.Available);
            Vector3 cursorWorld = PointToWorld(Cursor());
            foreach (var pet in pets.Values.ToArray())
            {
                SetSize(pet);
                if (pet.RetireRequested && !pet.Actor.IsRetiring)
                {
                    if (pet == pressed) CancelPress();
                    pet.Actor.IsRetiring = true; pet.RetireSeconds = 0;
                    pet.Navigator.Stop(); pet.SurfaceId = null;
                }
                bool canAct = !pet.Actor.CatalogPlayback && !suspended && !pet.Actor.IsBusy && pet != pressed && !pet.Actor.IsRetiring;
                if (pet.Actor.CatalogPlayback) TickCompanion(pet,dt,suspended,dance);
                else if (canAct)
                {
                    if (dance && HasEnabledAction("dance", "Dance"))
                    {
                        if (pet.SurfaceId != null) { pet.SurfaceId = null; Park(pet); }
                        if (pet.Navigator.Moving) StopWalking(pet);
                        if (pet.Actor.CurrentMotion != "Dance") pet.Actor.SetMotion("Dance", -1, true);
                    }
                    else
                    {
                        if (pet.Navigator.Moving && (!Config.MovementEnabled || !HasEnabledWalk(pet.WalkMotion))) StopWalking(pet);
                        bool wasMoving = pet.Navigator.Moving;
                        bool resting = pet.Actor.CurrentMotion == "Sleep" || pet.Actor.CurrentMotion == "Lie" || pet.Actor.CurrentMotion == "Wake" || pet.Actor.CurrentMotion == "Land" || (pet.SurfaceId != null && !pet.Navigator.Moving);
                        if (!resting && pet.Navigator.Moving)
                        {
                            if (pet.Actor.CurrentMotion != pet.WalkMotion) pet.Actor.SetMotion(pet.WalkMotion, -1, true);
                            pet.Navigator.Tick(dt, 44 * Dpi(pet.Actor.Position) / 96, pet.Width, pet.Height, SingleDisplay(OwnerOf(pet)));
                        }
                        else if (resting) pet.Navigator.Stop();
                        else pet.Navigator.Tick(0, 0, pet.Width, pet.Height, SingleDisplay(OwnerOf(pet)));
                        if (wasMoving && !pet.Navigator.Moving && !resting)
                        {
                            pet.Actor.SetMotion(pet.ArrivalMotion ?? "Idle", pet.ArrivalMotion == null ? -1 : 9, true);
                            if (pet.ArrivalMotion != null) pet.NextChoice = now + 12;
                            pet.ArrivalMotion = null;
                            pet.WalkMotion = null;
                        }
                    }
                    bool followingMusic = dance;
                    if (!pet.Actor.IsBusy && !pet.Navigator.Moving && !followingMusic && now >= pet.NextChoice) ChooseBehavior(pet, now);
                }
                else pet.Navigator.Tick(0, 0, pet.Width, pet.Height, pet == pressed ? Displays : SingleDisplay(OwnerOf(pet)));
                pet.Actor.Position = pet.Navigator.Position;
                SetActorPosition(pet);
                Vector3 lookTarget = cursorWorld;
                pet.Actor.GazeAllowed = !suspended && !Config.DoNotDisturb && !clones.SuppressReactions && pets.Count == 1 && Config.GazeEnabled;
                pet.Actor.PassiveReactionsAllowed = passive;
                pet.Actor.UpdateVisual(dt, now, features, passive && Config.KeyboardEnabled ? typingIntensity : 0, lookTarget, suspended);
                if(pet.Actor.CatalogPlayback && !pet.Actor.Walking && !pet.Actor.IsHeld)
                {
                    if(pet.SurfaceId!=null)SetActorPosition(pet);
                    if(!suspended) ApplyBodyTravel(pet);
                    KeepVisibleOnOwner(pet);
                }
                double opacity = pet.Navigator.Opacity;
                if (pet.RetireSeconds >= 0)
                {
                    if (!suspended) pet.RetireSeconds += dt;
                    opacity *= Math.Max(0, 1 - pet.RetireSeconds / .18);
                    if (pet.RetireSeconds >= .18f) { Remove(pet); continue; }
                }
                SetOpacity(pet, (float)opacity);
            }
            if (settings.IsOpen && pets.TryGetValue(0, out var settingsPet)) RepositionSettings(settingsPet);
            if (dirty && now >= saveAt) { saveAt = now + 2; Save(); }
        }

        private void Spawn(int id, DesktopPoint point)
        {
            var actor = PetActor.Create(character, id, id == 0);
            actor.Configure(Config);
            actor.Position = point;
            var pet = new Pet { Actor = actor, Navigator = new PetNavigator(point), NextChoice = Now + 4 + random.NextDouble() * 8,
                Renderers = actor.GetComponentsInChildren<Renderer>(), WidthRatio = actor.StandingAspect };
            while (pets.Values.Any(other => other.DepthSlot == pet.DepthSlot)) pet.DepthSlot++;
            pets.Add(id, pet); SetSize(pet);
            var humanoid = actor.GetComponentInChildren<Animator>();
            if (humanoid != null && humanoid.isHuman) pet.Hips = humanoid.GetBoneTransform(HumanBodyBones.Hips);
            pet.Navigator.Place(point, pet.Width, pet.Height, Displays);
            actor.Position = pet.Navigator.Position; SetActorPosition(pet);
            Park(pet,true); actor.Position=pet.Navigator.Position; actor.StartCatalogPlayback();
            pet.NextChoice = Now + actor.NativeDuration + 2;
        }
        private void ApplyCommand(CloneCommand command)
        {
            if (command.Kind == CloneCommandKind.Spawn)
            {
                if (host.IsSuspended || pets.Count >= Config.CloneLimit || pets.Count >= 6) { clones.Remove(command.Id); return; }
                var main = pets[0];
                Spawn(command.Id, new DesktopPoint(main.Actor.Position.X + random.Next(-230, 230), main.Actor.Position.Y + random.Next(-80, 80)));
            }
            else if (pets.TryGetValue(command.Id, out var pet))
            { pet.RetireRequested = true; pet.ArrivalMotion = null; }
        }
        private void Remove(Pet pet)
        {
            if (pet == pressed) CancelPress();
            pets.Remove(pet.Actor.Id); Destroy(pet.Actor.gameObject);
        }
        private void SetSize(Pet pet)
        {
            float dpi = pet.Actor.IsHeld ? Dpi(pet.Actor.Position) : (OwnerOf(pet)?.Dpi ?? Dpi(pet.Actor.Position));
            float height = Mathf.RoundToInt(Config.SizeDip * (dpi / 96f));
            float worldHeight = height * Screen.height / (float)Virtual.Height / 100;
            if (Math.Abs(pet.Height - height) > .1f || Math.Abs(pet.WorldHeight - worldHeight) > .0001f)
            {
                pet.Height = height;
                pet.WorldHeight = worldHeight;
                pet.Actor.SetVisualHeight(worldHeight);
                if(pet.Actor.CatalogPlayback && !pet.Actor.IsHeld && !pet.Actor.Walking && pet.SurfaceId==null)Park(pet);
            }
        }
        private float Dpi(DesktopPoint point) => (DesktopGeometry.FindDisplay(point, Displays) ?? DesktopGeometry.NearestDisplay(point, Displays))?.Dpi ?? 96;
        private void ChooseBehavior(Pet pet, double now)
        {
            pet.NextChoice = now + 8 + random.NextDouble() * 16;
            if (pet.Actor.CurrentMotion == "Sleep" || pet.Actor.CurrentMotion == "Lie")
            { pet.Actor.React("wake"); pet.NextChoice = now + 6; return; }
            bool canTravel = Config.MovementEnabled;
            if (pet.SurfaceId != null && !canTravel)
            {
                pet.Actor.SetMotion("WindowSit", -1, true);
                pet.NextChoice = Math.Max(pet.NextChoice, now + pet.Actor.NativeDuration + 2);
                return;
            }
            if (pet.SurfaceId != null)
            {
                pet.SurfaceId = null;
                pet.Navigator.Place(pet.Actor.Position, pet.Width, pet.Height, Displays);
                pet.Actor.Position = pet.Navigator.Position;
            }
            pet.ArrivalMotion = null;
            int choice = random.Next(10);
            bool chosen = false;
            if (choice < 3 && canTravel)
            {
                var display = OwnerOf(pet) ?? DesktopGeometry.NearestDisplay(pet.Actor.Position, Displays);
                if (display != null)
                {
                    var area = display.WorkArea;
                    WalkRangeX(display, pet.Width, pet.Height, out double minX, out double maxX);
                    double x = minX + random.NextDouble() * Math.Max(0, maxX - minX);
                    var destination = new DesktopPoint(x,
                        area.Y + pet.Height + random.NextDouble() * Math.Max(0, area.Height - pet.Height));
                    chosen = TryStartWalk(pet, destination);
                }
            }
            else if (choice < 5 && canTravel) chosen = TryChooseSurface(pet);
            else if (choice == 5 && clones.IsIdleMode) { pet.Actor.SetMotion("Dance", -1, true); chosen = true; }
            else if (choice == 6 && clones.IsIdleMode) { pet.Actor.React("sleep"); chosen = true; }
            else if (choice == 7 && canTravel)
            {
                var display = OwnerOf(pet) ?? DesktopGeometry.NearestDisplay(pet.Actor.Position, Displays);
                if (display != null)
                {
                    bool left = pet.Actor.Position.X < display.WorkArea.X + display.WorkArea.Width / 2;
                    double x = left ? display.WorkArea.X + pet.Width / 2 : display.WorkArea.X + display.WorkArea.Width - pet.Width / 2;
                    chosen = TryStartWalk(pet, new DesktopPoint(x, pet.Actor.Position.Y), left ? "HideLeft" : "HideRight");
                }
            }
            if (!chosen) pet.Actor.SetMotion("Idle", -1, true);
            pet.NextChoice = Math.Max(pet.NextChoice, now + pet.Actor.NativeDuration + 2);
        }

        private bool HasEnabledAction(string category, string state)
        {
            return ActionCatalog.All.Any(a => a.Category == category && a.BaseState == state && !Config.DisabledActionIds.Contains(a.Id));
        }
        private bool HasEnabledWalk(string motion)
        {
            string state = motion == "WalkLeft" ? "Walk Left" : motion == "WalkRight" ? "Walk Right" : null;
            return state != null && ActionCatalog.All.Any(a => a.Category == "walk" && a.WalkState == state && !Config.DisabledActionIds.Contains(a.Id));
        }
        private bool TryStartWalk(Pet pet, DesktopPoint destination, string arrival = null)
        {
            var owner = OwnerOf(pet);
            if (owner == null) return false;
            string motion = destination.X < pet.Actor.Position.X ? "WalkLeft" : "WalkRight";
            if (!Config.MovementEnabled || !HasEnabledWalk(motion)) return false;
            pet.Navigator.SetDestination(DesktopPlacement.Park(destination, pet.Width, pet.Height, owner.WorkArea),
                pet.Width, pet.Height, SingleDisplay(owner));
            if (!pet.Navigator.Moving) return false;
            pet.SurfaceId = null; pet.WalkMotion = motion; pet.ArrivalMotion = arrival;
            pet.Actor.SetMotion(motion, -1, true);
            return true;
        }
        private void StopWalking(Pet pet)
        {
            if (pet.Navigator.Moving) pet.SurfaceId = null;
            pet.Navigator.Stop(); pet.WalkMotion = null; pet.ArrivalMotion = null;
            if (IsWalking(pet.Actor)) pet.Actor.SetMotion("Idle", -1, true);
        }
        private bool TryChooseSurface(Pet pet)
        {
            var owner = OwnerOf(pet);
            if (owner == null) return false;
            var surfaces = host.Surfaces.Where(s => !s.OccluderOnly && HasEnabledAction("sit", "WindowSit") && s.Bounds.Width >= pet.Width * 1.1 &&
                Overlaps(s.Bounds, owner.Bounds) &&
                Math.Min(owner.WorkArea.X + owner.WorkArea.Width, s.Bounds.X + s.Bounds.Width) - Math.Max(owner.WorkArea.X, s.Bounds.X) >= pet.Width &&
                s.Bounds.Y >= owner.Bounds.Y + pet.Height * .65 &&
                s.Bounds.Width > s.Bounds.Height / 2).ToArray();
            if (surfaces.Length == 0) return false;
            var surface = surfaces[random.Next(surfaces.Length)];
            double left = Math.Max(owner.WorkArea.X, surface.Bounds.X);
            double right = Math.Min(owner.WorkArea.X + owner.WorkArea.Width, surface.Bounds.X + surface.Bounds.Width);
            double x = left + pet.Width / 2 + random.NextDouble() * Math.Max(0, right - left - pet.Width);
            if (!TryStartWalk(pet, new DesktopPoint(x, surface.Bounds.Y), "WindowSit")) return false;
            pet.SurfaceId = surface.Id; pet.SurfaceOffsetX = x - surface.Bounds.X;
            return true;
        }

        private float DepthSpacing() => Mathf.Max(2.5f, pets.Count == 0 ? 2.5f : pets.Values.Max(p => p.WorldHeight) * 1.25f);
        private void SetActorPosition(Pet pet)
        {
            var point = pet.Actor.Position;
            pet.Actor.transform.position = PointToWorld(point) + Vector3.forward * pet.DepthSlot * DepthSpacing();
            if (pet.SurfaceId == null || pet.Navigator.Moving) return;
            if (!host.TryTrackSurface(pet.SurfaceId, out var surface) || surface == null || pet.Actor.CatalogPlayback && !CanRemainAttached(pet, surface))
            {
                pet.SurfaceId = null; pet.ArrivalMotion = null;
                pet.Actor.SetSupport(false);
                Park(pet);
                pet.Actor.Position = pet.Navigator.Position;
                pet.Actor.transform.position = PointToWorld(pet.Actor.Position) + Vector3.forward * pet.DepthSlot * DepthSpacing();
                pet.Actor.SetMotion("Idle", -1, true); return;
            }
            double x = surface.Bounds.X + Math.Max(pet.Width / 2, Math.Min(surface.Bounds.Width - pet.Width / 2, pet.SurfaceOffsetX));
            double y = SupportEdge(surface, OwnerOf(pet));
            if (pet.Hips != null)
            {
                var hipsScreen = view.WorldToScreenPoint(pet.Actor.ContactPoint(pet.Hips));
                var footGui = PointToGui(point);
                x -= (hipsScreen.x - footGui.x)*Virtual.Width/Screen.width;
                double hipOffset = (footGui.y - (Screen.height - hipsScreen.y)) * Virtual.Height / Screen.height;
                y += hipOffset;
            }
            pet.Actor.Position = new DesktopPoint(x, y);
            pet.Navigator.AnchorToSurface(pet.Actor.Position, pet.Width, pet.Height, Displays);
            pet.Actor.transform.position = PointToWorld(pet.Actor.Position) + Vector3.forward * pet.DepthSlot * DepthSpacing();
        }

        private void HandlePointer(double now, DesktopPoint point, bool left, bool right)
        {
            var queuedLeftPoint = default(DesktopPoint);
            var queuedRightPoint = default(DesktopPoint);
            bool queuedLeft = host != null && host.ConsumePointerPress(0, out queuedLeftPoint);
            bool queuedRight = host != null && host.ConsumePointerPress(1, out queuedRightPoint);
            var gui = PointToGui(point);
            if (settings.IsOpen || dismissPress)
            {
                queuedLeft = queuedRight = false;
                bool inside = settings.HitTest(gui);
                bool down = left && !previousLeft || right && !previousRight;
                if (down && inside) panelPress = true;
                if (down && !inside && !panelPress && settings.IsOpen)
                {
                    // Let the desktop click choose focus while the pet ignores this gesture.
                    oldForeground = IntPtr.Zero;
                    dismissPress = true;
                    settings.Close();
                }
                if (!left && !right) { panelPress = false; dismissPress = false; }
                previousLeft = left; previousRight = right;
                hovered?.Actor.SetHovered(false); hovered = null;
                SetThrough(!inside && !panelPress);
                if (settings.IsOpen || dismissPress) return;
            }
            Pet hit = HitPet(gui);
            if (queuedLeft && !left && !previousLeft && pressed == null)
            {
                var quickHit = HitPet(PointToGui(queuedLeftPoint));
                if (quickHit != null) quickHit.Actor.React("click");
            }
            if (hovered != hit)
            {
                hovered?.Actor.SetHovered(false); hovered = hit; hovered?.Actor.SetHovered(true);
            }
            if (left && !previousLeft)
            {
                if (hit == null && queuedLeft) hit = HitPet(PointToGui(queuedLeftPoint));
                if (hit != null)
                {
                    pressed = hit; pressAt = now; pressPoint = point;
                    lastDragPointer = point;
                    lastDragSampleAt = now;
                    pressed.Actor.SetDragVelocity(Vector2.zero);
                    if (hit.Navigator.Moving && !hit.Actor.CatalogPlayback) hit.SurfaceId = null;
                    if(!hit.Actor.CatalogPlayback) hit.Navigator.Stop(); hit.WalkMotion = null; hit.ArrivalMotion = null; hit.NextChoice = now + 6;
                    if (IsWalking(hit.Actor)) hit.Actor.SetMotion("Idle", -1, true);
                    dragging = gestureMoved = false; Capture(true);
                }
            }
            if (left && pressed != null)
            {
                double dx = point.X - pressPoint.X, dy = point.Y - pressPoint.Y;
                if (dx * dx + dy * dy > Math.Pow(5 * Dpi(point) / 96, 2)) gestureMoved = true;
                if (!dragging && (gestureMoved || now - pressAt >= HoldToDragSeconds))
                {
                    // The currently drawn root includes window contact and screen-edge corrections.
                    // Keep that origin when the pose takes over, even when the cursor stays still.
                    var pixel = view.WorldToScreenPoint(pressed.Actor.transform.position);
                    pressFoot = new DesktopPoint(Virtual.X + pixel.x * Virtual.Width / Screen.width,
                        Virtual.Y + (Screen.height - pixel.y) * Virtual.Height / Screen.height);
                    grabbedSurface = pressed.SurfaceId;
                    pressed.PendingPreview = null;
                    pressed.SurfaceId = null;
                    pressed.Navigator.AnchorToSurface(pressFoot, pressed.Width, pressed.Height, Displays);
                    pressed.Actor.Position = pressFoot;
                    pressed.Actor.SetHeld(true);
                    dragging = true;
                }
                if (dragging)
                {
                    double elapsed = Math.Max(1.0 / 120.0, now - lastDragSampleAt);
                    double height = Math.Max(1, Config.SizeDip * Dpi(point) / 96.0);
                    double pixelSeconds = height * elapsed;
                    pressed.Actor.SetDragVelocity(new Vector2(
                        (float)((point.X - lastDragPointer.X) / pixelSeconds),
                        (float)((point.Y - lastDragPointer.Y) / pixelSeconds)));
                    lastDragPointer = point;
                    lastDragSampleAt = now;
                    var target = new DesktopPoint(pressFoot.X + dx, pressFoot.Y + dy);
                    if (pressed.Navigator.Position.X != target.X || pressed.Navigator.Position.Y != target.Y)
                    {
                        // A seated root can be below the work area. Clamping it on the first
                        // pixel of movement would jerk the character up from the taskbar.
                        if (grabbedSurface != null)
                            pressed.Navigator.AnchorToSurface(target, pressed.Width, pressed.Height, Displays);
                        else
                            pressed.Navigator.Place(target, pressed.Width, pressed.Height, Displays);
                        dirty = true;
                    }
                }
            }
            if (!left && previousLeft && pressed != null)
            {
                if (pressed.Actor.IsHeld)
                {
                    if (gestureMoved && pressed.Actor.CatalogPlayback) DropCompanion(pressed, point);
                    else EndHeldGesture(pressed);
                }
                else if (!gestureMoved && now - pressAt < HoldToDragSeconds) pressed.Actor.React("click");
                CancelPress(); dirty = true;
            }
            if ((right && !previousRight) || (queuedRight && !previousRight))
            {
                var rightHit = hit ?? (queuedRight ? HitPet(PointToGui(queuedRightPoint)) : null);
                if (rightHit != null) OpenSettings(queuedRight ? queuedRightPoint : point);
            }
            previousLeft = left; previousRight = right;
            SetThrough(pressed == null && hit == null);
        }
        private Pet HitPet(Vector2 gui)
        {
            var pixel = new Vector2(gui.x, Screen.height - gui.y);
            foreach (var pet in pets.Values.OrderBy(p => p.DepthSlot))
                if (!pet.Actor.IsRetiring && pet.Navigator.Opacity > .01 && pet.Actor.HitTest(view, pixel)) return pet;
            return null;
        }
        private void EndHeldGesture(Pet pet)
        {
            if (pet.Actor.CatalogPlayback)
            {
                var original = !gestureMoved && grabbedSurface != null && !(danceGate.Active && pet.Actor.HasEnabledDance) ?
                    host.Surfaces.FirstOrDefault(s => s.Id == grabbedSurface) : null;
                if (original != null && pet.Actor.CanUseSurface(original.IsTaskbar) && CanRemainAttached(pet, original))
                {
                    pet.SurfaceId = original.Id;
                    pet.Actor.SetSupport(true, original.IsTaskbar);
                }
                else Park(pet);
            }
            pet.Actor.SetHeld(false);
        }
        private void CancelPress()
        {
            if (pressed == null) return;
            var pet = pressed;
            pressed = null;
            pet.Actor.SetDragVelocity(Vector2.zero);
            if (pet.Actor.IsHeld) EndHeldGesture(pet);
            grabbedSurface = null;
            dragging = gestureMoved = false;
            Capture(false);
        }
        private void OnApplicationFocus(bool focused)
        {
            if (!focused && pressed != null) CancelPress();
        }
        private void SetThrough(bool value)
        {
            if (lastThrough == value) return;
            if (window != null) window.isClickThrough = value;
            host?.SetClickThrough(value);
            lastThrough = value;
        }
        private void Capture(bool value)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (value) SetCapture(hwnd); else ReleaseCapture();
#endif
        }
        private bool MouseDown(int index)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return (GetAsyncKeyState(index == 0 ? 1 : 2) & 0x8000) != 0;
#else
            return Input.GetMouseButton(index);
#endif
        }
        private DesktopPoint Cursor()
        {
#if UNITY_EDITOR
            return new DesktopPoint(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
#else
            return host.Cursor;
#endif
        }
        private Vector2 PointToGui(DesktopPoint point)
        {
            var bounds = Virtual;
            return new Vector2((float)((point.X - bounds.X) * Screen.width / bounds.Width), (float)((point.Y - bounds.Y) * Screen.height / bounds.Height));
        }
        private Vector3 PointToWorld(DesktopPoint point)
        { var g = PointToGui(point); return new Vector3((g.x - Screen.width / 2f) / 100, (Screen.height / 2f - g.y) / 100, 0); }
        private Rect WorkAreaGui(DesktopPoint point)
        {
            var area = (DesktopGeometry.FindDisplay(point, Displays) ?? DesktopGeometry.NearestDisplay(point, Displays)).WorkArea;
            var top = PointToGui(new DesktopPoint(area.X, area.Y)); var bottom = PointToGui(new DesktopPoint(area.X + area.Width, area.Y + area.Height));
            return Rect.MinMaxRect(top.x, top.y, bottom.x, bottom.y);
        }
        private void DisplayChanged()
        {
            host.MoveResizeToVirtualDesktop();
            Debug.Log("[Display] " + host.GetDisplayDiagnostics() + " screen=" + Screen.width + "x" + Screen.height);
            foreach (var pet in pets.Values) { pet.Actor.ResetClothMotion(); RefreshPlacement(pet); }
            if (settings.IsOpen) PlaceSettings(Cursor());
            dirty = true;
        }
        private void RefreshPlacement(Pet pet)
        {
            bool wasMoving = pet.Navigator.Moving;
            SetSize(pet);
            if(pet.Actor.CatalogPlayback && !wasMoving && !pet.Actor.IsHeld && pet.SurfaceId==null)Park(pet);
            pet.Navigator.Tick(0, 0, pet.Width, pet.Height, Displays);
            if (wasMoving && !pet.Navigator.Moving)
            {
                pet.Actor.SetMotion(pet.ArrivalMotion ?? "Idle", pet.ArrivalMotion == null ? -1 : 9, true);
                if (pet.ArrivalMotion != null) pet.NextChoice = Now + 12;
                pet.ArrivalMotion = null;
                pet.WalkMotion = null;
            }
        }
        private void OnWheel(DesktopPoint point, int delta)
        {
            if (delta == 0 || !ready || settings.IsOpen || dismissPress || pressed != null || host.IsSuspended) return;
            var gui = PointToGui(point);
            if (HitPet(gui) == null) return;
            float step = Mathf.Max(1f, Mathf.Round(Mathf.Abs(delta) * (12f / 120f)));
            float next = Mathf.Clamp(Mathf.Round(Config.SizeDip) + Math.Sign(delta) * step, 150, 400);
            if (next == Config.SizeDip) return;
            Config.SizeDip = next;
            dirty = true;
        }
        private void OnKeyboard(double timestamp)
        {
            if (ready && !pets[0].Actor.CatalogPlayback && !settings.IsOpen && pets.Count == 1 && !clones.SuppressReactions && Config.KeyboardEnabled && !Config.DoNotDisturb && !host.IsSuspended && typing.TryPulse(Now))
            {
                typingIntensity = Mathf.Min(1, typingIntensity + .2f);
            }
        }

        private void SettingsChanged()
        {
            ApplySettings();
            dirty = true;
        }
        private void ApplySettings()
        {
            SettingsValidation.Normalize(Config);
            Localization.SetLanguage(Config.LanguageCode);
            Application.targetFrameRate = Config.FrameRate; QualitySettings.vSyncCount = 0;
            if (window != null) window.isTopmost = true;
            host.SetTopmost(true);
            UpdateMenuLabels();
            foreach (var pet in pets.Values)
            {
                pet.Actor.Configure(Config);
                if(pet.Actor.CatalogPlayback)
                {
                    if(!Config.MovementEnabled && (pet.Actor.Walking || pet.Navigator.Moving))
                    {
                        pet.Navigator.Stop();
                        pet.WasWalking=pet.SettlingSeam=false;
                        Park(pet);
                    }
                    if(pet.SurfaceId!=null && !pet.Actor.HoldsSupport)
                    {
                        pet.SurfaceId=null;
                        Park(pet);
                    }
                }
                else if (!Config.MovementEnabled || pet.Navigator.Moving && !HasEnabledWalk(pet.WalkMotion)) StopWalking(pet);
                RefreshPlacement(pet);
            }
#if !UNITY_EDITOR
            host.SetLaunchAtLogin(Config.LaunchAtLogin, RuntimeFiles.StartupExecutable);
#endif
            audio?.Configure(Config.AudioSensitivity);
        }
        private void UpdateMenuLabels()
        {
            host.SetMenuLabels(new Dictionary<string, string> {
                { "tray.recall", Localization.Get("tray.recall") }, { "tray.settings", Localization.Get("tray.settings") },
                { "tray.exit", Localization.Get("tray.exit") },
                { "tray.tip", Localization.Get("app.name") }
            });
        }
        private void OpenSettings(DesktopPoint point)
        {
            CancelPress();
            panelPress = false;
            if (!settings.IsOpen) oldForeground = host.GetForegroundWindow();
            PlaceSettings(point);
            host.SetInteractive(true); SetThrough(false);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            SetForegroundWindow(hwnd);
#endif
        }
        private void PlaceSettings(DesktopPoint point)
        {
            if (!pets.TryGetValue(0, out var main)) return;
            settings.UiScale = SettingsScale(main);
            settings.ActorScale = Config.SizeDip;
            settings.Open(SettingsWorkArea(main), SettingsAnchor(main), SettingsActorRect(main));
        }
        private float SettingsScale(Pet pet)
        {
            return Mathf.Clamp((OwnerOf(pet)?.Dpi ?? Dpi(pet.Actor.Position)) / 96f, .75f, 3.5f);
        }
        private Rect SettingsWorkArea(Pet pet)
        {
            var owner = OwnerOf(pet);
            if (owner == null) return WorkAreaGui(pet.Actor.Position);
            var a = PointToGui(new DesktopPoint(owner.WorkArea.X, owner.WorkArea.Y));
            var b = PointToGui(new DesktopPoint(owner.WorkArea.X + owner.WorkArea.Width, owner.WorkArea.Y + owner.WorkArea.Height));
            return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }
        private Rect SettingsActorRect(Pet pet)
        {
            var rectangle = pet.Actor.ScreenBounds(view);
            return new Rect(rectangle.x, Screen.height - rectangle.yMax, rectangle.width, rectangle.height);
        }
        private Vector2 SettingsAnchor(Pet pet)
        {
            if (!host.TryTrackSurface(pet.SurfaceId, out var surface)) surface = null;
            return surface == null ? PointToGui(pet.Navigator.Position) :
                PointToGui(new DesktopPoint(surface.Bounds.X + pet.SurfaceOffsetX, SupportEdge(surface, OwnerOf(pet))));
        }
        private void RepositionSettings(Pet pet)
        {
            settings.UiScale = SettingsScale(pet);
            settings.ActorScale = Config.SizeDip;
            settings.Reposition(SettingsWorkArea(pet), SettingsAnchor(pet), SettingsActorRect(pet),
                pet.Actor.Walking || pet.Actor.IsHeld || pet.SurfaceId != null);
        }
        private void ExitFromSettings()
        {
            dirty = true;
            Save();
            Application.Quit();
        }
        private void CloseSettingsFocus()
        { host.SetInteractive(false); if (oldForeground != IntPtr.Zero && oldForeground != hwnd) host.RestoreForegroundWindow(oldForeground); oldForeground = IntPtr.Zero; dirty = true; }
        private void TrayCommand(DesktopCommand command)
        {
            switch (command)
            {
                case DesktopCommand.Recall:
                    foreach (var cmd in clones.RecallAll()) ApplyCommand(cmd); break;
                case DesktopCommand.Settings: OpenSettings(Cursor()); break;
                case DesktopCommand.Exit: Application.Quit(); break;
            }
        }
        private static bool IsWalking(PetActor actor) => actor.CurrentMotion == "Walk" || actor.CurrentMotion == "WalkLeft" || actor.CurrentMotion == "WalkRight";
        private void PreviewAction(string id)
        {
            if (!pets.TryGetValue(0, out var main)) return;
            RequestPreview(main,id,Displays);
        }
        private void RequestPreview(Pet pet,string id,IReadOnlyList<DisplayInfo> displays)
        {
            if(pet.Actor.IsHeld || ActionCatalog.Find(id)==null)return;
            pet.PendingPreview=id;
            var containing=displays.FirstOrDefault(d=>FullyInside(pet.Navigator.Position,pet.Width,pet.Height,d.Bounds));
            TryStartPendingPreview(pet,containing);
        }
        private bool TryStartPendingPreview(Pet pet,DisplayInfo containing)
        {
            if(pet.PendingPreview==null)return false;
            // Complete an existing cross-screen step before taking over the pose clock.
            // An anchored pose can have its logical foot below the work area.
            if(pet.Actor.Walking && (containing==null || pet.Navigator.InTransit))return false;
            var action=ActionCatalog.Find(pet.PendingPreview);
            pet.PendingPreview=null;
            if(containing!=null)pet.HomeDisplay=containing.Id;
            pet.Navigator.Stop();pet.ArrivalMotion=null;
            pet.WasWalking=pet.SettlingSeam=false;
            pet.Actor.PreviewAction(action.Id);
            pet.NextChoice=Now+action.Duration+2;
            return true;
        }
        private void StopPreview()
        {
            if (!pets.TryGetValue(0, out var main)) return;
            main.PendingPreview=null;
            main.Actor.StopPreview(); main.NextChoice = Now + 4;
        }
        private static void SetOpacity(Pet pet, float opacity)
        {
            pet.Actor.SetOpacity(opacity);
        }
        private void Save()
        {
            if (!ready || store == null || document == null) return;
            try
            {
                document.Pets.Clear();
                foreach(var pet in pets.Values)
                {
                    if(pet.Actor.IsRetiring)continue;
                    var foot=pet.Navigator.Position;
                    var owner=OwnerOf(pet);
                    if(owner!=null)foot=DesktopPlacement.Park(foot,pet.Width,pet.Height,owner.WorkArea);
                    document.Pets.Add(new SavedPet { Id=pet.Actor.Id, IsMain=pet.Actor.IsMain, X=foot.X, Y=foot.Y });
                }
                store.Save(document); dirty = false;
                if (saveError != null && notice == saveError) notice = store.RecoveryNotice;
                saveError = null;
            }
            catch (Exception e)
            {
                dirty = true;
                saveError = notice = Localization.Format("error.save", e.Message);
                Debug.LogError(notice);
            }
        }
        private void Fail(Exception e)
        {
            fatal = e.Message; Debug.LogException(e);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (hwnd != IntPtr.Zero)
            {
                SetWindowCloaked(hwnd, false);
                startupWindowCloaked = false;
                ShowWindow(hwnd, 5 /* SW_SHOW */);
                // Early failures still need space for the error panel and its exit button.
                if (Screen.width < 640 || Screen.height < 220)
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, Math.Max(Screen.width, 680), Math.Max(Screen.height, 260), 0x2u | 0x4u | 0x10u);
            }
#endif
            try
            {
                if (window != null) window.isClickThrough = false;
                host?.SetClickThrough(false); host?.SetInteractive(true);
            }
            catch (Exception restoreError) { Debug.LogWarning("错误窗口样式恢复失败：" + restoreError.Message); }
            lastThrough = false;
        }
        private void OnApplicationQuit()
        {
            Save();
            // Unhook managed callbacks before native window teardown and Mono shutdown.
            host?.Dispose();
        }
        private bool ProcessBridgeEvents(double now, bool suspended)
        {
            if (bridge == null) return false;
            for (int i = 0; i < 8 && bridge.TryDequeue(out var ev); i++)
            {
                if (ev.Event == "ping") continue;
                if (ev.Event == "shutdown")
                {
                    if (launchedBySts2 || ev.Detail == "force")
                    {
                        Debug.Log("[Bridge] Shutdown requested");
                        Application.Quit(); return true;
                    }
                    continue;
                }
                if (suspended || Config.DoNotDisturb || settings.IsOpen || !pets.TryGetValue(0, out var mainPet)) continue;
                if (ev.Event == "player_damaged" && now - lastDamageReactionAt < 3.5) continue;
                if (ev.Event == "combat_start" && now - lastCombatReactionAt < 2.5) continue;
                if (!mainPet.Actor.TriggerExternalReaction(ev.Event, ev.Detail)) continue;
                if (ev.Event == "player_damaged") lastDamageReactionAt = now;
                if (ev.Event == "combat_start") lastCombatReactionAt = now;
                mainPet.Navigator.Stop(); mainPet.WasWalking = false;
                Debug.Log("[Bridge] Reaction: " + ev.Event + (string.IsNullOrEmpty(ev.Detail) ? "" : ":" + ev.Detail));
            }
            return false;
        }

        private void OnDestroy()
        {
            bridge?.Dispose();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (startupWindowCloaked && hwnd != IntPtr.Zero)
            {
                SetWindowCloaked(hwnd, false);
                startupWindowCloaked = false;
            }
#endif
            CancelPress();
            if (settings != null)
            {
                settings.Closed -= CloseSettingsFocus;
                settings.PreviewStopped -= StopPreview;
                settings.ExitRequested -= ExitFromSettings;
                settings.Dispose();
            }
            audio?.Dispose(); host?.Dispose(); singleton?.Dispose(); RuntimeFiles.StopLogging();
            if (ownsFont && font != null) Destroy(font);
        }

        private void OnGUI()
        {
            if (font == null)
            {
                font = Resources.Load<Font>("Fonts/NotoSans-Regular");
                if (font == null) { font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Segoe UI", "Arial" }, 16); ownsFont = true; }
            }
            GUI.skin.font = font; GUI.skin.label.fontSize = GUI.skin.button.fontSize = GUI.skin.textField.fontSize = GUI.skin.textArea.fontSize = 16;
            if (fatal != null)
            {
                GUI.Box(new Rect(20, 20, 620, 200), Localization.Get("app.name"));
                GUI.Label(new Rect(40, 60, 580, 100), Localization.Format("error.start", fatal));
                if (GUI.Button(new Rect(40, 165, 100, 35), Localization.Get("tray.exit"))) Application.Quit(); return;
            }
            if (!ready) return;
            settings.Draw(notice);
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static void SetWindowCloaked(IntPtr windowHandle, bool cloaked)
        {
            if (windowHandle == IntPtr.Zero) return;
            int flag = cloaked ? 1 : 0;
            try { DwmSetWindowAttribute(windowHandle, 13u /* DWMWA_CLOAK */, ref flag, 4u); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        private static void ApplyHiddenStartupStyle(IntPtr windowHandle)
        {
            if (windowHandle == IntPtr.Zero) return;
            if (GetAncestor(windowHandle, 1u /* GA_PARENT */) != GetDesktopWindow())
            {
                ShowWindow(windowHandle, 0 /* SW_HIDE */);
                SetParent(windowHandle, IntPtr.Zero);
                const int styleIndex = -16;
                const long child = 0x40000000L, frame = 0x00CF0000L, popup = 0x80000000L;
                long windowStyle = IntPtr.Size == 8 ? GetWindowLongPtr64(windowHandle, styleIndex).ToInt64() : GetWindowLong32(windowHandle, styleIndex);
                windowStyle = (windowStyle & ~(child | frame)) | popup;
                if (IntPtr.Size == 8)
                {
                    SetWindowLongPtr64(windowHandle, styleIndex, new IntPtr(windowStyle));
                    SetWindowLongPtr64(windowHandle, -8 /* GWLP_HWNDPARENT */, IntPtr.Zero);
                }
                else
                {
                    SetWindowLong32(windowHandle, styleIndex, unchecked((int)windowStyle));
                    SetWindowLong32(windowHandle, -8 /* GWLP_HWNDPARENT */, 0);
                }
            }
            SetWindowCloaked(windowHandle, true);

            const int exStyleIndex = -20;
            const long appWindow = 0x40000, toolWindow = 0x80, noActivate = 0x08000000, transparent = 0x20, layered = 0x80000;
            long style = IntPtr.Size == 8 ? GetWindowLongPtr64(windowHandle, exStyleIndex).ToInt64() : GetWindowLong32(windowHandle, exStyleIndex);
            style = (style & ~(appWindow | layered)) | toolWindow | noActivate | transparent;
            if (IntPtr.Size == 8) SetWindowLongPtr64(windowHandle, exStyleIndex, new IntPtr(style));
            else SetWindowLong32(windowHandle, exStyleIndex, unchecked((int)style));
            const uint refreshStyle = 0x1u | 0x2u | 0x4u | 0x10u | 0x20u;
            SetWindowPos(windowHandle, IntPtr.Zero, 0, 0, 0, 0, refreshStyle);
        }

        private static IntPtr TryGetParentHwndArg()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "-parentHWND", StringComparison.OrdinalIgnoreCase) &&
                    Int64.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) && value != 0)
                    return new IntPtr(value);
            }
            return IntPtr.Zero;
        }

        private static IntPtr FindUnityPlayerWindow()
        {
            if (startupUnityWindow != IntPtr.Zero && IsWindow(startupUnityWindow)) return startupUnityWindow;
            uint threadId = GetCurrentThreadId();
            IntPtr titledUnityWindow = IntPtr.Zero, untitledUnityWindow = IntPtr.Zero, fallback = IntPtr.Zero;
            var className = new System.Text.StringBuilder(256);
            var title = new System.Text.StringBuilder(256);
            IntPtr parentArg = TryGetParentHwndArg();
            if (parentArg != IntPtr.Zero && IsWindow(parentArg))
            {
                EnumThreadWindowsCallback childCallback = (candidate, parameter) =>
                {
                    if (GetWindowThreadProcessId(candidate, out _) != threadId) return true;
                    className.Clear();
                    if (GetClassNameW(candidate, className, className.Capacity) == 0 ||
                        className.ToString() != "UnityWndClass") return true;
                    title.Clear();
                    if (GetWindowTextW(candidate, title, title.Capacity) > 0 && !string.IsNullOrWhiteSpace(title.ToString()))
                    {
                        titledUnityWindow = candidate;
                        return false;
                    }
                    if (untitledUnityWindow == IntPtr.Zero) untitledUnityWindow = candidate;
                    return true;
                };
                EnumChildWindows(parentArg, childCallback, IntPtr.Zero);
                GC.KeepAlive(childCallback);
                if (titledUnityWindow != IntPtr.Zero) return titledUnityWindow;
                if (untitledUnityWindow != IntPtr.Zero) return untitledUnityWindow;
            }
            EnumThreadWindowsCallback callback = (candidate, parameter) =>
            {
                className.Clear();
                if (GetClassNameW(candidate, className, className.Capacity) > 0 &&
                    className.ToString() == "UnityWndClass")
                {
                    title.Clear();
                    if (GetWindowTextW(candidate, title, title.Capacity) > 0 && !string.IsNullOrWhiteSpace(title.ToString()))
                    {
                        titledUnityWindow = candidate;
                        return false;
                    }
                    if (untitledUnityWindow == IntPtr.Zero) untitledUnityWindow = candidate;
                }
                if (fallback == IntPtr.Zero && IsWindowVisible(candidate) &&
                    GetWindow(candidate, 4) == IntPtr.Zero)
                    fallback = candidate;
                return true;
            };
            EnumThreadWindows(threadId, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            if (titledUnityWindow != IntPtr.Zero) return titledUnityWindow;
            if (untitledUnityWindow != IntPtr.Zero) return untitledUnityWindow;
            if (fallback != IntPtr.Zero) return fallback;
            IntPtr active = GetActiveWindow();
            if (active != IntPtr.Zero && GetWindowThreadProcessId(active, out _) == threadId)
                return active;
            using (var process = Process.GetCurrentProcess())
            {
                IntPtr main = process.MainWindowHandle;
                if (main != IntPtr.Zero && GetWindowThreadProcessId(main, out _) == threadId)
                    return main;
            }
            return IntPtr.Zero;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool EnumThreadWindowsCallback(IntPtr window, IntPtr parameter);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumThreadWindows(uint threadId, EnumThreadWindowsCallback callback, IntPtr parameter);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr parent, EnumThreadWindowsCallback callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetClassNameW(IntPtr window, System.Text.StringBuilder className, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetWindowTextW(IntPtr window, System.Text.StringBuilder title, int maxCount);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr window, IntPtr parent);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, uint size);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong32(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
#endif

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    }
}
