// ShackLinkUsrp - USRP B2xx streaming server. Copyright (C) 2026 Sorin Marghitoiu.
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ShackLinkUsrp.Radio;

/// <summary>
/// UHD's USB transport for a B2xx, as this sidecar opens it (ShackLink docs/tv_support.md section 29.10). UHD's default of 16
/// send frames ran the B210's transmitter short about once in three to five seconds at 16 MS/s on the owner's PC (2026-12-01,
/// 30 s key-ups of a television channel, the board behind two cascaded hubs: 9 and 6 <c>tx_underflow</c>s), with the
/// samples waiting in this sidecar's queue; with 64, 1 in 30 s twice and 2 in 90 s, the first at the key-up. So 64 is
/// asked for unless the device arguments name a count of their own (<c>--args num_send_frames=...</c>). Receiving is
/// untouched: that is <c>num_recv_frames</c>.
/// </summary>
internal static class UhdTransportArgs
{
    public const int SendFrames = 64;

    /// <summary><paramref name="args"/> with <c>num_send_frames=</c><see cref="SendFrames"/> added, unless a count is stated.</summary>
    public static string With(string args)
    {
        string a = args ?? "";
        foreach (var pair in a.Split(','))
        {
            int eq = pair.IndexOf('=');
            string key = (eq >= 0 ? pair.Substring(0, eq) : pair).Trim();
            if (string.Equals(key, "num_send_frames", StringComparison.OrdinalIgnoreCase)) return a;
        }
        return a.Length == 0 ? $"num_send_frames={SendFrames}" : $"{a},num_send_frames={SendFrames}";
    }
}
