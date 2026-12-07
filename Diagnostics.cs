using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace TouchMyPad;

internal sealed class PadSample
{
    private const int MaximumGapMs = 250;
    private const int SampleWindowMs = 1000;
    private readonly Queue<FrameInterval> intervals = new();
    private long? lastFrameAt;
    private long? lastObservedAt;
    private int? lastScanTime;

    internal long DecodedFrameCount { get; private set; }
    internal long ContactFrameCount { get; private set; }
    internal int MaxContacts { get; private set; }
    internal TouchFrame? Latest { get; private set; }
    internal FrameMeasurement? Measurement { get; private set; }

    internal void Clear()
    {
        intervals.Clear();
        lastFrameAt = null;
        lastObservedAt = null;
        lastScanTime = null;
        DecodedFrameCount = ContactFrameCount = 0;
        MaxContacts = 0;
        Latest = null;
        Measurement = null;
    }

    internal void Track(TouchFrame frame) => Track(frame, Stopwatch.GetTimestamp());

    internal void Track(TouchFrame frame, long now)
    {
        DecodedFrameCount++;
        lastObservedAt = now;
        Latest = frame;
        if (frame.Contacts.Count == 0)
        {
            EndContactRun();
            return;
        }

        ContactFrameCount++;
        MaxContacts = Math.Max(MaxContacts, frame.Contacts.Count);
        if (lastFrameAt is { } previous)
        {
            var deliveryMs = Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
            if (deliveryMs > MaximumGapMs)
                EndContactRun();
            else
            {
                intervals.Enqueue(new FrameInterval(now, deliveryMs, ScanInterval(frame.ScanTime, lastScanTime)));
                while (intervals.TryPeek(out var first) && Stopwatch.GetElapsedTime(first.End, now).TotalMilliseconds > SampleWindowMs)
                    intervals.Dequeue();
                UpdateMeasurement();
            }
        }
        lastFrameAt = now;
        lastScanTime = frame.ScanTime;
    }

    internal void Tick()
    {
        var now = Stopwatch.GetTimestamp();
        if (lastFrameAt is { } active && Stopwatch.GetElapsedTime(active, now).TotalMilliseconds > MaximumGapMs)
            EndContactRun();
        if (lastObservedAt is { } observed && Stopwatch.GetElapsedTime(observed, now).TotalMilliseconds > MaximumGapMs)
            Latest = null;
    }

    private void UpdateMeasurement()
    {
        var scanCount = 0;
        double scanTotal = 0, deliveryTotal = 0;
        foreach (var interval in intervals)
        {
            deliveryTotal += interval.DeliveryMs;
            if (interval.ScanMs is { } scan)
            {
                scanCount++;
                scanTotal += scan;
            }
        }

        double? decodedInterval = intervals.Count >= 3 && deliveryTotal >= 100
            ? deliveryTotal / intervals.Count : null;
        double? scanInterval = scanCount >= 3 && scanCount >= intervals.Count * 0.8 && scanTotal >= 25
            ? scanTotal / scanCount : null;
        if (scanInterval is null && decodedInterval is null)
            return;
        Measurement = new FrameMeasurement(scanInterval, decodedInterval);
    }

    private static double? ScanInterval(int? current, int? previous)
    {
        if (current is not { } scan || previous is not { } last)
            return null;

        // Precision Touchpad Scan Time wraps at 16 bits and uses 100 µs per tick.
        var milliseconds = ((scan - last) & 0xFFFF) / 10.0;
        return milliseconds is >= 0.5 and <= MaximumGapMs ? milliseconds : null;
    }

    private void EndContactRun()
    {
        intervals.Clear();
        lastFrameAt = null;
        lastScanTime = null;
    }

    private readonly record struct FrameInterval(long End, double DeliveryMs, double? ScanMs);
}

internal sealed record FrameMeasurement(double? ScanIntervalMs, double? DecodedIntervalMs)
{
    internal double? ScanHertz => ScanIntervalMs is { } interval ? 1000 / interval : null;
    internal double? DecodedFramesPerSecond => DecodedIntervalMs is { } interval ? 1000 / interval : null;
}

