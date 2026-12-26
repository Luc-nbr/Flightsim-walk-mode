namespace WalkMode.App;

/// <summary>Settings window: person, keys, and the clickspots and floor paths of the current aircraft.</summary>
internal sealed class MainForm : Form
{
    private readonly Settings _settings;
    private readonly InputRouter _input;
    private readonly SimClient _sim;
    private readonly ChasePlaneClient _chasePlane;
    private readonly Action _save;
    private readonly Label _simStatus = new() { AutoSize = true }, _chaseStatus = new() { AutoSize = true };
    private readonly Label _aircraft = new() { AutoSize = true };
    private readonly DataGridView _spots = new(), _paths = new();
    private readonly DataGridViewComboBoxColumn _viewColumn = new() { HeaderText = "ChasePlane-view", FillWeight = 60 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 20000 };
    private AircraftProfile _profile = new();
    private bool _loading;

    private sealed record ViewItem(string Guid, string Name) { public override string ToString() => Name; }

    private static readonly Dictionary<GameAction, string> ActionNames = new()
    {
        [GameAction.ToggleWalk] = "Loopmodus aan/uit", [GameAction.ToggleEdit] = "Bewerkmodus aan/uit",
        [GameAction.Forward] = "Vooruit", [GameAction.Back] = "Achteruit",
        [GameAction.Left] = "Links", [GameAction.Right] = "Rechts",
        [GameAction.Run] = "Rennen", [GameAction.Crouch] = "Hurken",
        [GameAction.Interact] = "Clickspot gebruiken", [GameAction.FreeCursor] = "Muis vrij (vasthouden)",
        [GameAction.EditUp] = "Bewerken: omhoog", [GameAction.EditDown] = "Bewerken: omlaag",
        [GameAction.EditAddPoint] = "Bewerken: vloerpunt", [GameAction.EditNewPath] = "Bewerken: nieuw looppad",
        [GameAction.EditAddSpot] = "Bewerken: clickspot", [GameAction.EditDelete] = "Bewerken: verwijderen",
    };

