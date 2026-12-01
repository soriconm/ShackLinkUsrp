// ShackLinkUsrp - USRP B2xx streaming server. Copyright (C) 2026 Sorin Marghitoiu.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// ShackLink docs/tv_support.md section 29.10 (X10): caps.tx.iq_rates_hz, the TX rates a client's OWN samples may run at,
// beside rates_hz, which every generated source is still planned from. Raising TxRatePlan.MaxTxRateHz for everything was
// tried on 2026-12-01 and turned a tuned stepped sweep into a baseband one at 5 MS/s; these cases pin that the wider list
// moves nothing a generated source plans by. Every case that transmits runs against the synthetic radio, into itself.

using System.Diagnostics;
using ShackLinkUsrp.Client;
using ShackLinkUsrp.Dsp;
using ShackLinkUsrp.Radio;
using ShackLinkUsrp.Wire;

namespace ShackLinkUsrp.Tests;

internal static partial class Program
{
    private static double[] IqPlan(double wide) =>
        TxRatePlan.AdmittedIq(TxRatePlan.DucHostRates(TxRatePlan.ModelTickHz(wide)), TxRatePlan.ModelTickHz(wide), wide);

    private static TxCaps IqCapsAt(double wideRateHz)
    {
        var c = CapsAt(wideRateHz);
        c.IqRatesHz = IqPlan(wideRateHz);
        c.Sources = new[] { TxSourceKinds.Iq, TxSourceKinds.Tone, TxSourceKinds.Mod, TxSourceKinds.Step };
        c.Modulations = new[] { TxWords.Am, TxWords.Fm, TxWords.Pm, TxWords.Dsb, TxWords.Ssb, TxWords.Pulse };
        c.ModulatingWaveforms = TxWaveforms.All;
        c.MaxLoOffsetHz = TxRatePlan.MaxLoOffsetHz(TxRatePlan.ModelTickHz(wideRateHz), c.RatesHz);
        return c;
    }

