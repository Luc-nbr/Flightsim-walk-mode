using System.ComponentModel;
using System.Globalization;
using System.Net.WebSockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace WalkMode.App;

/// <summary>The settings window: the current aircraft, the walking person and the keys.</summary>
internal sealed partial class MainWindow : Window
{
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-NL");

    private static readonly (string Title, (GameAction Action, string Name)[] Keys)[] KeyGroups =
    {
        ("Altijd in de sim", new[]
        {
            (GameAction.ToggleWalk, "Lopen beginnen of stoppen"), (GameAction.ToggleEdit, "Toestel inrichten"),
        }),
        ("Tijdens het lopen", new[]
        {
            (GameAction.Forward, "Vooruit"), (GameAction.Back, "Achteruit"), (GameAction.Left, "Links"),
            (GameAction.Right, "Rechts"), (GameAction.Run, "Rennen"), (GameAction.Crouch, "Hurken"),
            (GameAction.Interact, "Clickspot gebruiken"), (GameAction.FreeCursor, "Muis vrij, zolang ingedrukt"),
        }),
        ("Tijdens het inrichten", new[]
        {
            (GameAction.EditAddSpot, "Clickspot plaatsen"), (GameAction.EditAddPoint, "Vloerpunt plaatsen"),
            (GameAction.EditNewPath, "Nieuw looppad beginnen"), (GameAction.EditDelete, "Verwijderen"),
            (GameAction.EditUp, "Omhoog"), (GameAction.EditDown, "Omlaag"),
        }),
    };

    private readonly Settings _settings;
    private readonly InputRouter _input;
    private readonly SimClient _sim;
    private readonly ChasePlaneClient _chasePlane;
    private readonly Action _save;
    private readonly AircraftMap _map = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _personTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly Dictionary<GameAction, (KeyButton Button, TextBlock Conflict)> _keys = new();
    private AircraftProfile _profile = new();
    private SimState _simState = SimState.Waiting;
    private string _simText = "", _shown = "";
    private Action? _noticeAction;
    private (string Text, Action Action)? _undo;

    private sealed record ViewItem(string Guid, string Name) { public override string ToString() => Name; }

    public MainWindow(Settings settings, InputRouter input, SimClient sim, ChasePlaneClient chasePlane, Action save)
    {
        (_settings, _input, _sim, _chasePlane, _save) = (settings, input, sim, chasePlane, save);
        InitializeComponent();
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/WalkMode;component/walkmode.ico"));
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        MapHost.Children.Add(_map);
        BuildWalkPage();
        BuildKeysPage();
        _saveTimer.Tick += (_, _) => Flush();
        _undoTimer.Tick += (_, _) => { _undoTimer.Stop(); _undo = null; ShowNotice(); };
        _personTimer.Tick += (_, _) =>
        {
            var s = _sim.Session.Snapshot;
            _map.Person = s.State >= WalkState.StandingUp ? s.Pose : null;
        };
        IsVisibleChanged += (_, _) => _personTimer.IsEnabled = IsVisible;
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        ShowProfile(_profile);
        ShowNotice();
        ProbeText.Text = ProbeIntro;
    }

    /// <summary>Drawn parts do not follow a change of colours by themselves.</summary>
    public void ThemeChanged()
    {
        Theme.ApplyTitleBar(this);
        _map.InvalidateVisual();
        foreach (StackPanel p in Postures.Children) p.Children[0].InvalidateVisual();
    }

    /// <summary>Writes settings that were changed a moment ago.</summary>
    public void Flush()
    {
        if (!_saveTimer.IsEnabled) return;
        _saveTimer.Stop();
        _save();
    }

    public void SetSimStatus(SimState state, string text)
    {
        (_simState, _simText) = (state, text);
        ShowNotice();
        ShowProfile(_profile);
    }

    public void RefreshViews()
    {
        ShowNotice();
        ShowProfile(_profile);
    }

