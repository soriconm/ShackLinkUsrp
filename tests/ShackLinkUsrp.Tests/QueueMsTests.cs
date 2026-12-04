// ShackLinkUsrp - USRP B2xx streaming server. Copyright (C) 2026 Sorin Marghitoiu.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// ShackLink docs/tv_support.md section 25.36.12 (the owner's "Deepen the sidecar queue first", then "TV asks 1 s"): an iq
// transmission's client may ask for a deeper queue (tx_start's queue_ms), so a station whose writer stands still for under a
// second is not silenced. The rule (TxRatePlan.QueueSamplesFor) is pinned here, and the synthetic radio grants it, takes a
// second of samples ahead of the air without blocking the writer, drains them on its word - and an ABORT of a full queue
// ends the burst where it stands, so a deeper queue adds no air after an unkey.

using System.Diagnostics;
using ShackLinkUsrp.Client;
using ShackLinkUsrp.Dsp;
using ShackLinkUsrp.Radio;
using ShackLinkUsrp.Wire;

namespace ShackLinkUsrp.Tests;

internal static partial class Program
{
    private static void QueueMsRuleCases()
    {
        Check(TxRatePlan.QueueSamplesFor(16e6) == 800_000 && TxRatePlan.QueueSamplesFor(16e6, 0) == 800_000 &&
              TxRatePlan.QueueSamplesFor(16e6, -5) == 800_000,
              $"not asked (absent, 0, negative): 50 ms as before - {TxRatePlan.QueueSamplesFor(16e6)} samples at 16 MS/s");
        Check(TxRatePlan.QueueSamplesFor(16e6, 1000) == 16_000_000,
              $"queue_ms 1000 at 16 MS/s: {TxRatePlan.QueueSamplesFor(16e6, 1000)} samples, one second");
        Check(TxRatePlan.QueueSamplesFor(16e6, 10) == 800_000,
              $"an ask under 50 ms gets the 50 ms every transmission had ({TxRatePlan.QueueSamplesFor(16e6, 10)} samples)");
        Check(TxRatePlan.QueueSamplesFor(16e6, 60_000) == 32_000_000,
              $"an ask over {TxRatePlan.MaxQueueMs} ms is held to it ({TxRatePlan.QueueSamplesFor(16e6, 60_000)} samples at 16 MS/s)");
        Check(TxRatePlan.QueueSamplesFor(61.44e6, 2000) == TxRatePlan.MaxQueueSamples,
              $"and never past {TxRatePlan.MaxQueueSamples} samples (128 MB of sc16) whatever the rate: {TxRatePlan.QueueSamplesFor(61.44e6, 2000)} at 61.44 MS/s");
        Check(TxRatePlan.QueueSamplesFor(200e3) == ProtocolConstants.MaxIqBlockSamples &&
              TxRatePlan.QueueSamplesFor(200e3, 50) == ProtocolConstants.MaxIqBlockSamples,
              $"a slow rate still holds one wire block ({ProtocolConstants.MaxIqBlockSamples} samples)");
    }

    private static void SimQueueMsCases()
    {
        var (backend, server, log) = StartSimTx("queuems", rateHz: 16e6);
        try
        {
            using var s = Connect(server, "queuems");
            s.WaitReady(5000);
            s.ClaimLo();
            s.ClaimTx();
            s.SetTx(new TxSettings { CenterHz = 431_000_000, RateHz = 16e6, LoOffsetHz = 0, GainDb = 30 });

            // Asked: one second, granted, and a second of samples taken ahead of the air without the writer blocking.
            var t = s.StartTx(new TxStartRequest { Source = TxSourceKinds.Iq, MaxMs = 30_000, QueueMs = 1000 });
            Check(t.Stream != null && t.Grant.QueueSamples == 16_000_000,
                  $"tx_start with queue_ms 1000 at 16 MS/s grants a queue of {t.Grant.QueueSamples} samples (one second)");
            const int block = 800_000;          // 50 ms at 16 MS/s
            var iq = new short[2 * block];
            new ToneGenerator(1_000_000, 16e6, -10).Fill(iq, block);
            var sw = Stopwatch.StartNew();
            for (int k = 0; k < 18; k++) t.Stream!.Write(iq, 0, block);   // 0.9 s of air
            double wrote = sw.Elapsed.TotalSeconds;
            var r = t.Stop(drain: true);
            double wentOut = sw.Elapsed.TotalSeconds;
            Check(wrote < 0.4,
                  $"0.9 s of samples went into a one-second queue in {F(wrote, "0.000")} s - a 50 ms queue would have held the writer about 0.85 s");
            Check(r.Acked && r.Reason == EndReasons.Drained && r.Samples == 18L * block && wentOut > 0.8 && wentOut < 3,
                  $"and they drained on the radio's word in {F(wentOut, "0.000")} s, {r.Underflows} underflow(s): {r}");
            t.Dispose();

            // An ABORT of a full deep queue ends the burst where it stands: no second of air after an unkey.
            var a = s.StartTx(new TxStartRequest { Source = TxSourceKinds.Iq, MaxMs = 30_000, QueueMs = 1000 });
            for (int k = 0; k < 18; k++) a.Stream!.Write(iq, 0, block);
            var asw = Stopwatch.StartNew();
            var ra = a.Stop(drain: false);
            double stopped = asw.Elapsed.TotalSeconds;
            Check(!ra.Drain && stopped < 0.3 && ra.Samples < 18L * block,
                  $"an abort with ~0.9 s queued returned in {F(stopped, "0.000")} s having sent {ra.Samples} of {18L * block} samples - the queue dropped: {ra}");
            a.Dispose();

            // Not asked: the 50 ms every transmission had.
            var d = s.StartTx(new TxStartRequest { Source = TxSourceKinds.Iq, MaxMs = 30_000 });
            Check(d.Grant.QueueSamples == 800_000, $"without queue_ms the grant is 50 ms as before ({d.Grant.QueueSamples} samples)");
            d.Stop(drain: false);
            d.Dispose();

            // A generated source with queue_ms is refused in words: it keeps no client queue.
            UsrpRequestException? refused = null;
            try { s.StartTx(new TxStartRequest { Source = TxSourceKinds.Tone, MaxMs = 30_000, OffsetHz = OnBin, LevelDbfs = -10, QueueMs = 1000 }).Dispose(); }
            catch (UsrpRequestException ex) { refused = ex; }
            Check(refused != null && refused.Message.Contains("queue_ms"), $"a tone with queue_ms is refused: {refused?.Message}");
        }
        finally
        {
            server.Dispose();
            backend.Dispose();
            log.Dispose();
        }
    }
}