internal readonly record struct HidReportMeasurement(long Count, double? Hertz, bool Live);

internal sealed class HidReportSample
{
    private static readonly TimeSpan MaximumGap = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MinimumSample = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan SampleWindow = TimeSpan.FromSeconds(1);
    private readonly Queue<ReportBatch> batches = new();
    private long reportCount;
    private long reportsInWindow;
    private long? lastBatchAt;
    private double? lastHertz;
    private bool windowHasReading;

    internal void Track(uint reports, long receivedAt)
    {
        if (reports == 0)
            return;

        // A quiet period between gestures should not depress the measured report rate.
        if (lastBatchAt is { } previous && Stopwatch.GetElapsedTime(previous, receivedAt) > MaximumGap)
            ClearWindow();

        lastBatchAt = receivedAt;
        reportCount += reports;
        reportsInWindow += reports;
        batches.Enqueue(new ReportBatch(receivedAt, reports));
        while (batches.TryPeek(out var first) && Stopwatch.GetElapsedTime(first.At, receivedAt) > SampleWindow)
            reportsInWindow -= batches.Dequeue().Count;

        var start = batches.Peek();
        var elapsed = Stopwatch.GetElapsedTime(start.At, receivedAt);
        if (elapsed < MinimumSample)
            return;

        // Exclude any batches that arrived at the start boundary of the interval.
        // RAWHID may deliver multiple reports per message, so count reports, not messages.
        long reportsAtStart = 0;
        foreach (var batch in batches)
        {
            if (batch.At != start.At)
                break;
            reportsAtStart += batch.Count;
        }
        lastHertz = (reportsInWindow - reportsAtStart) / elapsed.TotalSeconds;
        windowHasReading = true;
    }

    internal HidReportMeasurement GetMeasurement(long now) => new(reportCount, lastHertz,
        windowHasReading && lastBatchAt is { } last && Stopwatch.GetElapsedTime(last, now) <= MaximumGap);

    internal void Clear()
    {
        ClearWindow();
        reportCount = 0;
        lastBatchAt = null;
        lastHertz = null;
    }

    private void ClearWindow()
    {
        batches.Clear();
        reportsInWindow = 0;
        windowHasReading = false;
    }

    private readonly record struct ReportBatch(long At, uint Count);
}

internal sealed class PadCanvas : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal TouchFrame? Frame { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal double Aspect { get; set; } = 1.6;

    internal PadCanvas()
    {
        DoubleBuffered = true;
        AccessibleName = "实时触点图";
        BackColor = Color.FromArgb(238, 242, 249);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var inset = LogicalToDeviceUnits(14);
        if (Width <= inset * 2 || Height <= inset * 2)
            return;
        var width = Math.Min(Width - inset * 2, (float)((Height - inset * 2) * Aspect));
        var height = (float)(width / Aspect);
        var rect = new RectangleF((Width - width) / 2, (Height - height) / 2, width, height);
        using var fill = new SolidBrush(Color.FromArgb(250, 252, 255));
        using var outline = new Pen(Color.FromArgb(188, 203, 222));
        using var grid = new Pen(Color.FromArgb(220, 229, 242));
        e.Graphics.FillRectangle(fill, rect);
        for (var step = 1; step < 4; step++)
        {
            var x = rect.Left + step * width / 4;
            var y = rect.Top + step * height / 4;
            e.Graphics.DrawLine(grid, x, rect.Top, x, rect.Bottom);
            e.Graphics.DrawLine(grid, rect.Left, y, rect.Right, y);
        }
        e.Graphics.DrawRectangle(outline, rect);

        if (Frame is null)
            return;

        var radius = LogicalToDeviceUnits(7);
        using var dot = new SolidBrush(Color.FromArgb(57, 85, 189));
        foreach (var contact in Frame.Contacts)
        {
            var x = rect.Left + (float)Math.Clamp(contact.X, 0, 1) * width;
            var y = rect.Top + (float)Math.Clamp(contact.Y, 0, 1) * height;
            e.Graphics.FillEllipse(dot, x - radius, y - radius, radius * 2, radius * 2);
        }
    }
}
