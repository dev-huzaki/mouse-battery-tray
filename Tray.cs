using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Заряд мыши и наушников")]
[assembly: AssemblyProduct("MouseBatteryTray")]
[assembly: AssemblyVersion("1.1.0.0")]

// A tray icon that owns its GDI handle.
class Glyph
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    public readonly NotifyIcon Icon = new NotifyIcon();
    IntPtr handle = IntPtr.Zero;

    public void Set(Bitmap bmp, string tip)
    {
        IntPtr h = bmp.GetHicon();
        bmp.Dispose();
        Icon.Icon = System.Drawing.Icon.FromHandle(h);
        if (handle != IntPtr.Zero) DestroyIcon(handle);
        handle = h;
        Icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
    }
}

class Flyout : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    readonly float k;
    readonly string name; readonly bool headset;
    int pct; string status = ""; bool light;
    public DateTime ClosedAt = DateTime.MinValue;

    public Flyout(string name, bool headset)
    {
        this.name = name;
        this.headset = headset;
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size((int)(300 * k), (int)(136 * k));
    }

    // Tool window: keeps the card out of Alt+Tab.
    protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80; return p; } }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle, 33, ref round, 4);
    }

    public void SetState(int p, string s, bool l) { pct = p; status = s; light = l; Invalidate(); }

    public void Open()
    {
        Screen sc = Screen.FromPoint(Cursor.Position);
        Rectangle a = sc.WorkingArea;
        int m = (int)(12 * k);
        bool top = a.Top > sc.Bounds.Top;
        int x = Math.Max(a.Left + m, Math.Min(Cursor.Position.X - Width / 2, a.Right - Width - m));
        Location = new Point(x, top ? a.Top + m : a.Bottom - Height - m);
        Show();
        Activate();
    }

    public void CloseCard() { if (Visible) { ClosedAt = DateTime.UtcNow; Hide(); } }
    protected override void OnPaint(PaintEventArgs e) { Art.Card(e.Graphics, k, name, headset, pct, status, light); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); CloseCard(); }
    protected override void OnClick(EventArgs e) { CloseCard(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) CloseCard(); }
}

// One battery-powered device: its reader, taskbar widget, card and colour setting.
class Device
{
    readonly string name, colorKey, offline;
    readonly Func<Reading> read;
    readonly bool optional;  // hidden while its receiver is not plugged in
    readonly Glyph tray = new Glyph(); // fallback while the taskbar widget cannot be attached
    readonly Widget widget = new Widget();
    readonly Flyout card;
    string color;            // "level", "theme" or "#RRGGBB"
    Reading state = Reading.Of(Link.Absent, -1, null);
    int last = -1, reading = 0;
    public bool Enabled = true;
    public event Action RightClick;

