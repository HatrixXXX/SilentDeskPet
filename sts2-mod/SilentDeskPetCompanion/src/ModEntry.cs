using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

[assembly: TargetFramework(".NETCoreApp,Version=v9.0", FrameworkDisplayName = ".NET 9.0")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace SilentDeskPetCompanion;

[ModInitializer(nameof(Init))]
public static class ModEntry
{
    private static int initialized;
    private static SceneTree? tree;
    private static PetBridgeClient? bridge;
    private static GameStateObserver? observer;
    private static SetupBanner? banner;
    private static bool bannerDismissed;
    private static bool bannerFailed;

    public static void Init()
    {
        if (Interlocked.Exchange(ref initialized, 1) != 0) return;
        try
        {
            CompanionConfig config = CompanionConfig.LoadOrCreate();
            bridge = new PetBridgeClient(config);
            observer = new GameStateObserver(bridge);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => OnShutdown();
            tree = (SceneTree)Engine.GetMainLoop();
            tree.ProcessFrame += OnFrame;
            tree.Root.TreeExiting += OnShutdown;
            _ = bridge.TryConnectOrLaunchAsync();
            Log.Info("SilentDeskPetCompanion 1.0.0 initialized (affects_gameplay: false).");
        }
        catch (Exception error)
        {
            Log.Error("SilentDeskPetCompanion initialization: " + error.Message);
        }
    }

    private static void OnFrame()
    {
        if (tree == null || bridge == null) return;
        observer?.Tick(tree.Root.GetProcessDeltaTime());
        if (banner?.Dismissed == true)
        {
            bannerDismissed = true;
            banner = null;
        }
        if (!bridge.LauncherMissing || bridge.Connected)
        {
            banner?.Close();
            banner = null;
        }
        else if (banner == null && !bannerDismissed && !bannerFailed)
        {
            try { banner = new SetupBanner(tree, bridge); }
            catch (Exception error)
            {
                bannerFailed = true;
                Log.Warn("SilentDeskPetCompanion setup banner: " + error.Message);
            }
        }
    }

    private static void OnShutdown() => bridge?.NotifyGameExiting();
}
