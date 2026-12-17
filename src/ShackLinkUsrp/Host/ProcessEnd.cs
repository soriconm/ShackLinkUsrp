// ShackLinkUsrp - USRP B2xx streaming server. Copyright (C) 2026 Sorin Marghitoiu.
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShackLinkUsrp.Host;

/// <summary>
/// Ends this process at once, without unloading its native libraries. A normal exit runs UHD's and libusb's static
/// destructors, and those free a radio that was left open on purpose because it's gone (UhdBackend.CloseRadio).
/// </summary>
internal static class ProcessEnd
{
    /// <summary>The exit code of a sidecar whose radio vanished. 0 is a normal stop, 2 a bad command line, 3 a port that
    /// cannot be listened on.</summary>
    public const int RadioGone = 4;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    /// <summary>Nothing after this call runs: write and close the log first.</summary>
    public static void Now(int exitCode)
    {
        if (OperatingSystem.IsWindows()) TerminateProcess(GetCurrentProcess(), (uint)exitCode);
        Process.GetCurrentProcess().Kill();
    }
}
