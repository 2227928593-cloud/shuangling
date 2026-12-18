using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

// The only elevated component. No desktop switching, clipboard access, or model client.
internal static class M3StationHost
{
    [StructLayout(LayoutKind.Sequential)]
    struct Attributes { public int length; public IntPtr descriptor; public int inherit; }

    [DllImport("advapi32.dll", CharSet=CharSet.Unicode)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint version, out IntPtr sd, IntPtr length);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateWindowStation(string name, uint flags, uint access, ref Attributes security);
    [DllImport("user32.dll")]
    static extern bool CloseWindowStation(IntPtr station);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);

    static int Main(string[] args)
    {
        Guid batch;
        if (args.Length != 1 || !Guid.TryParseExact(args[0], "N", out batch)) return 2;
        string prefix = "M3_" + batch.ToString("N");
        var security = new Attributes { length=Marshal.SizeOf(typeof(Attributes)) };
        string sid = WindowsIdentity.GetCurrent().User.Value;
        string acl = "D:P(A;;GA;;;" + sid + ")S:(ML;;NW;;;ME)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(acl, 1, out security.descriptor, IntPtr.Zero)) return 3;
        // One station per case. Two slots for local checks, three mock, one preflight, three live.
        var handles = new IntPtr[9];
        try
        {
            using (var ready = EventWaitHandle.OpenExisting(prefix + "_ready"))
            using (var stop = EventWaitHandle.OpenExisting(prefix + "_stop"))
            {
                for (int i = 0; i < handles.Length; i++)
                {
                    handles[i] = CreateWindowStation(prefix + "_" + i, 1, 2, ref security);
                    if (handles[i] == IntPtr.Zero) return 1000 + Marshal.GetLastWin32Error();
                }
                ready.Set();
                stop.WaitOne(TimeSpan.FromMinutes(20));
            }
            return 0;
        }
        finally
        {
            foreach (var h in handles) if (h != IntPtr.Zero) CloseWindowStation(h);
            LocalFree(security.descriptor);
        }
    }
}
