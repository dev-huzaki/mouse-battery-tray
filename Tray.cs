using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Заряд мыши AJ179 Pro")]
[assembly: AssemblyProduct("MouseBatteryTray")]
[assembly: AssemblyVersion("4.0.0.0")]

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
    int pct; string status = ""; bool light;
    public DateTime ClosedAt = DateTime.MinValue;

    public Flyout()
    {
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
    protected override void OnPaint(PaintEventArgs e) { Art.Card(e.Graphics, k, pct, status, light); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); CloseCard(); }
    protected override void OnClick(EventArgs e) { CloseCard(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) CloseCard(); }
}

static class Tray
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppName = "MouseBatteryTray";
    const string SettingsKey = @"HKEY_CURRENT_USER\Software\MouseBatteryTray";

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    static Glyph tray;       // fallback while the taskbar widget cannot be attached
    static Widget widget;
    static ContextMenuStrip menu;
    static int reading = 0;
    static byte[] lastFrame;

    // Digit colour: "level" (by charge), "theme" (white/black) or "#RRGGBB".
    static string digitColor = "level";
    static readonly string[,] Presets = {
        { "Белый", "#FFFFFF" }, { "Зелёный", "#3ECF82" }, { "Голубой", "#4CC2FF" }, { "Синий", "#5B8CFF" },
        { "Фиолетовый", "#B388FF" }, { "Розовый", "#FF7EB6" }, { "Жёлтый", "#FFD54A" }, { "Оранжевый", "#FF9F43" } };
    static Flyout card;
    static int last = -1;

    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (Mutex m = new Mutex(true, "Local\\" + AppName, out first))
        {
            if (!first) return;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            tray = new Glyph();
            card = new Flyout();

            IntPtr created = card.Handle; // needed for BeginInvoke before the card is first shown
            widget = new Widget();

            ToolStripMenuItem auto = new ToolStripMenuItem("Запускать вместе с Windows");
            auto.Checked = AutoStart();
            auto.Click += delegate { SetAutoStart(!auto.Checked); auto.Checked = AutoStart(); };
            digitColor = Registry.GetValue(SettingsKey, "DigitColor", null) as string ?? "level";
            menu = new ContextMenuStrip();
            menu.Items.Add("Обновить", null, delegate { Refresh(); });
            menu.Items.Add(ColorMenu());
            menu.Items.Add(auto);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { Application.Exit(); });

            tray.Icon.ContextMenuStrip = menu;
            tray.Icon.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Toggle(); };
            widget.LeftClick += Toggle;
            widget.RightClick += delegate { menu.Show(Cursor.Position); SetForegroundWindow(menu.Handle); };

            Apply(Receiver.ReadFrame());
            Place();
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 60000;
            t.Tick += delegate { Refresh(); };
            t.Start();
            // Follows the tray as it grows or shrinks, and re-attaches after an Explorer restart.
            System.Windows.Forms.Timer place = new System.Windows.Forms.Timer();
            place.Interval = 1000;
            place.Tick += delegate { Place(); };
            place.Start();
            if (Array.IndexOf(args, "--show") >= 0) card.Open();
            Application.Run();
            widget.DestroyHandle();
            tray.Icon.Dispose();
        }
    }

    static void Toggle()
    {
        if (card.Visible) { card.CloseCard(); return; }
        // The click that lands on the icon has already closed an open card.
        if ((DateTime.UtcNow - card.ClosedAt).TotalMilliseconds < 300) return;
        Refresh();
        card.Open();
    }

    static ToolStripMenuItem ColorMenu()
    {
        ToolStripMenuItem root = new ToolStripMenuItem("Цвет цифр");
        AddColor(root, "По уровню заряда", "level");
        AddColor(root, "Как тема Windows", "theme");
        root.DropDownItems.Add(new ToolStripSeparator());
        for (int i = 0; i < Presets.GetLength(0); i++)
            AddColor(root, Presets[i, 0], Presets[i, 1]).Image = Art.Swatch(ColorTranslator.FromHtml(Presets[i, 1]));
        root.DropDownItems.Add(new ToolStripSeparator());
        ToolStripMenuItem custom = new ToolStripMenuItem("Другой цвет…");
        custom.Click += delegate { PickColor(); };
        root.DropDownItems.Add(custom);
        root.DropDownOpening += delegate
        {
            bool known = false;
            foreach (ToolStripItem i in root.DropDownItems)
            {
                ToolStripMenuItem mi = i as ToolStripMenuItem;
                if (mi == null || mi.Tag == null) continue;
                mi.Checked = (string)mi.Tag == digitColor;
                known |= mi.Checked;
            }
            custom.Checked = !known;
        };
        return root;
    }

    static ToolStripMenuItem AddColor(ToolStripMenuItem root, string name, string value)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(name);
        i.Tag = value;
        i.Click += delegate { SetColor(value); };
        root.DropDownItems.Add(i);
        return i;
    }

    static void PickColor()
    {
        using (ColorDialog d = new ColorDialog())
        {
            d.FullOpen = true;
            d.Color = DigitColor(100, false);
            if (d.ShowDialog() == DialogResult.OK)
                SetColor("#" + d.Color.R.ToString("X2") + d.Color.G.ToString("X2") + d.Color.B.ToString("X2"));
        }
    }

    static void SetColor(string value)
    {
        digitColor = value;
        Registry.SetValue(SettingsKey, "DigitColor", value);
        Apply(lastFrame);
    }

    static Color DigitColor(int pct, bool light)
    {
        if (pct <= 0 || digitColor == "level") return Art.Level(pct);
        if (digitColor != "theme")
            try { return ColorTranslator.FromHtml(digitColor); }
            catch (Exception) { } // hand-edited registry value: use the theme colour
        return light ? Color.FromArgb(28, 28, 28) : Color.White;
    }

    static void Place()
    {
        widget.Sync();
        if (tray.Icon.Visible == widget.Attached) tray.Icon.Visible = !widget.Attached;
    }

    // Reads the receiver off the UI thread, so a slow USB reply can never stall the taskbar.
    static void Refresh()
    {
        if (Interlocked.Exchange(ref reading, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            byte[] frame = Receiver.ReadFrame();
            reading = 0;
            try { card.BeginInvoke((Action)delegate { Apply(frame); }); }
            catch (InvalidOperationException) { } // the app is exiting
        });
    }

    static void Apply(byte[] frame)
    {
        lastFrame = frame;
        int pct = Receiver.Battery(frame);
        string state;
        if (pct > 0) { last = pct; state = "На связи · " + DateTime.Now.ToString("H:mm"); }
        else
        {
            state = frame == null ? "Приёмник не найден" : "Мышь не на связи";
            if (last > 0) state += " · было " + last + "%";
        }
        object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        bool light = v is int && (int)v == 1;
        string tip = "AJAZZ AJ179 Pro: " + (pct > 0 ? pct + "%" : state);
        Color digits = DigitColor(pct, light);
        tray.Set(Art.TrayIcon(SystemInformation.SmallIconSize, pct, digits), tip);
        widget.SetState(pct, digits, light);
        card.SetState(pct, state, light);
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
