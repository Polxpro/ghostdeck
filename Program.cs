using System.Threading;

namespace GhostDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Signed model-database override (ModelDb): a downloaded, verified, NEWER database
        // replaces the compiled tables for this run - for the tray app and the CLI alike.
        if (ModelDb.LoadOverride() is { } db) Devices.ApplyOverride(db);

        // Any argument = CLI mode: forwarded to the running instance over the pipe, or executed
        // one-shot against the EC. The tray app itself never starts with arguments.
        // --stats-demo (1.44): the Statystyki view, the catalogue badges and the Community tile on a
        // built-in sample summary, to look at them before the server has a week worth showing. A
        // running instance takes the switch over the pipe and shows its window; otherwise this
        // process starts the tray app in demo mode (args stays whole, so the elevated relaunch
        // below carries the switch too).
        bool demo = args.Length == 1 && args[0] == "--stats-demo";
        // --own-wmi-only: a test switch for GhostDeck's own description of the laptop's method
        // interface (Core/OwnSchema.cs). The tray app starts as it would on a Windows without the
        // vendor's description: their classes are not called, so the consent card comes up and
        // everything then goes through our classes. Like --stats-demo, args stays whole and the
        // elevated relaunch carries the switch.
        bool ownOnly = args.Length == 1 && args[0] == "--own-wmi-only";
        if (demo)
        {
            if (Cli.TrySendToRunning(args, out _, out _)) return 0;
            Stats.DemoMode = true;
        }
        else if (ownOnly) OwnSchema.OnlyOwn = true;
        else if (args.Length > 0) return Cli.Run(args);

        // Tray start. A running instance only has to show its window - any process may ask it,
        // elevated or not. Otherwise the tray needs the EC, so an unelevated launch (double-click,
        // a pinned icon) goes through the one UAC prompt and ends here; the autostart task starts
        // elevated already (RL HIGHEST) and never sees that prompt.
        if (Elevation.SignalRunningInstance()) return 0;
        if (!Elevation.IsElevated) return Elevation.Relaunch(args, wait: false);

        Taskbar.SetProcessId();   // the jump list and the pinned icon hang on this identity
        using var showSignal = Elevation.CreateShowEvent();
        using var mtx = new Mutex(true, "GhostDeck_SingleInstance", out bool createdNew);
        if (!createdNew) { showSignal.Set(); return 0; }   // already running - ask it to show its window

        // Fork (Pol): always start in EXTREME and always run at logon. Re-asserted on
        // every launch, so no settings toggle can undo it: the autostart task is
        // (re)registered here, and the startup profile is pinned to Extreme with the
        // AC/battery auto-switch off so nothing overrides it at start.
        try
        {
            Autostart.Set(true);
            var pinned = AppSettings.Load();
            pinned.Autostart = true;
            pinned.RestoreProfileOnResume = true;
            pinned.StartupProfile = "Extreme";
            pinned.AutoSwitchEnabled = false;
            pinned.ProfileOnAC = "Extreme";
            pinned.ProfileOnBattery = "Extreme";
            pinned.ScheduleEnabled = false;
            pinned.UpdateCheckEnabled = false;   // an official update would overwrite this fork
            pinned.Save();
        }
        catch { }

        Updater.CleanupAfterUpdate();   // drop leftover GhostDeck.update.exe / .bak from a previous update
        AppLifecycle.Install();         // shutdown flag + no WinForms crash dialog, ever
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // Fork (Pol) watchdog: the startup pin alone was not enough - the EC, MSI
        // Center or a scene can drop the machine back to Balanced later, and this
        // laptop shuts down from heat outside Extreme. Every 15 s ask the running
        // app for its profile over its own CLI pipe and put Extreme back if it
        // drifted. Status first, so nothing is re-applied (or shown) while it holds.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(15000);
            while (true)
            {
                try
                {
                    if (Cli.TrySendToRunning(new[] { "--status" }, out string resp, out int code)
                        && code == 0
                        && !resp.Replace(" ", "").Contains("\"profile\":\"Extreme\"")
                        && !resp.Replace(" ", "").Contains("\"profile\":null"))
                        Cli.TrySendToRunning(new[] { "--profile", "Extreme" }, out _, out _);
                }
                catch { }
                Thread.Sleep(15000);
            }
        }) { IsBackground = true, Name = "ExtremeWatchdog" };
        watchdog.Start();

        Application.Run(new TrayContext());

        // "Remove" was pressed in Settings while the app was talking through GhostDeck's own
        // classes: they go now that the tray has shut down and nothing calls them any more, and
        // the app starts again without them.
        if (OwnSchema.RemoveAtExit)
        {
            // the history line comes after the fact, and says so when Windows kept them
            string? err = OwnSchema.Remove();
            try
            {
                if (err == null) ChangeLog.Add(ChangeSource.Panel, Lang.T("own_log_removed"));
                else ChangeLog.Add(ChangeSource.Panel, Lang.T("own_remove_failed"), err);
            }
            catch { }   // a page that listened to the history is gone with the tray
            if (err != null) AppLifecycle.Report(new InvalidOperationException("own WMI description: " + err), "own-schema-remove");
            try
            {
                // Started a moment later, through cmd: while this process is alive its "show your
                // window" event still exists, and a new instance would only signal it and leave.
                // ping is the wait that needs no console.
                string again = "\"" + Environment.ProcessPath + "\"" + string.Concat(args.Select(a => " " + a));
                var psi = new System.Diagnostics.ProcessStartInfo(
                    System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/c ping -n 3 127.0.0.1 >nul & start \"\" " + again)
                    { UseShellExecute = false, CreateNoWindow = true };
                System.Diagnostics.Process.Start(psi)?.Dispose();
            }
            catch { }
        }
        return 0;
    }
}