    public void ShowProfile(AircraftProfile profile)
    {
        _profile = profile;
        _map.Show(profile);

        // Rebuild rows only if something in them changed, so a slider keeps its drag.
        string content = string.Join('\n', profile.Spots.Select(s => $"{s.GetHashCode()}|{s.Name}|{s.ViewGuid}")
            .Concat(profile.Paths.Select(p => $"{p.GetHashCode()}|{p.Points.Count}"))
            .Concat(_chasePlane.Views.Select(v => v.Guid + v.Name))
            .Append(profile.Aircraft).Append(_simState.ToString()).Append(string.Join(',', _settings.Keys.Values)));
        if (content == _shown) return;
        _shown = content;

        bool empty = profile.Spots.Count == 0 && profile.Paths.Count == 0;
        AircraftName.Text = profile.Aircraft.Length > 0 ? profile.Aircraft : "Nog geen toestel geladen";
        Lists.Visibility = MapHost.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Steps.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) BuildSteps(profile.Aircraft.Length > 0);

        SpotRows.Children.Clear();
        foreach (var spot in profile.Spots) SpotRows.Children.Add(SpotRow(spot));
        if (profile.Spots.Count == 0)
            SpotRows.Children.Add(Sentence($"Nog geen. Kies een ChasePlane-view, druk in de sim op {Key(GameAction.ToggleEdit)} en dan op {Key(GameAction.EditAddSpot)}."));
        PathRows.Children.Clear();
        for (int i = 0; i < profile.Paths.Count; i++) PathRows.Children.Add(PathRow(profile.Paths[i], i));
        if (profile.Paths.Count == 0)
            PathRows.Children.Add(Sentence($"Nog geen, dus je loopt overal doorheen. Druk in de sim op {Key(GameAction.ToggleEdit)} en zet met {Key(GameAction.EditAddPoint)} punten op de vloer."));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // The window goes to the tray; the tray menu closes the program.
        if (!Dispatcher.HasShutdownStarted) { e.Cancel = true; Hide(); }
        Flush();
        base.OnClosing(e);
    }

    private void TabChanged(object sender, RoutedEventArgs e)
    {
        if (ProbePage == null) return; // Still loading.
        AircraftPage.Visibility = AircraftTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WalkPage.Visibility = WalkTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ProbePage.Visibility = ProbeTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        KeysPage.Visibility = KeysTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Status ----

    private void ShowNotice()
    {
        bool sim = _simState == SimState.Connected, chase = _chasePlane.Connected;
        Connection.Text = sim && chase ? "Verbonden met MSFS en ChasePlane"
            : sim ? "Verbonden met MSFS" : chase ? "Verbonden met ChasePlane" : "Niet verbonden";

        (string? text, string? button, Action? action) = _undo is { } undo ? (undo.Text, "Ongedaan maken", undo.Action)
            : _simState switch
            {
                SimState.NoLibrary => (_simText, "Bestand kiezen", PickLibrary),
                SimState.Failed => (_simText + " Details staan in het logboek.", "Map openen", Program.OpenFolder),
                SimState.Waiting => ("Start MSFS 2024 en laad een vlucht.", null, null),
                _ when !chase => ("ChasePlane is niet gevonden. Lopen werkt al; start ChasePlane om ook naar views te springen.", null, null),
                _ => ((string?)null, (string?)null, (Action?)null),
            };
        Notice.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        NoticeText.Text = text;
        NoticeButton.Content = button;
        NoticeButton.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
        _noticeAction = action;
    }

    private void NoticeClicked(object sender, RoutedEventArgs e) => _noticeAction?.Invoke();

    private void PickLibrary()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Kies SimConnect.dll", Filter = "SimConnect.dll|SimConnect.dll" };
        if (dialog.ShowDialog(this) != true) return;
        _settings.SimConnectDll = dialog.FileName; // The sim thread tries again every few seconds.
        _save();
    }

    private void OfferUndo(string text, Action action)
    {
        _undo = (text, () =>
        {
            _undoTimer.Stop();
            _undo = null;
            action();
            ShowNotice();
        });
        _undoTimer.Stop();
        _undoTimer.Start();
        ShowNotice();
    }

    // ---- Aircraft ----

    private void BuildSteps(bool hasAircraft)
    {
        Steps.Children.Clear();
        Steps.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Note"), Margin = new(0, 0, 0, 22),
            Text = hasAircraft ? "Dit toestel is nog niet ingericht. Dat doe je één keer, in de sim:"
                : "Laad een vlucht. Daarna richt je het toestel één keer in, in de sim:",
        });
        var steps = new FormattableString[]
        {
            $"Kies in ChasePlane de view waar je naartoe wilt springen, bijvoorbeeld je stoel.",
            $"Druk op {Key(GameAction.ToggleEdit)}. Je zweeft nu vrij rond vanaf die plek.",
            $"Druk op {Key(GameAction.EditAddSpot)} om hier een clickspot voor die view te plaatsen.",
            $"Zweef door het gangpad en druk bij elke bocht op {Key(GameAction.EditAddPoint)}. De punten vormen samen een looppad.",
            $"Druk weer op {Key(GameAction.ToggleEdit)} om te lopen. Later begin je met {Key(GameAction.ToggleWalk)}.",
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var row = new DockPanel { Margin = new(0, 0, 0, 16) };
            row.Children.Add(new TextBlock { Text = $"{i + 1}", FontWeight = FontWeights.Bold, FontSize = 15, Width = 30 });
            var text = Sentence(steps[i]);
            text.SetResourceReference(ForegroundProperty, "Ink");
            row.Children.Add(text);
            Steps.Children.Add(row);
        }
    }

    private FrameworkElement SpotRow(Spot spot)
    {
        var name = new TextBox { Text = spot.Name, Width = 128 };
        AutomationProperties.SetName(name, "Naam van de clickspot");
        void Rename()
        {
            var text = name.Text.Trim();
            if (text.Length == 0) name.Text = spot.Name;
            else if (text != spot.Name) Edit(() => spot.Name = text);
        }
        name.LostKeyboardFocus += (_, _) => Rename();
        name.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Rename(); };

        var items = new List<ViewItem> { new("", "Kies een view") };
        items.AddRange(_chasePlane.Views.Select(v => new ViewItem(v.Guid, v.Name)));
        if (items.All(i => i.Guid != spot.ViewGuid))
            items.Add(new(spot.ViewGuid, spot.ViewName + (_chasePlane.Views.Count > 0 ? " (ontbreekt)" : "")));
        var view = new ComboBox { ItemsSource = items, SelectedItem = items.First(i => i.Guid == spot.ViewGuid), Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetName(view, "ChasePlane-view");
        view.SelectionChanged += (_, _) =>
        {
            if (view.SelectedItem is ViewItem item && item.Guid != spot.ViewGuid)
                Edit(() => (spot.ViewGuid, spot.ViewName) = (item.Guid, item.Guid.Length > 0 ? item.Name : ""));
        };

        var profile = _profile;
        var delete = Delete(spot.Name, () =>
        {
            int index = profile.Spots.IndexOf(spot);
            Edit(() => profile.Spots.Remove(spot));
            OfferUndo($"Clickspot {spot.Name} is verwijderd.",
                () => EditIfCurrent(profile, () => profile.Spots.Insert(Math.Clamp(index, 0, profile.Spots.Count), spot)));
        });
        var row = Row(name, delete, view);
        row.MouseEnter += (_, _) => _map.Highlight = spot;
        row.MouseLeave += (_, _) => _map.Highlight = null;
        return row;
    }

    private FrameworkElement PathRow(WalkPath path, int number)
    {
        var name = new TextBlock
        {
            Width = 128, VerticalAlignment = VerticalAlignment.Center,
            Text = $"Pad {number + 1}, {path.Points.Count} {(path.Points.Count == 1 ? "punt" : "punten")}",
        };
        var value = new TextBlock { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var width = new Slider { Minimum = 30, Maximum = 300, TickFrequency = 5, SmallChange = 5, LargeChange = 20, Value = path.Radius * 200, Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetName(width, $"Breedte van pad {number + 1}");
        void Label() => value.Text = $"{width.Value:0} cm";
        Label();
        width.ValueChanged += (_, _) => { double radius = width.Value / 200; Label(); Edit(() => path.Radius = radius); };
        var slider = new DockPanel();
        DockPanel.SetDock(value, Dock.Right);
        slider.Children.Add(value);
        slider.Children.Add(width);

        var profile = _profile;
        return Row(name, Delete($"pad {number + 1}", () =>
        {
            Edit(() => profile.Paths.Remove(path));
            OfferUndo($"Pad {number + 1} is verwijderd.",
                () => EditIfCurrent(profile, () => profile.Paths.Insert(Math.Min(number, profile.Paths.Count), path)));
        }), slider);
    }

    private Button Delete(string what, Action action)
    {
        var button = new Button { Content = "Wis", Style = (Style)FindResource("Quiet") };
        AutomationProperties.SetName(button, "Wis " + what);
        button.Click += (_, _) => action();
        return button;
    }

    private static DockPanel Row(FrameworkElement left, FrameworkElement right, FrameworkElement fill)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 8), Background = System.Windows.Media.Brushes.Transparent };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(left);
        row.Children.Add(right);
        row.Children.Add(fill);
        return row;
    }

    /// <summary>The profile belongs to the sim thread.</summary>
    private void Edit(Action change) => _sim.Post(() => { change(); _sim.Session.ProfileEdited(); });

    private void EditIfCurrent(AircraftProfile profile, Action change) { if (profile == _profile) Edit(change); }

    // ---- Walking ----

    private void BuildWalkPage()
    {
        Pose(Posture.Standing, "Lichaamslengte", 100, 230, 1, () => _settings.BodyHeightCm, v => _settings.BodyHeightCm = v, v => $"{v:0} cm");
        Pose(Posture.Crouching, "Gehurkt", 30, 95, 1, () => _settings.CrouchPercent, v => _settings.CrouchPercent = v, v => $"{v:0}% van staand");
        Pose(Posture.Sitting, "Ooghoogte in de stoel", 50, 200, 1, () => _settings.SeatedEyeHeight * 100, v => _settings.SeatedEyeHeight = v / 100, v => $"{v:0} cm");

        string Speed(double v) => (v * 3.6).ToString("0.0", Dutch) + " km/u";
        Heading(WalkLeft, "Tempo");
        Slide(WalkLeft, "Lopen", 0.5, 3, 0.1, () => _settings.WalkSpeed, v => _settings.WalkSpeed = v, Speed);
        Slide(WalkLeft, "Rennen", 1, 6, 0.1, () => _settings.RunSpeed, v => _settings.RunSpeed = v, Speed);
        Slide(WalkLeft, "Gehurkt", 0.2, 2, 0.1, () => _settings.CrouchSpeed, v => _settings.CrouchSpeed = v, Speed);
        Slide(WalkLeft, "Hoofdbeweging", 0, 3, 0.1, () => _settings.HeadBob, v => _settings.HeadBob = v, v => v < 0.05 ? "uit" : $"{v * 100:0}%");
        Check(WalkLeft, "Rennen blijft aan na één druk", () => _settings.RunIsToggle, v => _settings.RunIsToggle = v);
        Check(WalkLeft, "Hurken blijft aan na één druk", () => _settings.CrouchIsToggle, v => _settings.CrouchIsToggle = v);

        Heading(WalkRight, "Kijken");
        Slide(WalkRight, "Muisgevoeligheid", 0.01, 0.4, 0.01, () => _settings.MouseSensitivity, v => _settings.MouseSensitivity = v, v => $"{v * 1000:0}%");
        Slide(WalkRight, "Beeldhoek", 20, 100, 1, () => _settings.FovDegrees, v => _settings.FovDegrees = v, v => $"{v:0}°");
        Check(WalkRight, "Omhoog en omlaag omkeren", () => _settings.InvertMouse, v => _settings.InvertMouse = v);

        Heading(WalkRight, "Clickspots", 22);
        Slide(WalkRight, "Bereik", 0.5, 10, 0.1, () => _settings.SpotReach, v => _settings.SpotReach = v, v => v.ToString("0.0", Dutch) + " m");
        Slide(WalkRight, "Mikmarge", 2, 30, 1, () => _settings.SpotAngle, v => _settings.SpotAngle = v, v => $"{v:0}°");
        Slide(WalkRight, "Opstaan en zitten", 0, 3, 0.1, () => _settings.TransitionSeconds, v => _settings.TransitionSeconds = v, v => v.ToString("0.0", Dutch) + " s");
        Check(WalkRight, "Clickspots en meldingen in beeld", () => _settings.ShowOverlay, v => _settings.ShowOverlay = v);
        Check(WalkRight, "Clickspots anders uitlijnen", () => _settings.FovIsHorizontal, v => _settings.FovIsHorizontal = v,
            "Zet aan als ze van hun plek schuiven wanneer je rondkijkt.");
    }

    private void Pose(Posture posture, string title, double min, double max, double step, Func<double> get, Action<double> set, Func<double, string> show)
    {
        var panel = new StackPanel { Margin = new(14, 0, 14, 0) };
        panel.Children.Add(new BodyFigure(_settings, posture) { Margin = new(0, 0, 0, 10) });
        var value = new TextBlock { TextAlignment = TextAlignment.Right };
        var label = new DockPanel();
        DockPanel.SetDock(value, Dock.Right);
        label.Children.Add(value);
        label.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold });
        panel.Children.Add(label);
        panel.Children.Add(Slider(title, min, max, step, get, v =>
        {
            set(v);
            // The length changes all three figures.
            foreach (StackPanel p in Postures.Children) p.Children[0].InvalidateVisual();
        }, show, value));
        Postures.Children.Add(panel);
    }

    private void Heading(Panel panel, string text, double top = 0) =>
        panel.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Heading"), Margin = new(0, top, 0, 8) });

    private void Slide(Panel panel, string text, double min, double max, double step, Func<double> get, Action<double> set, Func<double, string> show)
    {
        var value = new TextBlock { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid();
        foreach (var width in new[] { new GridLength(142), new GridLength(1, GridUnitType.Star), new GridLength(78) })
            row.ColumnDefinitions.Add(new() { Width = width });
        var slider = Slider(text, min, max, step, get, set, show, value);
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(value, 2);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(slider);
        row.Children.Add(value);
        panel.Children.Add(row);
    }

    private Slider Slider(string name, double min, double max, double step, Func<double> get, Action<double> set, Func<double, string> show, TextBlock value)
    {
        // A value from an edited file may lie outside the usual range.
        double now = get();
        var slider = new Slider
        {
            Minimum = Math.Min(min, now), Maximum = Math.Max(max, now), TickFrequency = step, SmallChange = step, LargeChange = step * 5, Value = now,
        };
        AutomationProperties.SetName(slider, name);
        value.Text = show(now);
        slider.ValueChanged += (_, _) =>
        {
            double v = Math.Round(slider.Value, 3);
            set(v);
            value.Text = show(v);
            SaveSoon();
        };
        return slider;
    }

    private void Check(Panel panel, string text, Func<bool> get, Action<bool> set, string? help = null)
    {
        var box = new CheckBox { Content = text, IsChecked = get() };
        box.Click += (_, _) => { set(box.IsChecked == true); SaveSoon(); };
        panel.Children.Add(box);
        if (help == null) return;
        AutomationProperties.SetHelpText(box, help);
        panel.Children.Add(new TextBlock { Text = help, Style = (Style)FindResource("Note"), Margin = new(28, 0, 0, 0) });
    }

    private void SaveSoon()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ---- Measurement ----

    private const string ProbeIntro = "Zet je toestel stil op de grond, met de cockpit in beeld. De meting duurt ongeveer twee minuten. "
        + "WalkMode beweegt de camera en vraagt in beeld wat je ziet; je antwoordt met de pijltjestoetsen. Daarna wisselt WalkMode "
        + "met Shift+C naar de walkaround en weer terug. Zie je geen tekst in beeld, zet MSFS dan in een venster of randloos.";
    private string _report = "";

    public void ShowProbe(string report, bool complete)
    {
        _report = report;
        ProbeStart.IsEnabled = true;
        ProbeStart.Content = "Opnieuw meten";
        ProbeCopy.Content = "Verslag kopiëren";
        ProbeCopy.Visibility = Visibility.Visible;
        ProbeTitle.Text = complete ? "De meting is klaar" : "De meting is niet afgemaakt";
        string last = report.TrimEnd().Split('\n')[^1];
        ProbeText.Text = complete ? "Kopieer het verslag en plak het in de chat. Er staan alleen gegevens van de sim en je antwoorden in, met de plek van je toestel."
            : $"Reden: {last[(last.IndexOf("  ", StringComparison.Ordinal) + 2)..].Trim()}. Meet opnieuw, of kopieer het verslag als het steeds misgaat.";
        ProbeTab.IsChecked = true;
    }

    private void ProbeStartClicked(object sender, RoutedEventArgs e)
    {
        if (_simState != SimState.Connected || _profile.Aircraft.Length == 0)
        {
            ProbeText.Text = "Start eerst MSFS en laad een vlucht. " + ProbeIntro;
            return;
        }
        ProbeStart.IsEnabled = false;
        ProbeTitle.Text = "Ga nu naar MSFS";
        ProbeText.Text = "Klik in de sim; de meting begint dan vanzelf. Met Esc stop je.";
        ProbeCopy.Visibility = Visibility.Collapsed;
        _sim.StartProbe(_profile.Aircraft);
    }

    private void ProbeCopyClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_report);
            ProbeCopy.Content = "Gekopieerd";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Program.OpenFolder(); // Another program holds the clipboard; meting.txt has the same text.
        }
    }

    // ---- Keys ----

    private void BuildKeysPage()
    {
        for (int i = 0; i < KeyGroups.Length; i++)
        {
            var panel = i < 2 ? KeysLeft : KeysRight;
            Heading(panel, KeyGroups[i].Title, i == 1 ? 24 : 0);
            foreach (var (action, name) in KeyGroups[i].Keys)
            {
                var button = new KeyButton { Key = _settings.Keys[action], VerticalAlignment = VerticalAlignment.Top };
                AutomationProperties.SetName(button, $"Toets voor {name}");
                button.Picked += chord => { _settings.Keys[action] = chord.ToString(); KeysChanged(); };
                var conflict = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 0) };
                conflict.SetResourceReference(ForegroundProperty, "Warn");
                var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(new TextBlock { Text = name });
                label.Children.Add(conflict);
                var row = new DockPanel { Margin = new(0, 0, 0, 6) };
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
                row.Children.Add(label);
                panel.Children.Add(row);
                _keys[action] = (button, conflict);
            }
        }
        KeysRight.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Note"), Margin = new(0, 24, 0, 12),
            Text = "Klik op een toets en druk op de nieuwe toets of combinatie. Esc annuleert.",
        });
        var reset = new Button { Content = "Standaardtoetsen terugzetten", HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (_, _) =>
        {
            var old = new Dictionary<GameAction, string>(_settings.Keys);
            void Set(IEnumerable<KeyValuePair<GameAction, string>> keys)
            {
                foreach (var (action, key) in keys) _settings.Keys[action] = key;
                KeysChanged();
            }
            Set(Settings.DefaultKeys);
            OfferUndo("De standaardtoetsen zijn teruggezet.", () => Set(old));
        };
        KeysRight.Children.Add(reset);
        MarkConflicts();
    }

    private void KeysChanged()
    {
        MarkConflicts();
        _input.Rebuild();
        ShowProfile(_profile); // The instructions name the keys.
        SaveSoon();
    }

    private void MarkConflicts()
    {
        var names = KeyGroups.SelectMany(g => g.Keys).ToDictionary(k => k.Action, k => k.Name);
        foreach (var (action, (button, conflict)) in _keys)
        {
            button.Key = _settings.Keys[action];
            var other = names.Keys.Where(a => a != action && _settings.Keys[a] == _settings.Keys[action]).Select(a => names[a]).ToList();
            conflict.Text = "Ook gebruikt voor: " + string.Join(", ", other);
            conflict.Visibility = other.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---- Text with keys in it ----

    private sealed record KeyName(string Text);
    private KeyName Key(GameAction action) => new(_settings.Keys[action]);

    private TextBlock Sentence(FormattableString text)
    {
        var block = new TextBlock { Style = (Style)FindResource("Note"), LineHeight = 22 };
        foreach (var part in System.Text.RegularExpressions.Regex.Split(text.Format, @"(\{\d+\})"))
        {
            if (part.StartsWith('{') && text.GetArgument(int.Parse(part[1..^1])) is KeyName key)
            {
                var run = new Run(key.Text.Replace("+", "\u2060+\u2060")) { FontWeight = FontWeights.Bold };
                run.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                block.Inlines.Add(run);
            }
            else block.Inlines.Add(new Run(part));
        }
        return block;
    }
}
