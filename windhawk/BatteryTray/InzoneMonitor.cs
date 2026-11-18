namespace BatteryTray;

/// <summary>
/// Keeps the INZONE dongle's HID channel open and publishes state as it
/// changes, so putting the buds back in the case shows up right away instead
/// of on the next slow poll.
///
/// Two mechanisms, because the dongle's unsolicited notifications cannot be
/// relied on alone:
///   1. the read loop parses any NTFY frame the dongle pushes (link status or
///      battery) and publishes immediately;
///   2. a cheap link-status GET every few seconds guarantees a disconnect is
///      noticed even if no notification arrives.
/// Losing the device (dongle unplugged) publishes "disconnected" too.
/// </summary>
public sealed class InzoneMonitor
{
    private readonly Action<List<BatteryStatus>> _publish;
    private readonly ManualResetEventSlim _wake = new(false);

    private static readonly TimeSpan LinkPollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan BatteryRefresh = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReopenDelay = TimeSpan.FromSeconds(3);

    public InzoneMonitor(Action<List<BatteryStatus>> publish) => _publish = publish;

    /// <summary>Ask the loop to re-check now (e.g. after a USB device change).</summary>
    public void Poke() => _wake.Set();

    public void Run(CancellationToken token)
    {
        InzoneSession? session = null;
        bool? lastLinked = null;
        DateTime lastLinkPoll = DateTime.MinValue;
        DateTime lastBattery = DateTime.MinValue;

        while (!token.IsCancellationRequested)
        {
            try
            {
                if (session == null)
                {
                    var dev = InzoneBattery.Candidates().FirstOrDefault();
                    if (dev == null)
                    {
                        // No dongle at all: report the buds as gone, then wait.
                        if (lastLinked != false)
                        {
                            lastLinked = false;
                            _publish(new List<BatteryStatus>
                            {
                                new("BUDSL", "INZONE Buds L", -1, false),
                                new("BUDSR", "INZONE Buds R", -1, false),
                            });
                        }
                        Wait(ReopenDelay, token);
                        continue;
                    }

                    session = InzoneSession.Open(dev);
                    if (session == null) { Wait(ReopenDelay, token); continue; }
                    lastLinked = null;
                    lastLinkPoll = DateTime.MinValue;
                    lastBattery = DateTime.MinValue;
                }

                // 1. Unsolicited frames, if the dongle sends any.
                var frame = session.ReadFrame(400);
                if (frame != null)
                {
                    var parsed = InzoneBattery.ParseFrame(frame);
                    if (parsed != null)
                    {
                        var (eventId, _, param) = parsed.Value;
                        if (eventId == InzoneBattery.EventIdConnectStatus)
                        {
                            bool linked = param.Any(b => b == 1);
                            if (linked != lastLinked)
                            {
                                lastLinked = linked;
                                if (!linked) { _publish(session.Disconnected()); lastBattery = DateTime.MinValue; }
                                else lastBattery = DateTime.MinValue;   // force a battery read below
                            }
                        }
                        else if (eventId == InzoneBattery.EventIdBatteryInfo && lastLinked != false)
                        {
                            _publish(session.Interpret(param));
                            lastBattery = DateTime.UtcNow;
                        }
                    }
                }

                // 2. Guaranteed link check.
                if (DateTime.UtcNow - lastLinkPoll >= LinkPollInterval)
                {
                    lastLinkPoll = DateTime.UtcNow;
                    bool? linked = session.QueryLinked();
                    if (linked == null)
                    {
                        // Dongle stopped answering: drop the session and retry.
                        session.Dispose();
                        session = null;
                        continue;
                    }
                    if (linked != lastLinked)
                    {
                        lastLinked = linked;
                        if (linked == false) { _publish(session.Disconnected()); lastBattery = DateTime.MinValue; }
                        else lastBattery = DateTime.MinValue;
                    }
                }

                // 3. Battery, when linked and due.
                if (lastLinked == true && DateTime.UtcNow - lastBattery >= BatteryRefresh)
                {
                    var param = session.Request(InzoneBattery.AddrRx, InzoneBattery.EventIdBatteryInfo);
                    lastBattery = DateTime.UtcNow;
                    if (param != null) _publish(session.Interpret(param));
                }
            }
            catch (Exception)
            {
                // Device removed mid-operation, or any transport fault.
                try { session?.Dispose(); } catch { }
                session = null;
                if (lastLinked != false)
                {
                    lastLinked = false;
                    _publish(new List<BatteryStatus>
                    {
                        new("BUDSL", "INZONE Buds L", -1, false),
                        new("BUDSR", "INZONE Buds R", -1, false),
                    });
                }
                Wait(ReopenDelay, token);
            }
        }

        try { session?.Dispose(); } catch { }
    }

    private void Wait(TimeSpan span, CancellationToken token)
    {
        _wake.Wait(span, token);
        _wake.Reset();
    }
}
