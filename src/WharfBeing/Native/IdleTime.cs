namespace WharfBeing.Native;

/// <summary>Win32 idle time (time since the last keyboard/mouse input).</summary>
internal static class IdleTime
{
    /// <summary>Seconds since the last user input in this session.</summary>
    internal static double GetSeconds()
    {
        var info = new Win32.LastInputInfo { CbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.LastInputInfo>() };
        if (!Win32.GetLastInputInfo(ref info))
        {
            return 0;
        }

        // dwTime is a 32-bit tick count; unsigned subtraction handles the wrap.
        uint now = unchecked((uint)Environment.TickCount);
        uint idleMs = unchecked(now - info.DwTime);
        return idleMs / 1000d;
    }
}