    /// <summary>The list, its rules, its wire form and what it must not move - pure.</summary>
    private static void IqRatePlanCases()
    {
        var at16 = IqPlan(16e6);
        Check(at16.Contains(16e6) && at16.Contains(8e6) && at16.Contains(4e6) && at16.Max() == 16e6,
              $"at 16 MS/s (a 16 MHz clock) a client's own samples may run at the wide rate itself: {string.Join(", ", at16.Select(r => F(r / 1e6, "0.###")))} MS/s");
        bool ruled = true, superset = true;
        string why = "";
        foreach (double wide in new[] { 2e6, 5e6, 10e6, 16e6, 20e6, 30.72e6, 61.44e6 })
        {
            double tick = TxRatePlan.ModelTickHz(wide);
            var iq = IqPlan(wide);
            var gen = TxRatePlan.Admitted(TxRatePlan.DucHostRates(tick), tick, wide);
            if (!gen.All(r => iq.Contains(r))) { superset = false; why = $"a generated rate missing from the iq list at {wide}"; }
            foreach (double r in iq)
            {
                double n = tick / r;
                if (!TxRules.DividesWideRate(r, wide) || r != Math.Round(r) || n != Math.Round(n) || (n != 1 && n % 2 != 0) ||
                    r < TxRatePlan.MinTxRateHz || r > wide)
                {
                    ruled = false;
                    why = $"{r} at {wide} (n = {n})";
                }
            }
        }
        Check(ruled && superset, "at 2 to 61.44 MS/s every iq rate divides the wide rate, is tick / n exactly with n even or 1, is whole hertz, lies in " +
                                 "200 kS/s up to the wide rate, and every generated rate is among them" + (why.Length > 0 ? ": " + why : ""));
        Check(IqPlan(2e6).SequenceEqual(TxRatePlan.Admitted(TxRatePlan.DucHostRates(32e6), 32e6, 2e6)),
              "at 2 MS/s the two lists are one: the wide rate is the generated sources' ceiling too");

        // Generated sources plan exactly as they did: the step plan, a tone's rate, a pulse's default edge, the LO offset's reach.
        var withIq = IqCapsAt(20e6);
        var without = CapsAt(20e6);
        double tick20 = TxRatePlan.ModelTickHz(20e6);
        bool same = true;
        foreach (var sweep in new[]
                 {
                     Sweep(100_000_000, 100_250_000, 5, 5), Sweep(100_000_000, 101_700_000, 3, 5), Sweep(100_000_000, 104_000_000, 9, 5),
                     Sweep(100_000_000, 140_000_000, 5, 5), Sweep(50_000_000, 6_000_000_000, 101, 5, spacing: TxWords.Log),
                 })
        {
            var a = TxStepPlan.For(sweep, withIq, tick20)!;
            var b = TxStepPlan.For(sweep, without, tick20)!;
            same &= a.Baseband == b.Baseband && a.RateHz == b.RateHz && a.Windows == b.Windows && a.LoHz.SequenceEqual(b.LoHz) && a.RateHz <= TxRatePlan.MaxTxRateHz;
        }
        var tuned = TxStepPlan.For(Sweep(100_000_000, 104_000_000, 9, 5), withIq, tick20)!;
        Check(same && !tuned.Baseband,
              $"a stepped sweep plans as it did with the iq list stated (4 MHz in 9 points at 20 MS/s still TUNED at {F(tuned.RateHz, "0")} S/s, " +
              "never a baseband sweep at a client's rate: the case raising the bound for everything broke)");
        var tone = new TxStartRequest { Source = TxSourceKinds.Tone, MaxMs = 1000, OffsetHz = 700_000, LevelDbfs = -10 };
        var pulse = new TxStartRequest { Source = TxSourceKinds.Mod, Modulation = TxWords.Pulse, MaxMs = 1000, LevelDbfs = -10, PulsePeriodUs = 1000, PulseWidthUs = 100 };
        var pa = TxRules.Describe(pulse, withIq);
        var pb = TxRules.Describe(pulse, without);
        Check(TxRules.RateFor(tone, withIq) == TxRules.RateFor(tone, without) && TxRules.RateFor(tone, withIq) == 2e6 &&
              pa != null && pb != null && pa.PulseEdgeRiseS == pb.PulseEdgeRiseS && withIq.MaxRateHz == 2e6,
              $"a tone 700 kHz out still runs at {F(TxRules.RateFor(tone, withIq), "0")} S/s and a pulse's default edge is {F(pa?.PulseRiseUs ?? 0, "0.###")} us either way");

        // The wire: additive, absent when not stated; IqRates the union.
        var back = TxCaps.Parse(withIq.ToJson());
        var old = TxCaps.Parse(without.ToJson());
        Check(back.IqRatesHz.SequenceEqual(withIq.IqRatesHz) && back.RatesHz.SequenceEqual(withIq.RatesHz) &&
              !without.ToJson().ToString().Contains("iq_rates_hz") && old.IqRatesHz.Length == 0 && old.IqRates.SequenceEqual(old.RatesHz),
              "iq_rates_hz round-trips, is absent when not stated, and an older sidecar's caps read as rates_hz alone");
        Check(new TxCaps { RatesHz = new[] { 2e6, 200e3 }, IqRatesHz = new[] { 16e6, 2e6 } }.IqRates.SequenceEqual(new[] { 200e3, 2e6, 16e6 }) &&
              withIq.IsIqOnlyRate(20e6) && !withIq.IsIqOnlyRate(2e6) && !without.IsIqOnlyRate(20e6),
              "IqRates is the two lists together, ascending, each rate once; 20 MS/s is iq-only there and 2 MS/s is not");

        // The rules: set_tx admits an iq rate; an LO offset at one is refused, set in the same request or before.
        Check(TxRules.SettingsRefusal(new TxSettings { RateHz = 20e6 }, withIq) == null &&
              TxRules.SettingsRefusal(new TxSettings { RateHz = 20e6 }, without)?.Code == ErrorCodes.OutOfRange,
              "set_tx 20 MS/s is admitted where iq_rates_hz states it, and refused where it does not");
        var both = TxRules.SettingsRefusal(new TxSettings { RateHz = 20e6, LoOffsetHz = 1_000_000 }, withIq, new TxState { RateHz = 200e3 });
        var later = TxRules.SettingsRefusal(new TxSettings { LoOffsetHz = 1_000_000 }, withIq, new TxState { RateHz = 20e6 });
        var cleared = TxRules.SettingsRefusal(new TxSettings { RateHz = 20e6, LoOffsetHz = 0 }, withIq, new TxState { RateHz = 200e3, LoOffsetHz = 1_000_000 });
        // The fixture states no gain range (0 to 0 dB), so the gain asked is its one gain: what is checked is that a request
        // touching neither the rate nor the offset is not refused for the iq rate in force.
        var gainOnly = TxRules.SettingsRefusal(new TxSettings { GainDb = 0 }, withIq, new TxState { RateHz = 20e6, LoOffsetHz = 0 });
        Check(both?.Code == ErrorCodes.OutOfRange && later?.Code == ErrorCodes.OutOfRange && cleared == null && gainOnly == null &&
              both!.Text.Contains("own samples") && both.Text.Contains("lo_offset_hz 0"),
              $"an LO offset at an iq-only rate is refused in words, in the request or after it; set with lo_offset_hz 0 it is admitted: {both?.Text}");
        var older = withIq.Clone();
        older.IqRatesHz = new double[0];
        var started = TxRules.StartRefusal(new TxStartRequest { Source = TxSourceKinds.Iq, MaxMs = 1000 }, withIq,
            new TxState { RateHz = 20e6, CenterHz = 431_000_000 });
        var startedOld = TxRules.StartRefusal(new TxStartRequest { Source = TxSourceKinds.Iq, MaxMs = 1000 }, older,
            new TxState { RateHz = 20e6, CenterHz = 431_000_000 });
        Check(started == null && startedOld?.Code == ErrorCodes.OutOfRange && startedOld.Extra?.GetArray("iq_rates_hz") == null,
              "an iq tx_start at 20 MS/s is admitted against the iq list, and refused against rates_hz alone");

        // UHD's USB transport: 64 send frames unless the device arguments state a count.
        Check(UhdTransportArgs.With("serial=31B92DD") == "serial=31B92DD,num_send_frames=64" &&
              UhdTransportArgs.With("") == "num_send_frames=64" &&
              UhdTransportArgs.With("serial=31B92DD,num_send_frames=128") == "serial=31B92DD,num_send_frames=128" &&
              UhdTransportArgs.With("serial=31B92DD,NUM_SEND_FRAMES=32,send_frame_size=16360") == "serial=31B92DD,NUM_SEND_FRAMES=32,send_frame_size=16360",
              "a B2xx opens with 64 send frames (UHD's 16 ran the transmitter short every few seconds at 16 MS/s), unless --args states a count");
        Check(File.ReadAllText(Path.Combine(RepoRoot(), "src", "ShackLinkUsrp", "Radio", "UhdBackend.cs")).Contains("args = UhdTransportArgs.With(args);"),
              "...and the UHD backend's open asks for them, after the operator's own arguments");
    }

    /// <summary>
    /// The synthetic radio at 20 MS/s: the iq list on the wire, a client's samples at the wide rate itself - the TV
    /// transmitter's shape - granted, paced and drained; a tone after it at its own lowest rate with the client's rate put
    /// back; the LO offset refused at the iq rate; and the client's rate moved when the wide rate no longer admits it.
    /// </summary>
    private static void SimIqAtWideRate()
    {
        var (backend, server, log) = StartSimTx("iqwide", rateHz: 20e6);
        try
        {
            using var s = Connect(server, "iqwide");
            s.WaitReady(5000);
            var tc = s.Caps.Tx!;
            Check(tc.RatesHz.Max() == 2e6 && tc.IqRatesHz.Contains(20e6) && tc.IqRatesHz.Contains(10e6) && tc.MaxIqRateHz == 20e6 &&
                  tc.MaxLoOffsetHz == (long)(0.4 * (20e6 - 2e6)),
                  $"at 20 MS/s caps.tx states rates_hz up to {F(tc.MaxRateHz / 1e6, "0.###")} MS/s and iq_rates_hz up to {F(tc.MaxIqRateHz / 1e6, "0.###")} " +
                  $"({string.Join(", ", tc.IqRatesHz.Where(r => r > 2e6).Select(r => F(r / 1e6, "0.###")))} MS/s above), max_lo_offset_hz {tc.MaxLoOffsetHz} as before");
            s.ClaimLo();
            s.ClaimTx();
            UsrpRequestException? refused = null;
            try { s.SetTx(new TxSettings { RateHz = 20e6, LoOffsetHz = 1_000_000 }); }
            catch (UsrpRequestException ex) { refused = ex; }
            Check(refused?.Code == ErrorCodes.OutOfRange, $"set_tx 20 MS/s with an LO offset is refused: {refused?.Message}");
            var reply = s.SetTx(new TxSettings { CenterHz = 431_000_000, RateHz = 20e6, LoOffsetHz = 0, GainDb = 30 });
            Check(reply.State.Tx!.RateHz == 20e6 && reply.State.Tx.CenterHz == 431_000_000,
                  $"set_tx 20 MS/s at 431 MHz reads back {reply.State.Tx.RateHz} S/s at {reply.State.Tx.CenterHz} Hz");
            refused = null;
            try { s.SetTx(new TxSettings { LoOffsetHz = 1_000_000 }); }
            catch (UsrpRequestException ex) { refused = ex; }
            Check(refused?.Code == ErrorCodes.OutOfRange, "an LO offset asked afterwards, at the iq rate in force, is refused too");

            var t = s.StartTx(new TxStartRequest { Source = TxSourceKinds.Iq, MaxMs = 30_000 });
            Check(t.Stream != null && t.Grant.RateHz == 20e6 && t.Grant.CenterHz == 431_000_000 && t.Grant.QueueSamples == TxRatePlan.QueueSamplesFor(20e6),
                  $"the grant: {t.Grant.RateHz} S/s at {t.Grant.CenterHz} Hz, a queue of {t.Grant.QueueSamples} samples (50 ms)");
            const int block = 1_000_000, blocks = 10;
            var iq = new short[2 * block];
            new ToneGenerator(1_000_000, 20e6, -10).Fill(iq, block);
            var sw = Stopwatch.StartNew();
            for (int k = 0; k < blocks; k++) t.Stream!.Write(iq, 0, block);
            var r = t.Stop(drain: true);
            double wentOut = sw.Elapsed.TotalSeconds;
            Check(r.Acked && r.Reason == EndReasons.Drained && r.Samples == (long)block * blocks && wentOut > 0.45 && wentOut < 3,
                  $"half a second of a client's samples at 20 MS/s drained on the radio's word in {F(wentOut, "0.000")} s, {r.Underflows} underflow(s): {r}");

            var tone = s.StartTx(new TxStartRequest { Source = TxSourceKinds.Tone, MaxMs = 30_000, OffsetHz = OnBin, LevelDbfs = -10 });
            double toneRate = tone.Grant.RateHz;
            var rt = tone.Stop(drain: false);
            Check(toneRate == 200e3 && WaitFor(() => s.GetState().Tx!.RateHz == 20e6, 2000),
                  $"a tone after it runs at its own lowest rate ({F(toneRate, "0")} S/s) and the client's 20 MS/s is put back ({s.GetState().Tx!.RateHz})");
            tone.Dispose();
            t.Dispose();

            s.SetRate(10e6);
            s.WaitReady(5000);
            var moved = s.GetState().Tx!;
            Check(moved.RateHz <= 2e6 && s.Caps.Tx!.MaxIqRateHz == 10e6,
                  $"at a wide rate of 10 MS/s the client's 20 MS/s no longer divides it and is moved ({moved.RateHz} S/s); iq_rates_hz now reach 10 MS/s");
        }
        finally
        {
            server.Dispose();
            backend.Dispose();
            log.Dispose();
        }
    }
}
