using Avalonia;
using Avalonia.Headless;
#if WAYLAND
using Avalonia.OpenGL;
using Avalonia.Wayland;
#endif

namespace CS2WeaponStudio;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--version")
        {
            Console.WriteLine(Link.BlenderLink.ProgramVersion);         // an update is asked this before it is used
            return 0;
        }
        while (args is ["--log" or "--wayland" or "--x11", ..])
        {
            if (args[0] == "--log") MainWindow.ShowLog = true; else WindowSystem = args[0];
            args = args[1..];
        }
        MainWindow.TestRun = args.Length > 0 && args[0].StartsWith("--");
        if (args.Length >= 5 && args[0] == "--send")
            return SelfTest.Send(args[1..]);
        if (args.Length >= 2 && args[0] == "--list-skins")
            return SelfTest.ListSkins(args[1]);
        if (args.Length >= 1 && args[0] == "--debug-catalog")
            return SelfTest.DebugCatalog(args[1..]);
        if (args.Length >= 2 && args[0] == "--link-test")
            return SelfTest.LinkTest(args[1], args.Length > 2 ? args[2] : null);
        if (args.Length >= 2 && args[0] == "--slab-test")
            return SelfTest.SlabTest(args[1]);
        if (args.Length >= 2 && args[0] == "--ui-tour")
            return SelfTest.UiTour(args[1]);
        if (args.Length >= 2 && args[0] == "--make-icon")
            return SelfTest.MakeIcon(args[1]);
        if (args.Length >= 2 && args[0] == "--vm-test")
            return SelfTest.VmTest(args[1]);
        if (args.Length >= 2 && args[0] == "--item-test")
            return SelfTest.ItemTest(args[1]);
        if (args.Length >= 2 && args[0] == "--3d-probe")
            return SelfTest3D.Probe(args[1..]);
        if (args.Length >= 1 && args[0] == "--3d-fps")
            return SelfTest3D.Fps(args[1..]);
        if (args.Length >= 2 && args[0] == "--3d-ui")
            return SelfTest3D.Ui(args[1], args.Length > 2);
        if (args.Length >= 2 && args[0] == "--seq-test")
            return SelfTest3D.Seq(args[1]);
        if (args.Length >= 2 && args[0] == "--props-test")
            return SelfTest3D.Props(args[1]);
        if (args.Length >= 2 && args[0] == "--sidebar-test")
            return SelfTest3D.SidebarLists(args[1]);
        if (args.Length >= 1 && args[0] == "--edge-test")
            return SelfTest3D.Edges();
        if (args.Length >= 2 && args[0] == "--3d-meshes")
            return SelfTest3D.Meshes(args[1..]);
        if (args.Length >= 2 && args[0] == "--extra-test")
            return SelfTest3D.Extra(args[1]);
        if (args.Length >= 1 && args[0] == "--charm-survey")
            return SelfTest3D.CharmSurvey();
        if (args.Length >= 1 && args[0] == "--charm-places")
            return SelfTest3D.CharmOnAreas();
        if (args.Length >= 1 && args[0] == "--pace-test")
            return SelfTest3D.Pace();
        if (args.Length >= 1 && args[0] == "--charm-areas")
            return SelfTest3D.CharmAreas();
        if (args.Length >= 1 && args[0] == "--charm-test")
            return SelfTest3D.Charms();
        if (args.Length >= 2 && args[0] == "--addon-test")
            return SelfTest3D.AddOns(args[1]);
        if (args.Length >= 1 && args[0] == "--charm-move")
            return SelfTest3D.CharmMove(args[1..]);
        if (args.Length >= 1 && args[0] == "--charm-clips")
            return SelfTest3D.CharmClips();
        if (args.Length >= 3 && args[0] == "--charm-trace")
            return SelfTest3D.CharmTrace(args[1], args[2..]);
        if (args.Length >= 2 && args[0] == "--charm-info")
            return SelfTest3D.CharmInfo(args[1..]);
        if (args.Length >= 2 && args[0] == "--tile-test")
            return SelfTest3D.Tiles(args[1]);
        if (args.Length >= 1 && args[0] == "--3d-weapons")
            return SelfTest3D.Weapons();
        if (args.Length >= 2 && args[0] == "--frost-arms")
            return SelfTestGloves.Arms(args[1..]);
        if (args.Length >= 2 && args[0] == "--trophy-test")
            return SelfTestTrophies.Run(args[1], args.Contains("blender"));
        if (args.Length >= 2 && args[0] == "--trophy-sheet")
            return SelfTestTrophies.Sheet(args[1..]);
        if (args.Length >= 2 && args[0] == "--coin-sheet")
            return SelfTestTrophies.Coins(args[1..]);
        if (args.Length >= 1 && args[0] == "--trophy-list")
            return SelfTestTrophies.List();
        if (args.Length >= 2 && args[0] == "--glove-view-test")
            return SelfTestGloves.Run(args[1]);
        if (args.Length >= 1 && args[0] == "--3d-gloves")
            return SelfTest3D.Gloves();
        if (args.Length >= 1 && args[0] == "--3d-styles")
            return SelfTest3D.Styles();
        if (args.Length >= 2 && args[0] == "--find-sticker")
            return SelfTest3D.FindSticker(args[1]);
        if (args.Length >= 6 && args[0] == "--3d-render")
            return SelfTest3D.Render(args[1..]);
        if (args.Length >= 1 && args[0] == "--layout-test")
            return SelfTestUi.Layout(args[1..]);
        if (args.Length >= 1 && args[0] == "--inventory-test")
            return SelfTestUi.Inventories(args[1..]);
        if (args.Length >= 1 && args[0] == "--busy-test")
            return SelfTestUi.Busy();
        if (args.Length >= 2 && args[0] == "--scale-test")
            return SelfTestScale.Run(args[1], args.Length > 2);
        if (args.Length >= 1 && args[0] == "--input-test")
            return SelfTestUi.Input();
        if (args.Length >= 1 && args[0] == "--state-test")
            return SelfTestUi.State();
        if (args.Length >= 2 && args[0] == "--update-test")
            return SelfTestUi.Update(args[1]);
        if (args.Length >= 3 && args[0] == "--readme-shots")
            return SelfTestUi.ReadmeShots(args[1], args[2]);
        if (args.Length >= 2 && args[0] == "--stage-test")
            return SelfTestUi.StageMemory(args[1..]);
        if (args.Length >= 1 && args[0] == "--pet-clips") return SelfTestPets.Clips();
        if (args.Length >= 1 && args[0] == "--pet-room") return SelfTestPets.Room();
        if (args.Length >= 2 && args[0] == "--pet-dump") return SelfTestPets.Dump(args[1]);
        if (args.Length >= 1 && args[0] == "--pet-looks") return SelfTestPets.Looks();
        if (args.Length >= 2 && args[0] == "--pet-test") return SelfTestPets.Run(args[1], args.Length > 2 && args[2] == "blender");
        if (args.Length >= 2 && args[0] == "--backing-test") return SelfTestBacking.Run(args[1]);
        if (args.Length >= 1 && args[0] == "--charm-roll") return SelfTest3D.CharmRoll(args.Length > 1);
        if (args.Length >= 1 && args[0] == "--charm-stand") return SelfTest3D.CharmStand(args.Length > 1 ? args[1] : "");
        if (args.Length >= 4 && args[0] == "--charm-tilt") return SelfTest3D.CharmTilt(args[1..]);
        if (args.Length >= 1 && args[0] == "--charm-lean") return SelfTest3D.CharmLean(args.Length > 1 ? args[1] : "");
        if (args.Length >= 1 && args[0] == "--memory-test") return SelfTestUi.Memory(args.Length > 1 ? args[1] : "1");
        if (args.Length >= 1 && args[0] == "--monkey-test")
            return SelfTestUi.Monkey(args[1..]);
        if (args.Length >= 1 && args[0] == "--self-update-test")
            return SelfTestUpdate.Run(args[1..]);
        if (args.Length >= 1 && args[0] == "--texture-test")
            return SelfTestTextures.Run(args[1..]);
        if (args.Length >= 1 && args[0] == "--batch-test")
            return SelfTestBatch.Run(args[1..]);
        if (args.Length >= 1 && args[0] == "--sound-test") return SelfTestSound.Run(args[1..]);
        if (args.Length >= 3 && args[0] == "--agent-request") return SelfTestAgents.Request(args[1..]);
        if (args.Length >= 3 && args[0] == "--agent-view") return SelfTestAgents.View(args[1..]);
        if (args.Length >= 1 && args[0] == "--agent-link") return SelfTestAgents.LinkTest();
        if (args.Length >= 2 && args[0] == "--agent-grip") return SelfTestAgents.Grip(args[1..]);
        if (args.Length >= 1 && args[0] == "--agent-snap") return SelfTestAgents.Snap(args[1..]);
        if (args.Length >= 1 && args[0] == "--agent-idle-weapon") return SelfTestAgents.NoWeapon();
        if (args.Length >= 1 && args[0] == "--pw-list") return SelfTestVersions.PerfectWorld();
        if (args.Length >= 2 && args[0] == "--versions-test") return SelfTestVersions.Window(args[1]);
        if (args.Length >= 2 && args[0] == "--export-window") return SelfTestExport.Window(args[1]);
        if (args.Length >= 3 && args[0] == "--export-check") return SelfTestExport.Check(args[1..]);
        if (args.Length >= 3 && args[0] == "--export-twice") return SelfTestExport.Twice(int.Parse(args[1]), int.Parse(args[2]));
        if (args.Length >= 1 && args[0] == "--export-names") return SelfTestExport.Names();
        if (args.Length >= 6 && args[0] == "--export") return SelfTestExport.Write(args[1..]);
        if (args.Length >= 1 && args[0] == "--glitter-list") return SelfTestVersions.Glitter();
        if (args.Length >= 2 && args[0] == "--pw-test") return SelfTestAgents.PerfectWorld(args[1]);
        if (args.Length >= 2 && args[0] == "--agent-window") return SelfTestAgents.Window(args[1]);
        if (args.Length >= 1 && args[0] == "--agent-clips") return SelfTestAgents.Clips(args[1..]);
        if (args.Length >= 1 && args[0] == "--body-clips") return View3D.BodyClips.SelfTest(args.ElementAtOrDefault(1));
        if (args.Length >= 3 && args[0] == "--agent-shot") return SelfTestAgents.Shot(args[1..]);
        if (args.Length >= 5 && args[0] == "--fx-shot") return SelfTestEffects.Shot(args[1..]);
        if (args.Length >= 1 && args[0] == "--fx-test") return SelfTestEffects.Test();
        if (args.Length >= 1 && args[0] == "--look-test") return SelfTestLook.Run(args[1..]);
        if (args.Length >= 1 && args[0] == "--utility-test")
            return SelfTestUtility.Run(args[1..]);
        if (args.Length >= 2 && args[0] == "--log-test") return SelfTestLog.Run(args[1]);
        if (args.Length >= 2 && args[0] == "--log-window") return SelfTestLog.Window(args[1]);
        if (args.Length >= 2 && args[0] == "--ball-test") return SelfTestLog.Ball(args[1]);
        if (args.Length >= 1 && args[0] == "--log-clean") return SelfTestLog.Clean();
        if (args.Length >= 1 && args[0] == "--bench")
            return SelfTest3D.Bench(args[1..]);
        if (args.Length >= 2 && args[0] == "--screenshot")
            return SelfTest.Screenshot(args[1], args.Skip(2).ToArray());
        if (args.Length >= 1 && args[0].StartsWith("--"))
        {
            Console.Error.WriteLine("unknown option " + args[0]);
            return 2;
        }
        LiveLog.Start();
        ErrorLog.Start();
        Game.Preload.Start();
        _ = Task.Run(Settings.RemoveOldCache);
        var app = BuildAvaloniaApp();
        Avalonia.Logging.Logger.Sink = new LiveLog.Framework();
        app.StartWithClassicDesktopLifetime(args);
        Update.ProgramUpdater.Finish();
        return 0;
    }

    /// <summary>Linux: "--wayland" or "--x11" if the user asked for one of them, else empty.</summary>
    public static string WindowSystem { get; private set; } = "";

    public static AppBuilder BuildAvaloniaApp()
    {
        var b = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // the plain OpenGL that Linux has, instead of ANGLE: for tests on Windows
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("CS2WS_GL") == "desktop") b = b.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Wgl] });
        // Linux: with EGL as a second way to the graphics card
        if (OperatingSystem.IsLinux()) b = b.With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software] });
#if WAYLAND
        // Wayland where the desktop has it, else X11. The 3D view needs OpenGL 3.3 or OpenGL ES 3.0
        if (WindowSystem != "--x11")
        {
            b = b.With(new WaylandPlatformOptions { GlProfiles = [new(GlProfileType.OpenGL, 4, 0), new(GlProfileType.OpenGL, 3, 3), new(GlProfileType.OpenGLES, 3, 2), new(GlProfileType.OpenGLES, 3, 0), new(GlProfileType.OpenGLES, 2, 0)] });
            b = WindowSystem == "--wayland" ? b.UseWayland() : b.UseWaylandWithFallback();
        }
#endif
        return b;
    }
}