    public Device(string name, bool headset, string offline, string colorKey, string defaultColor, Func<Reading> read)
    {
        this.name = name;
        this.offline = offline;
        this.colorKey = colorKey;
        this.read = read;
        optional = headset;
        color = Registry.GetValue(Tray.SettingsKey, colorKey, null) as string ?? defaultColor;
        card = new Flyout(name, headset);
        IntPtr created = card.Handle; // needed for BeginInvoke before the card is first shown
        widget.LeftClick += Toggle;
        widget.RightClick += delegate { if (RightClick != null) RightClick(); };
        tray.Icon.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Toggle(); };
    }

    public ContextMenuStrip Menu { set { tray.Icon.ContextMenuStrip = value; } }
    public Reading State { get { return state; } }
    bool Shown { get { return Enabled && !(optional && (state.Link == Link.Absent || state.Link == Link.Unsupported)); } }

    public string Color
    {
        get { return color; }
        set { color = value; Registry.SetValue(Tray.SettingsKey, colorKey, value); Show(state); }
    }

    // Places the widget `offset` px left of the tray and returns the width it takes.
    public int Place(int offset)
    {
        if (!Shown)
        {
            if (widget.Attached) widget.DestroyHandle();
            if (tray.Icon.Visible) tray.Icon.Visible = false;
            return 0;
        }
        int w = widget.Sync(offset);
        if (tray.Icon.Visible == widget.Attached) tray.Icon.Visible = !widget.Attached;
        return w;
    }

    public void Open() { card.Open(); }

    void Toggle()
    {
        if (card.Visible) { card.CloseCard(); return; }
        // The click that lands on a tray icon has already closed an open card.
        if ((DateTime.UtcNow - card.ClosedAt).TotalMilliseconds < 300) return;
        Refresh();
        card.Open();
    }

    // Reads the device off the UI thread, so a slow USB reply can never stall the taskbar.
    public void Refresh()
    {
        if (Interlocked.Exchange(ref reading, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            Reading r = Reading.Of(Link.Absent, -1, null);
            try { r = read(); }
            catch (Exception) { } // e.g. the receiver was unplugged mid-read
            finally { reading = 0; }
            try { card.BeginInvoke((Action)delegate { Show(r); Tray.Place(); }); }
            catch (InvalidOperationException) { } // the app is exiting
        });
    }

    public void Show(Reading r)
    {
        state = r;
        int pct = r.Percent;
        string text;
        if (pct > 0)
        {
            last = pct;
            text = (r.Charging ? "Заряжается" : r.Full ? "Заряжено" : "На связи") + " · " + DateTime.Now.ToString("H:mm");
        }
        else
        {
            text = r.Link == Link.Absent ? "Приёмник не найден" : offline;
            if (last > 0) text += " · было " + last + "%";
        }
        object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        bool light = v is int && (int)v == 1;
        Color digits = Digits(pct, light);
        tray.Set(Art.TrayIcon(SystemInformation.SmallIconSize, pct, digits), name + ": " + (pct > 0 ? pct + "%" : text));
        widget.SetState(pct, digits, light);
        card.SetState(pct, text, light);
    }

    public Color Digits(int pct, bool light)
    {
        if (pct <= 0 || color == "level") return Art.Level(pct);
        if (color != "theme")
            try { return ColorTranslator.FromHtml(color); }
            catch (Exception) { } // hand-edited registry value: use the theme colour
        return light ? System.Drawing.Color.FromArgb(28, 28, 28) : System.Drawing.Color.White;
    }

    public void Close() { widget.DestroyHandle(); tray.Icon.Dispose(); }
}

