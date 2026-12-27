using System.Runtime.InteropServices;

namespace ReVerse.Bots;

internal static class FineTimer
{
    private static int started;

    public static void Start()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref started, 1) != 0) return;
        _ = timeBeginPeriod(1);
        var state = new Throttling { Version = 1, ControlMask = 4, StateMask = 0 };
        _ = SetProcessInformation(GetCurrentProcess(), 4, ref state, Marshal.SizeOf<Throttling>());
    }

    private struct Throttling { public uint Version, ControlMask, StateMask; }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern int SetProcessInformation(nint process, int kind, ref Throttling state, int size);
}