    public MainForm(Settings settings, InputRouter input, SimClient sim, ChasePlaneClient chasePlane, Action save)
    {
        (_settings, _input, _sim, _chasePlane, _save) = (settings, input, sim, chasePlane, save);
        Text = "WalkMode";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(620, 640);
        MinimumSize = new Size(520, 420);
        StartPosition = FormStartPosition.CenterScreen;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(PersonPage());
        tabs.TabPages.Add(KeysPage());
        tabs.TabPages.Add(AircraftPage());
        var status = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, Padding = new Padding(8),
        };
        status.Controls.AddRange(new Control[] { _simStatus, _chaseStatus });
        Controls.Add(tabs);
        Controls.Add(status);
        SetSimStatus("Wacht op MSFS 2024");
        RefreshViews();
        ShowProfile(_profile);
    }

    public void SetSimStatus(string text) => _simStatus.Text = "MSFS: " + text;

    public void RefreshViews()
    {
        _chaseStatus.Text = "ChasePlane: " + (!_chasePlane.Connected ? "niet verbonden"
            : _chasePlane.Views.Count == 0 ? "verbonden, wacht op views" : $"verbonden, {_chasePlane.Views.Count} views");
        ShowProfile(_profile);
    }

    public void ShowProfile(AircraftProfile profile)
    {
        // Changing a combo box list while its cell is being edited makes the grid fail.
        if (_spots.IsCurrentCellInEditMode) _spots.EndEdit();
        _loading = true;
        _profile = profile;
        _aircraft.Text = profile.Aircraft.Length == 0 ? "Nog geen toestel geladen" : profile.Aircraft;

        var items = new List<ViewItem> { new("", "(geen)") };
        items.AddRange(_chasePlane.Views.Select(v => new ViewItem(v.Guid, v.Name)));
        foreach (var s in profile.Spots)
            if (items.All(i => i.Guid != s.ViewGuid)) items.Add(new(s.ViewGuid, s.ViewName + " (niet gevonden)"));
        _spots.Rows.Clear();
        _viewColumn.DataSource = items;
        _viewColumn.ValueMember = nameof(ViewItem.Guid);
        _viewColumn.DisplayMember = nameof(ViewItem.Name);
        foreach (var s in profile.Spots) _spots.Rows[_spots.Rows.Add(s.Name, s.ViewGuid)].Tag = s;

        _paths.Rows.Clear();
        for (int i = 0; i < profile.Paths.Count; i++)
            _paths.Rows[_paths.Rows.Add($"Pad {i + 1}", profile.Paths[i].Points.Count,
                Math.Round(profile.Paths[i].Radius * 200))].Tag = profile.Paths[i];
        _loading = false;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // The window hides in the tray; the tray menu closes the program.
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    private TabPage PersonPage()
    {
        var (page, table) = Page("Persoon");
        Header(table, "Lichaam");
        Number(table, "Lichaamslengte (cm)", 100, 230, 0, 1, () => _settings.BodyHeightCm, v => _settings.BodyHeightCm = v,
            "De ooghoogte volgt hieruit: 93,6% van de lengte.");
        Number(table, "Hurkhoogte (% van staand)", 30, 95, 0, 5, () => _settings.CrouchPercent, v => _settings.CrouchPercent = v);
        Number(table, "Ooghoogte zittend boven de vloer (m)", 0.5, 2, 2, 0.05, () => _settings.SeatedEyeHeight, v => _settings.SeatedEyeHeight = v,
            "Bepaalt de vloerhoogte zolang er voor dit toestel nog geen vloerpunten zijn.");
        Header(table, "Bewegen");
        Number(table, "Loopsnelheid (m/s)", 0.2, 5, 1, 0.1, () => _settings.WalkSpeed, v => _settings.WalkSpeed = v);
        Number(table, "Rensnelheid (m/s)", 0.2, 10, 1, 0.1, () => _settings.RunSpeed, v => _settings.RunSpeed = v);
        Number(table, "Hurksnelheid (m/s)", 0.1, 5, 1, 0.1, () => _settings.CrouchSpeed, v => _settings.CrouchSpeed = v);
        Number(table, "Hoofdbeweging (0 = uit)", 0, 3, 1, 0.1, () => _settings.HeadBob, v => _settings.HeadBob = v);
        Check(table, "Rennen met één druk aan/uit", () => _settings.RunIsToggle, v => _settings.RunIsToggle = v);
        Check(table, "Hurken met één druk aan/uit", () => _settings.CrouchIsToggle, v => _settings.CrouchIsToggle = v);
        Header(table, "Kijken");
        Number(table, "Muisgevoeligheid", 0.01, 1, 2, 0.01, () => _settings.MouseSensitivity, v => _settings.MouseSensitivity = v);
        Check(table, "Muis omkeren", () => _settings.InvertMouse, v => _settings.InvertMouse = v);
        Number(table, "Beeldhoek (graden)", 10, 120, 0, 1, () => _settings.FovDegrees, v => _settings.FovDegrees = v);
        Check(table, "Beeldhoek is horizontaal", () => _settings.FovIsHorizontal, v => _settings.FovIsHorizontal = v,
            "Zet dit om als de stippen van clickspots niet op hun plek blijven bij het rondkijken.");
        Header(table, "Clickspots");
        Number(table, "Bereik (m)", 0.5, 20, 1, 0.1, () => _settings.SpotReach, v => _settings.SpotReach = v);
        Number(table, "Richtmarge (graden)", 1, 45, 0, 1, () => _settings.SpotAngle, v => _settings.SpotAngle = v);
        Number(table, "Duur van opstaan en gaan zitten (s)", 0, 5, 1, 0.1, () => _settings.TransitionSeconds, v => _settings.TransitionSeconds = v);
        Check(table, "Stippen en meldingen tonen", () => _settings.ShowOverlay, v => _settings.ShowOverlay = v);
        return page;
    }

    private TabPage KeysPage()
    {
        var (page, table) = Page("Toetsen");
        Note(table, "Klik op een toets en druk op de nieuwe toets of combinatie.");
        var buttons = new Dictionary<GameAction, Button>();
        foreach (var action in Enum.GetValues<GameAction>())
        {
            var button = new KeyButton { Text = _settings.Keys[action], AutoSize = true, MinimumSize = new Size(150, 0) };
            button.Picked += chord =>
            {
                _settings.Keys[action] = chord.ToString();
                KeysChanged();
            };
            buttons[action] = button;
            Row(table, ActionNames[action], button);
        }
        var reset = new Button { Text = "Standaardtoetsen herstellen", AutoSize = true };
        reset.Click += (_, _) =>
        {
            foreach (var (action, key) in Settings.DefaultKeys) _settings.Keys[action] = key;
            KeysChanged();
        };
        Row(table, "", reset);

        void KeysChanged()
        {
            foreach (var (action, button) in buttons)
            {
                button.Text = _settings.Keys[action];
                bool twice = _settings.Keys.Count(k => k.Value == _settings.Keys[action]) > 1;
                button.ForeColor = twice ? Color.Firebrick : SystemColors.ControlText;
                _tips.SetToolTip(button, twice ? "Deze toets is twee keer toegewezen" : null);
            }
            _input.Rebuild();
            _save();
        }
        return page;
    }

    private TabPage AircraftPage()
    {
        var page = new TabPage("Toestel") { Padding = new Padding(10) };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        _aircraft.Font = new Font(Font, FontStyle.Bold);

        SetupGrid(_spots);
        _spots.Columns.Add("name", "Clickspot");
        _spots.Columns.Add(_viewColumn);
        _spots.CellValueChanged += (_, e) =>
        {
            if (_loading || e.RowIndex < 0 || _spots.Rows[e.RowIndex].Tag is not Spot spot) return;
            var name = _spots[0, e.RowIndex].Value?.ToString() ?? "";
            var guid = _spots[1, e.RowIndex].Value?.ToString() ?? "";
            var view = _chasePlane.Views.FirstOrDefault(v => v.Guid == guid);
            Edit(() =>
            {
                spot.Name = name;
                if (spot.ViewGuid != guid) (spot.ViewGuid, spot.ViewName) = (guid, view?.Name ?? "");
            });
        };
        _spots.UserDeletingRow += (_, e) => { if (e.Row?.Tag is Spot spot) Edit(() => _profile.Spots.Remove(spot)); };

        SetupGrid(_paths);
        _paths.Columns.Add("path", "Looppad");
        _paths.Columns.Add("points", "Punten");
        _paths.Columns.Add("width", "Breedte (cm)");
        _paths.Columns[0].ReadOnly = _paths.Columns[1].ReadOnly = true;
        _paths.CellValueChanged += (_, e) =>
        {
            if (_loading || e.RowIndex < 0 || _paths.Rows[e.RowIndex].Tag is not WalkPath path) return;
            if (double.TryParse(_paths[2, e.RowIndex].Value?.ToString(), out double cm) && cm is >= 10 and <= 1000)
                Edit(() => path.Radius = cm / 200);
            else BeginInvoke(() => ShowProfile(_profile));
        };
        _paths.UserDeletingRow += (_, e) => { if (e.Row?.Tag is WalkPath path) Edit(() => _profile.Paths.Remove(path)); };

        var refresh = new Button { Text = "Views opnieuw ophalen", AutoSize = true };
        refresh.Click += async (_, _) =>
        {
            try { await _chasePlane.RequestViewsAsync(); }
            catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or InvalidOperationException) { }
        };

        table.Controls.Add(_aircraft);
        table.Controls.Add(_spots);
        table.Controls.Add(_paths);
        table.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = "Clickspots en looppaden leg je vast in de sim, in de bewerkmodus. Verwijder een rij met Delete.",
        });
        table.Controls.Add(refresh);
        table.RowStyles.Add(new(SizeType.AutoSize));
        table.RowStyles.Add(new(SizeType.Percent, 60));
        table.RowStyles.Add(new(SizeType.Percent, 40));
        table.RowStyles.Add(new(SizeType.AutoSize));
        table.RowStyles.Add(new(SizeType.AutoSize));
        page.Controls.Add(table);
        return page;
    }

    /// <summary>The profile belongs to the sim thread.</summary>
    private void Edit(Action change) => _sim.Post(() => { change(); _sim.Session.ProfileEdited(); });

    private static void SetupGrid(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.BackgroundColor = SystemColors.Window;
        grid.RowHeadersWidth = 28;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.DataError += (_, e) => e.ThrowException = false;
        // Save a chosen view at once instead of when the row loses focus.
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
    }

    private static (TabPage, TableLayoutPanel) Page(string title)
    {
        var page = new TabPage(title) { AutoScroll = true, Padding = new Padding(10) };
        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
        table.ColumnStyles.Add(new(SizeType.Absolute, 320));
        table.ColumnStyles.Add(new(SizeType.AutoSize));
        page.Controls.Add(table);
        return (page, table);
    }

    private void Header(TableLayoutPanel table, string text)
    {
        var label = new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 12, 3, 4) };
        table.Controls.Add(label);
        table.SetColumnSpan(label, 2);
    }

    private static void Note(TableLayoutPanel table, string text)
    {
        var label = new Label { Text = text, AutoSize = true, Margin = new Padding(3, 3, 3, 10) };
        table.Controls.Add(label);
        table.SetColumnSpan(label, 2);
    }

    private static Label Row(TableLayoutPanel table, string text, Control control)
    {
        var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        table.Controls.Add(label);
        table.Controls.Add(control);
        return label;
    }

    private void Number(TableLayoutPanel table, string text, double min, double max, int decimals, double step,
        Func<double> get, Action<double> set, string? tip = null)
    {
        var box = new NumericUpDown
        {
            Minimum = (decimal)min, Maximum = (decimal)max, DecimalPlaces = decimals, Increment = (decimal)step, Width = 90,
        };
        box.Value = Math.Clamp((decimal)get(), box.Minimum, box.Maximum);
        box.ValueChanged += (_, _) => { set((double)box.Value); _save(); };
        Tip(Row(table, text, box), box, tip);
    }

    private void Check(TableLayoutPanel table, string text, Func<bool> get, Action<bool> set, string? tip = null)
    {
        var box = new CheckBox { Checked = get(), AutoSize = true };
        box.CheckedChanged += (_, _) => { set(box.Checked); _save(); };
        Tip(Row(table, text, box), box, tip);
    }

    private void Tip(Control label, Control box, string? tip)
    {
        if (tip == null) return;
        _tips.SetToolTip(label, tip);
        _tips.SetToolTip(box, tip);
    }

    /// <summary>Button that takes the next key press as its value. A modifier alone counts when it is released.</summary>
    private sealed class KeyButton : Button
    {
        private const int WmKeyDown = 0x100, WmKeyUp = 0x101, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
        private bool _listening;
        private string _old = "";

        public event Action<Chord>? Picked;

        protected override void OnClick(EventArgs e)
        {
            if (_listening) return;
            (_listening, _old, Text) = (true, Text, "Druk op een toets…");
        }

        protected override void OnLostFocus(EventArgs e)
        {
            if (_listening) (_listening, Text) = (false, _old);
            base.OnLostFocus(e);
        }

        public override bool PreProcessMessage(ref Message m) => !_listening && base.PreProcessMessage(ref m);

        protected override void WndProc(ref Message m)
        {
            if (_listening && m.Msg is WmKeyDown or WmSysKeyDown or WmKeyUp or WmSysKeyUp)
            {
                int key = Chord.Generic((int)m.WParam);
                bool modifier = key is Chord.VkShift or Chord.VkCtrl or Chord.VkAlt;
                bool down = m.Msg is WmKeyDown or WmSysKeyDown;
                if (down != modifier)
                {
                    var held = modifier ? Keys.None : ModifierKeys;
                    _listening = false;
                    Picked?.Invoke(new(key, held.HasFlag(Keys.Control), held.HasFlag(Keys.Alt), held.HasFlag(Keys.Shift)));
                }
                return;
            }
            base.WndProc(ref m);
        }
    }
}