static class Tray
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppName = "MouseBatteryTray";
    public const string SettingsKey = @"HKEY_CURRENT_USER\Software\MouseBatteryTray";
    static readonly string[,] Presets = {
        { "Белый", "#FFFFFF" }, { "Зелёный", "#3ECF82" }, { "Голубой", "#4CC2FF" }, { "Синий", "#5B8CFF" },
        { "Фиолетовый", "#B388FF" }, { "Розовый", "#FF7EB6" }, { "Жёлтый", "#FFD54A" }, { "Оранжевый", "#FF9F43" } };

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    static Device mouse, headset;

    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (Mutex m = new Mutex(true, "Local\\" + AppName, out first))
        {
            if (!first) return;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            mouse = new Device("AJAZZ AJ179 Pro", false, "Мышь не на связи", "DigitColor", "level", Devices.Mouse);
            headset = new Device("MCHOSE V9 PRO", true, "Выключены", "HeadsetColor", "#4CC2FF", Devices.Headset);
            object show = Registry.GetValue(SettingsKey, "ShowHeadset", 1);
            headset.Enabled = !(show is int) || (int)show != 0;

            ToolStripMenuItem auto = new ToolStripMenuItem("Запускать вместе с Windows");
            auto.Checked = AutoStart();
            auto.Click += delegate { SetAutoStart(!auto.Checked); auto.Checked = AutoStart(); };
            ToolStripMenuItem shown = new ToolStripMenuItem("Показывать наушники");
            shown.Checked = headset.Enabled;
            shown.Click += delegate
            {
                shown.Checked = headset.Enabled = !headset.Enabled;
                Registry.SetValue(SettingsKey, "ShowHeadset", headset.Enabled ? 1 : 0);
                Place();
                if (headset.Enabled) headset.Refresh();
            };
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Обновить", null, delegate { mouse.Refresh(); if (headset.Enabled) headset.Refresh(); });
            menu.Items.Add(ColorMenu("Цвет цифр: мышь", mouse));
            menu.Items.Add(ColorMenu("Цвет цифр: наушники", headset));
            menu.Items.Add(shown);
            menu.Items.Add(auto);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { Application.Exit(); });
            menu.Opening += delegate
            {
                bool old = headset.State.Link == Link.Unsupported;
                shown.Enabled = !old;
                shown.Text = old ? "Наушники: прошивка приёмника не отдаёт заряд" : "Показывать наушники";
            };
            foreach (Device d in new Device[] { mouse, headset })
            {
                d.Menu = menu;
                d.RightClick += delegate { menu.Show(Cursor.Position); SetForegroundWindow(menu.Handle); };
            }

            mouse.Show(Devices.Mouse());
            if (headset.Enabled) headset.Refresh();
            Place();
            int minute = 0;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 60000;
            t.Tick += delegate
            {
                minute++;
                mouse.Refresh();
                // A linked headset lasts for days, and old firmware changes only after an update.
                Link link = headset.State.Link;
                int every = link == Link.Online ? 3 : link == Link.Unsupported ? 10 : 1;
                if (headset.Enabled && minute % every == 0) headset.Refresh();
            };
            t.Start();
            // Follows the tray as it grows or shrinks, and re-attaches after an Explorer restart.
            System.Windows.Forms.Timer place = new System.Windows.Forms.Timer();
            place.Interval = 1000;
            place.Tick += delegate { Place(); };
            place.Start();
            if (Array.IndexOf(args, "--show") >= 0) mouse.Open();
            Application.Run();
            mouse.Close();
            headset.Close();
        }
    }

    public static void Place() { headset.Place(mouse.Place(0)); }

    static ToolStripMenuItem ColorMenu(string title, Device device)
    {
        ToolStripMenuItem root = new ToolStripMenuItem(title);
        AddColor(root, device, "По уровню заряда", "level");
        AddColor(root, device, "Как тема Windows", "theme");
        root.DropDownItems.Add(new ToolStripSeparator());
        for (int i = 0; i < Presets.GetLength(0); i++)
            AddColor(root, device, Presets[i, 0], Presets[i, 1]).Image = Art.Swatch(ColorTranslator.FromHtml(Presets[i, 1]));
        root.DropDownItems.Add(new ToolStripSeparator());
        ToolStripMenuItem custom = new ToolStripMenuItem("Другой цвет…");
        custom.Click += delegate { PickColor(device); };
        root.DropDownItems.Add(custom);
        root.DropDownOpening += delegate
        {
            bool known = false;
            foreach (ToolStripItem i in root.DropDownItems)
            {
                ToolStripMenuItem mi = i as ToolStripMenuItem;
                if (mi == null || mi.Tag == null) continue;
                mi.Checked = (string)mi.Tag == device.Color;
                known |= mi.Checked;
            }
            custom.Checked = !known;
        };
        return root;
    }

    static ToolStripMenuItem AddColor(ToolStripMenuItem root, Device device, string name, string value)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(name);
        i.Tag = value;
        i.Click += delegate { device.Color = value; Place(); };
        root.DropDownItems.Add(i);
        return i;
    }

    static void PickColor(Device device)
    {
        using (ColorDialog d = new ColorDialog())
        {
            d.FullOpen = true;
            d.Color = device.Digits(100, false);
            if (d.ShowDialog() != DialogResult.OK) return;
            device.Color = "#" + d.Color.R.ToString("X2") + d.Color.G.ToString("X2") + d.Color.B.ToString("X2");
            Place();
        }
    }

    static bool AutoStart()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(AppName) != null;
    }

    static void SetAutoStart(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
            else k.DeleteValue(AppName, false);
        }
    }
}
