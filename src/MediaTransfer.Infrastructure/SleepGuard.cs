using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MediaTransfer.Infrastructure;

public sealed class SleepGuard : IDisposable
{
    private SafeFileHandle? handle;
    public SleepGuard(bool enabled)
    {
        if (!enabled || !OperatingSystem.IsWindows()) return;
        var text = Marshal.StringToHGlobalUni("Copying selected iPhone media over USB");
        try
        {
            var context = new ReasonContext { Version = 0, Flags = 1, Reason = text };
            handle = PowerCreateRequest(ref context);
            if (handle.IsInvalid) { handle.Dispose(); handle = null; return; }
            if (!PowerSetRequest(handle, 1)) { handle.Dispose(); handle = null; }
        }
        finally { Marshal.FreeHGlobal(text); }
    }
    public void Dispose()
    {
        if (handle == null) return;
        PowerClearRequest(handle, 1); handle.Dispose(); handle = null;
    }
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct ReasonContext
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public IntPtr Reason;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerSetRequest(SafeFileHandle request, int type);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerClearRequest(SafeFileHandle request, int type);
}
