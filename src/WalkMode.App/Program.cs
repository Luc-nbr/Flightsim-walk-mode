using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace WalkMode.App;

internal static class Program
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WalkMode");
    private static readonly object LogLock = new();

    [STAThread]
    private static void Main()
    {
        using var single = new Mutex(true, "WalkMode.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("WalkMode draait al. Je vindt het bij de pictogrammen naast de klok.", "WalkMode");
            return;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new("pack://application:,,,/WalkMode;component/Theme.xaml") });
        Theme.Apply(app.Resources);
        Directory.CreateDirectory(Folder);
        File.Delete(LogPath);

        var settingsPath = Path.Combine(Folder, "settings.json");
        var settings = JsonFile.Load<Settings>(settingsPath).Normalize();
        void SaveSettings() => JsonFile.Save(settingsPath, settings);
        SaveSettings();

        using var stop = new CancellationTokenSource();
        var input = new InputRouter(settings);
        var chasePlane = new ChasePlaneClient(settings);
        using var sim = new SimClient(settings, input, chasePlane);
        var window = new MainWindow(settings, input, sim, chasePlane, SaveSettings);
        var overlay = new Overlay(settings, sim.Session, sim.Probe);
        using var hook = new InputHook(input);
        void Ui(Action action) => app.Dispatcher.BeginInvoke(action);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General) Ui(() => { Theme.Apply(app.Resources); window.ThemeChanged(); });
        };

        chasePlane.Log += Log;
        chasePlane.Changed += () => Ui(window.RefreshViews);
        input.Pressed += action => sim.Post(() => { if (!sim.Probe.Running) sim.Session.Command(action); });
        input.Intercept = key =>
        {
            const int escape = 0x1B, space = 0x20, left = 0x25, up = 0x26, right = 0x27, down = 0x28;
            if (!sim.Probe.Running || (key != escape && !sim.Probe.Waiting)) return false;
            ProbeKey? answer = key switch
            {
                escape => ProbeKey.Cancel, space => ProbeKey.Repeat, left => ProbeKey.Left,
                up => ProbeKey.Up, right => ProbeKey.Right, down => ProbeKey.Down, _ => null,
            };
            if (answer is not { } a) return false;
            sim.Post(() => sim.Probe.Answer(a));
            return true;
        };
        sim.Probe.Finished += (report, complete) =>
        {
            File.WriteAllText(Path.Combine(Folder, "meting.txt"), report);
            Ui(() => window.ShowProbe(report, complete));
        };
        sim.Log += Log;
        sim.StatusChanged += (state, status) => { Log(status); Ui(() => window.SetSimStatus(state, status)); };
        sim.Session.Message += text => { Log(text); Ui(() => overlay.ShowMessage(text)); };
        sim.Session.ProfileChanged += profile =>
        {
            if (profile.Aircraft.Length == 0) return;
            JsonFile.Save(ProfilePath(profile.Aircraft), profile);
            Ui(() => window.ShowProfile(profile));
        };
        string aircraft = "";
        sim.AircraftChanged += title =>
        {
            if (title == aircraft) return;
            aircraft = title;
            Log("Toestel: " + title);
            var profile = JsonFile.Load<AircraftProfile>(ProfilePath(title));
            profile.Aircraft = title;
            sim.Session.LoadProfile(profile);
            Ui(() => window.ShowProfile(profile));
        };

        void Open()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
        using var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("WalkMode openen", null, (_, _) => Open());
        menu.Items.Add("Map met gegevens openen", null, (_, _) => OpenFolder());
        menu.Items.Add("Afsluiten", null, (_, _) => app.Shutdown());
        using var iconFile = Application.GetResourceStream(new("pack://application:,,,/WalkMode;component/walkmode.ico")).Stream;
        using var icon = new System.Drawing.Icon(iconFile, Forms.SystemInformation.SmallIconSize);
        using var tray = new Forms.NotifyIcon { Icon = icon, Text = "WalkMode", Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Open(); };

        sim.Start();
        _ = Task.Run(() => chasePlane.RunAsync(stop.Token));
        window.Show();
        app.Run();
        window.Flush();
        stop.Cancel();
    }

    public static void OpenFolder() => Process.Start("explorer.exe", Folder);

    private static string LogPath => Path.Combine(Folder, "walkmode.log");

    private static string ProfilePath(string aircraft) =>
        Path.Combine(Folder, "profiles", AircraftProfile.FileNameFor(aircraft));

    private static void Log(string text)
    {
        lock (LogLock)
        {
            try { File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}"); }
            catch (IOException) { }
        }
    }
}
