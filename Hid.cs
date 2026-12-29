using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Read-only access to the AJAZZ 2.4G 8K receiver (VID 3151, PID 402D).
// Only HidD_GetFeature is used: nothing is ever written to the mouse.
public static class Receiver
{
    const string DeviceId = "vid_3151&pid_402d";
    const byte ReportId = 5;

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
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr h, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref InterfaceData o);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref InterfaceData d, IntPtr b, int n, out int r, IntPtr x);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string p, uint access, int share, IntPtr sec, int disp, int flags, IntPtr t);

    // Returns the raw status report, or null when the receiver is absent.
    public static byte[] ReadFrame()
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
                if (path == null || path.IndexOf(DeviceId, StringComparison.OrdinalIgnoreCase) < 0) continue;
                byte[] frame = TryRead(path);
                if (frame != null) return frame;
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

    static byte[] TryRead(string path)
    {
        using (SafeFileHandle h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            IntPtr pp; Caps c;
            if (h.IsInvalid || !HidD_GetPreparsedData(h, out pp)) return null;
            HidP_GetCaps(pp, out c);
            HidD_FreePreparsedData(pp);
            if (c.UsagePage != 0xFFFF || c.Usage != 2 || c.FeatureLen < 8) return null;
            byte[] f = new byte[c.FeatureLen];
            f[0] = ReportId;
            return HidD_GetFeature(h, f, f.Length) ? f : null;
        }
    }

    // Battery percent, or -1 when the mouse is asleep/off or the frame is not a status frame.
    public static int Battery(byte[] f)
    {
        if (f == null || f[0] != ReportId || f[4] != 1 || f[3] < 1 || f[3] > 100) return -1;
        return f[3];
    }
}
