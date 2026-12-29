using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A small per-pixel-alpha child window of the taskbar, placed left of the tray.
// Being a child, it hides with the taskbar (e.g. under full-screen games).
class Widget : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] struct TRACK { public int Size, Flags; public IntPtr Hwnd; public int Time; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, int f);
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACK t);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pos, ref Size size, IntPtr src, ref Point sp, int key, ref BLEND b, int flags);

    static readonly int Pid = System.Diagnostics.Process.GetCurrentProcess().Id;
    public event Action LeftClick, RightClick;
    int pct = -1; Color digits = Color.Gray; bool light, hover, dirty;
    Rectangle at = Rectangle.Empty;

    public bool Attached { get { return Handle != IntPtr.Zero; } }
    public void SetState(int p, Color d, bool l) { pct = p; digits = d; light = l; dirty = true; }

    // Creates the window if needed and keeps it next to the tray, `offset` px to the left of it.
    // Returns the width taken. Cheap: called every second.
    public int Sync(int offset)
    {
        IntPtr bar = FindWindowW("Shell_TrayWnd", null);
        IntPtr tray = bar == IntPtr.Zero ? IntPtr.Zero : FindWindowExW(bar, IntPtr.Zero, "TrayNotifyWnd", null);
        RECT b, t;
        if (tray == IntPtr.Zero || !GetWindowRect(bar, out b) || !GetWindowRect(tray, out t)) return 0;
        int barH = b.B - b.T, h = Math.Min(barH, 44), w = Art.WidgetWidth(h, pct);
        if (barH <= 0 || t.L - offset - w < b.L) return 0;
        Rectangle want = new Rectangle(t.L - b.L - offset - w, (barH - h) / 2, w, h);

        if (!Attached)
        {
            CreateParams cp = new CreateParams();
            cp.Parent = bar;
            cp.Style = 0x50000000;      // WS_CHILD | WS_VISIBLE
            cp.ExStyle = 0x08080000;    // WS_EX_LAYERED | WS_EX_NOACTIVATE
            cp.X = want.X; cp.Y = want.Y; cp.Width = want.Width; cp.Height = want.Height;
            try { CreateHandle(cp); } catch (System.ComponentModel.Win32Exception) { return 0; }
            at = Rectangle.Empty;
        }
        bool moved = want != at;
        if (moved || Covered())
            SetWindowPos(Handle, IntPtr.Zero, want.X, want.Y, want.Width, want.Height, 0x0210); // NOACTIVATE | NOOWNERZORDER
        at = want;
        if (moved || dirty) Paint();
        return Attached ? w : 0;
    }

    // True when a sibling that is not one of our widgets sits above this one.
    bool Covered()
    {
        for (IntPtr h = GetWindow(Handle, 3); h != IntPtr.Zero; h = GetWindow(h, 3)) // 3 = GW_HWNDPREV
        {
            int pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid != Pid) return true;
        }
        return false;
    }

    void Paint()
    {
        if (!Attached || at.IsEmpty) return;
        dirty = false;
        using (Bitmap bmp = Art.TaskbarWidget(at.Size, pct, digits, light, hover))
        {
            IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen);
            IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, hb);
            Size s = at.Size; Point p = Point.Empty;
            BLEND bl = new BLEND(); bl.Alpha = 255; bl.Format = 1;
            bool ok = UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref s, dc, ref p, 0, ref bl, 2);
            SelectObject(dc, old); DeleteObject(hb); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen);
            if (!ok) DestroyHandle(); // the caller falls back to the tray icon
        }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case 0x0021: m.Result = (IntPtr)3; return; // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            case 0x0200: // WM_MOUSEMOVE
                if (!hover)
                {
                    hover = true;
                    TRACK t = new TRACK(); t.Size = Marshal.SizeOf(typeof(TRACK)); t.Flags = 2; t.Hwnd = Handle;
                    TrackMouseEvent(ref t);
                    Paint();
                }
                break;
            case 0x02A3: hover = false; Paint(); break; // WM_MOUSELEAVE
            case 0x0202: if (LeftClick != null) LeftClick(); return;
            case 0x0205: if (RightClick != null) RightClick(); return;
        }
        base.WndProc(ref m);
    }
}
