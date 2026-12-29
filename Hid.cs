using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public enum Link { Absent, Offline, Online, Unsupported }

public struct Reading
{
    public Link Link;
    public int Percent;      // 1..100 when Online, otherwise -1
    public bool Charging, Full;
    public string Raw;       // first bytes of the reply, for diagnostics

    public static Reading Of(Link link, int pct, byte[] raw)
    {
        Reading r = new Reading();
        r.Link = link;
        r.Percent = link == Link.Online ? pct : -1;
        r.Raw = raw == null ? "" : BitConverter.ToString(raw, 0, Math.Min(8, raw.Length));
        return r;
    }
}

// Minimal HID access: find an interface by VID/PID and usage, then talk to it.
static class Hid
{
    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct Caps
    {
        public ushort Usage, UsagePage, InputLen, OutputLen, FeatureLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int n);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr h, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref InterfaceData o);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref InterfaceData d, IntPtr b, int n, out int r, IntPtr x);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string p, uint access, int share, IntPtr sec, int disp, uint flags, IntPtr t);

    // Path of the first present interface that matches, or null.
    public static string Find(string vidPid, ushort usagePage, ushort usage)
    {
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
        if (set == new IntPtr(-1)) return null;
        try
        {
            for (int i = 0; ; i++)
            {
                InterfaceData d = new InterfaceData();
                d.Size = Marshal.SizeOf(typeof(InterfaceData));
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) return null;
                string path = GetPath(set, ref d);
                if (path == null || path.IndexOf(vidPid, StringComparison.OrdinalIgnoreCase) < 0) continue;
                Caps c;
                using (SafeFileHandle h = Open(path, 0, 0))
                    if (GetCaps(h, out c) && c.UsagePage == usagePage && c.Usage == usage) return path;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static string GetPath(IntPtr set, ref InterfaceData d)
    {
        int n;
        SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out n, IntPtr.Zero);
        if (n <= 0) return null;
        IntPtr b = Marshal.AllocHGlobal(n);
        try
        {
            Marshal.WriteInt32(b, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, b, n, out n, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(new IntPtr(b.ToInt64() + 4));
        }
        finally { Marshal.FreeHGlobal(b); }
    }

    static bool GetCaps(SafeFileHandle h, out Caps c)
    {
        c = new Caps();
        IntPtr pp;
        if (h.IsInvalid || !HidD_GetPreparsedData(h, out pp)) return false;
        HidP_GetCaps(pp, out c);
        HidD_FreePreparsedData(pp);
        return true;
    }

    static SafeFileHandle Open(string path, uint access, uint flags)
    {
        return CreateFileW(path, access, 3, IntPtr.Zero, 3, flags, IntPtr.Zero);
    }

    public static byte[] GetFeature(string path, byte reportId)
    {
        using (SafeFileHandle h = Open(path, 0, 0))
        {
            Caps c;
            if (!GetCaps(h, out c) || c.FeatureLen < 2) return null;
            byte[] f = new byte[c.FeatureLen];
            f[0] = reportId;
            return HidD_GetFeature(h, f, f.Length) ? f : null;
        }
    }

    // Sends a feature request and reads the reply the device prepares for it.
    public static byte[] FeatureQuery(string path, byte[] head, int delayMs)
    {
        using (SafeFileHandle h = Open(path, 0xC0000000, 0))
        {
            Caps c;
            if (!GetCaps(h, out c) || c.FeatureLen < head.Length) return null;
            byte[] f = new byte[c.FeatureLen];
            Array.Copy(head, f, head.Length);
            if (!HidD_SetFeature(h, f, f.Length)) return null;
            Thread.Sleep(delayMs);
            f = new byte[c.FeatureLen];
            f[0] = head[0];
            return HidD_GetFeature(h, f, f.Length) ? f : null;
        }
    }

    // Sends an output report and returns the first input report starting with the same two bytes.
    public static byte[] Query(string path, byte[] head, int timeoutMs)
    {
        using (SafeFileHandle h = Open(path, 0xC0000000, 0x40000000)) // read/write, overlapped
        {
            Caps c;
            if (!GetCaps(h, out c) || c.OutputLen < head.Length || c.InputLen < 4) return null;
            byte[] q = new byte[c.OutputLen];
            Array.Copy(head, q, head.Length);
            try
            {
                using (FileStream fs = new FileStream(h, FileAccess.ReadWrite, 1, true))
                {
                    int end = Environment.TickCount + timeoutMs;
                    byte[] r = new byte[c.InputLen];
                    IAsyncResult read = fs.BeginRead(r, 0, r.Length, null, null);
                    IAsyncResult write = fs.BeginWrite(q, 0, q.Length, null, null);
                    bool sent = write.AsyncWaitHandle.WaitOne(timeoutMs);
                    if (sent) fs.EndWrite(write);
                    while (sent && read.AsyncWaitHandle.WaitOne(Math.Max(0, end - Environment.TickCount)))
                    {
                        fs.EndRead(read);
                        if (r[0] == head[0] && r[1] == head[1]) return r;
                        r = new byte[c.InputLen];
                        read = fs.BeginRead(r, 0, r.Length, null, null);
                    }
                    return null; // closing the handle cancels the pending read
                }
            }
            catch (IOException) { return null; }
        }
    }
}

// Device protocols. Both only ask for status; no setting is ever changed.
public static class Devices
{
    // AJAZZ AJ179 Pro receiver: feature report 5, [3] = percent, [4] = 1 when linked.
    public static Reading Mouse()
    {
        string path = Hid.Find("vid_3151&pid_402d", 0xFFFF, 2);
        byte[] f = path == null ? null : Hid.GetFeature(path, 5);
        if (f == null || f.Length < 5) return Reading.Of(Link.Absent, -1, f);
        bool ok = f[0] == 5 && f[4] == 1 && f[3] >= 1 && f[3] <= 100;
        return Reading.Of(ok ? Link.Online : Link.Offline, f[3], f);
    }

    // MCHOSE V9 PRO receiver: status request 55 65 01, reply 55 65 <percent> <state>,
    // state: 2 = discharging, 3 = charging, 4 = full, 26 = asleep.
    // Receivers with firmware older than 0008 never reply (the vendor's app has the same rule).
    public static Reading Headset()
    {
        string path = Hid.Find("vid_291d&pid_385d", 0xFF90, 1);
        if (path == null) return Reading.Of(Link.Absent, -1, null);
        byte[] r = Hid.Query(path, new byte[] { 0x55, 0x65, 0x01 }, 1000);
        if (r == null)
        {
            int fw = ReceiverFirmware();
            return Reading.Of(fw >= 0 && fw < 8 ? Link.Unsupported : Link.Offline, -1, null);
        }
        bool ok = r[3] != 26 && r[2] >= 1 && r[2] <= 100;
        Reading x = Reading.Of(ok ? Link.Online : Link.Offline, ok ? r[2] : -1, r);
        x.Charging = ok && r[3] == 3;
        x.Full = ok && r[3] == 4;
        return x;
    }

    // Version request AA 01 01, reply AA 01 <four digits>. Returns -1 when unknown.
    static int ReceiverFirmware()
    {
        string path = Hid.Find("vid_291d&pid_385d", 0xFF22, 1);
        byte[] f = path == null ? null : Hid.FeatureQuery(path, new byte[] { 0xAA, 0x01, 0x01 }, 600);
        if (f == null || f[1] != 1) return -1;
        int v = 0;
        for (int i = 2; i < 6; i++) { if (f[i] > 9) return -1; v = v * 10 + f[i]; }
        return v;
    }
}
