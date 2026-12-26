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
            MessageBox.Show("WalkMode draait al; kijk bij de pictogrammen naast de klok.", "WalkMode");
            return;
        }
        ApplicationConfiguration.Initialize();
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
        using var form = new MainForm(settings, input, sim, chasePlane, SaveSettings);
        using var overlay = new Overlay(settings, sim.Session);
        using var hook = new InputHook(input);
        _ = form.Handle; // Needed before other threads can call BeginInvoke.
        void Ui(Action action) { if (!form.IsDisposed) form.BeginInvoke(action); }

        chasePlane.Log += Log;
        chasePlane.Changed += () => Ui(form.RefreshViews);
        input.Pressed += action => sim.Post(() => sim.Session.Command(action));
        sim.Log += Log;
        sim.StatusChanged += status => { Log(status); Ui(() => form.SetSimStatus(status)); };
        sim.Session.Message += text => { Log(text); Ui(() => overlay.ShowMessage(text)); };
        sim.Session.ProfileChanged += profile =>
        {
            if (profile.Aircraft.Length == 0) return;
            JsonFile.Save(ProfilePath(profile.Aircraft), profile);
            Ui(() => form.ShowProfile(profile));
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
            Ui(() => form.ShowProfile(profile));
        };

        using var menu = new ContextMenuStrip();
        void Open() { form.Show(); form.WindowState = FormWindowState.Normal; form.Activate(); }
        menu.Items.Add("Instellingen", null, (_, _) => Open());
        menu.Items.Add("Map met gegevens", null, (_, _) => System.Diagnostics.Process.Start("explorer.exe", Folder));
        menu.Items.Add("Afsluiten", null, (_, _) => Application.Exit());
        using var tray = new NotifyIcon
        {
            Icon = SystemIcons.Application, Text = "WalkMode", Visible = true, ContextMenuStrip = menu,
        };
        tray.DoubleClick += (_, _) => Open();

        sim.Start();
        _ = Task.Run(() => chasePlane.RunAsync(stop.Token));
        form.Show();
        Application.Run();
        stop.Cancel();
    }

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
