using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TouchMyPad;

internal sealed class GestureEngine : IDisposable
{
    private const int ThreeFingerSettleMs = 75;
    private const int FourFingerSettleMs = 35;
    private const int FourFingerSwipeSettleMs = 85;
    private const int FourFingerJoinMs = 100;
    private const int StrayFourthGraceMs = 95;
    private const int FourFingerMinFrames = 3;
    private const int TapDurationMs = 240;
    private const int TapLiftMs = 110;
    private const int DoubleTapGapMs = 350;
    private const int TwoFingerMotionMs = 650;
    private const int LostFramesMs = 750;
    private const double TapTravelMm = 2.5;
    private const double PixelsPerMillimeter = 14;

    private enum Phase { Idle, Tracking, Lifting, Dragging, Ignoring }

    private readonly record struct ThreeFingerCandidate(TouchContact[] Initial, PointF Origin, long StartedAt,
        double MaxFingerTravel, double MaxCenterTravel);

    private Phase _phase;
    private nint _deviceHandle;
    private TouchContact[] _initialContacts = [];
    private PointF _origin;
    private PointF _previous;
    private double _width;
    private double _height;
    private long _startedAt;
    private long _lastFrameAt;
    private long _firstLiftAt;
    private long? _releaseAt;
    private long? _strayFourthAt;
    private ThreeFingerCandidate? _threeBeforeFour;
    private int _fourFrameCount;
    private int _fourSwipeDirection;
    private int _fourSwipeStreak;
    private bool _fourMotionSeen;
    private double _maximumFingerTravel;
    private double _maximumCenterTravel;
    private double _initialSpread;
    private GestureAction _twoFingerMotion;
    private (long Time, nint Device, nint Window, PointF Center)? _lastTwoFingerTap;
    private nint _zoomedWindow;
    private int _lastCount;
    private uint _buttonUp;
    private bool _releaseRequested;
    private readonly List<int> _keysToRelease = [];
    private double _remainderX;
    private double _remainderY;
    private DragAcceleration _dragAcceleration;
    private Point? _lastCursorRead;
    private Point _cursorTarget;
    private long _cursorSentAt;
    private string? _lastStatus;
    private readonly AppWindowSwitcher _appWindows = new();

    internal event Action<string>? StatusChanged;
    internal event Action<GestureAction>? ActionTriggered;
    internal bool PauseTaskView { get; set; }

    internal void Process(TouchFrame frame, TouchpadDevice device, AppSettings settings)
    {
        if (!settings.Enabled)
        {
            Reset();
            return;
        }

        var now = Environment.TickCount64;
        MaintainInput(now);
        var count = frame.Contacts.Count;

        if (_phase == Phase.Idle)
        {
            if (count < (settings.MacExtras ? 2 : 3))
                return;

            _deviceHandle = frame.DeviceHandle;
            _width = device.WidthMm is > 0 ? device.WidthMm.Value : 105;
            _height = device.HeightMm is > 0 ? device.HeightMm.Value : 65;
            _lastCount = count;
            _lastFrameAt = now;
            if (count <= 4 && (count != 4 || !settings.UseWindowsFour))
                StartTracking(frame.Contacts, now);
            else
                _phase = Phase.Ignoring;
            return;
        }

        if (frame.DeviceHandle != _deviceHandle)
            return;

        _lastFrameAt = now;
        _lastCount = count;
        if (count == 4 && settings.UseWindowsFour)
        {
            RequestButtonRelease();
            IgnoreUntilLift();
            return;
        }

        var fingers = _initialContacts.Length;
        if (fingers == 2 && !settings.MacExtras)
        {
            IgnoreUntilLift();
            return;
        }

        var bindings = fingers == 3 ? settings.ActiveThree : settings.ActiveFour;

        switch (_phase)
        {
            case Phase.Dragging:
                ProcessDrag(frame.Contacts, settings, now);
                break;
            case Phase.Tracking:
                ProcessTracking(frame.Contacts, bindings, settings, now);
                break;
            case Phase.Lifting:
                ProcessLift(frame.Contacts, bindings.Tap, now);
                break;
            case Phase.Ignoring:
                if (count == 0)
                    _phase = Phase.Idle;
                break;
        }
    }

    internal void Tick() => MaintainInput(Environment.TickCount64);

    internal void Reset()
    {
        _phase = Phase.Idle;
        _strayFourthAt = null;
        _threeBeforeFour = null;
        _lastTwoFingerTap = null;
        _zoomedWindow = 0;
        _appWindows.Close();
        RequestButtonRelease();
        ReleaseKeys();
    }

    public void Dispose() => Reset();

    private void ProcessTracking(IReadOnlyList<TouchContact> contacts, FingerBindings bindings, AppSettings settings, long now)
    {
        var fingers = _initialContacts.Length;
        if (contacts.Count > fingers && contacts.Count <= 4 && ContainsFingers(contacts, _initialContacts))
        {
            if (fingers == 3)
            {
                var trio = KeepOriginalFingers(contacts);
                var center = Center(trio);
                var travel = Distance(center.X - _origin.X, center.Y - _origin.Y);
                // Adding a fourth finger to an established three-finger move is not a fresh swipe.
                if (_strayFourthAt.HasValue || now - _startedAt > FourFingerJoinMs || Math.Max(travel, _maximumCenterTravel) >= 1.8)
                {
                    _strayFourthAt ??= now;
                    if (bindings.Drag.Action == GestureAction.LeftDrag)
                        ProcessMovement(trio, bindings, settings, now);
                    return;
                }

                _threeBeforeFour = new ThreeFingerCandidate(_initialContacts, _origin, _startedAt,
                    _maximumFingerTravel, _maximumCenterTravel);
            }

            StartTracking(contacts, now);
            return;
        }

        _strayFourthAt = null;
        if (fingers == 4 && contacts.Count == 3 && _threeBeforeFour is null && _fourFrameCount == 1 &&
            now - _startedAt < FourFingerSwipeSettleMs && !IsActionable(bindings.Tap) &&
            settings.ActiveThree.Drag.Action == GestureAction.LeftDrag && ContainsFingers(_initialContacts, contacts))
        {
            // A single report can contain a surplus contact even before the intended trio arrives.
            StartTracking(contacts, now);
            return;
        }

        if (fingers == 4 && contacts.Count == 3 && _threeBeforeFour is { } prior && !_fourMotionSeen &&
            now - _startedAt < FourFingerSwipeSettleMs && ContainsFingers(contacts, prior.Initial))
        {
            _threeBeforeFour = null;
            _initialContacts = prior.Initial;
            _origin = prior.Origin;
            _initialSpread = Spread(_initialContacts, _origin);
            _startedAt = prior.StartedAt;
            _maximumFingerTravel = prior.MaxFingerTravel;
            _maximumCenterTravel = prior.MaxCenterTravel;
            _dragAcceleration.Reset(Center(contacts), Stopwatch.GetTimestamp());
            ProcessMovement(contacts, settings.ActiveThree, settings, now);
        }
        else if (contacts.Count > fingers || !ContainsFingers(_initialContacts, contacts))
        {
            IgnoreUntilLift();
        }
        else if (contacts.Count < fingers)
        {
            _firstLiftAt = now;
            _phase = Phase.Lifting;
            ProcessLift(contacts, bindings.Tap, now);
        }
        else if (fingers == 2)
        {
            ProcessTwoFingerMovement(contacts, settings, now);
        }
        else
        {
            if (fingers == 4)
                _fourFrameCount++;
            ProcessMovement(contacts, bindings, settings, now);
        }
    }

    private void StartTracking(IReadOnlyList<TouchContact> contacts, long now)
    {
        _phase = Phase.Tracking;
        _initialContacts = contacts.ToArray();
        _origin = Center(contacts);
        _dragAcceleration.Reset(_origin, Stopwatch.GetTimestamp());
        _initialSpread = Spread(contacts, _origin);
        _startedAt = now;
        _strayFourthAt = null;
        _fourFrameCount = contacts.Count == 4 ? 1 : 0;
        _fourSwipeDirection = 0;
        _fourSwipeStreak = 0;
        _fourMotionSeen = false;
        _maximumFingerTravel = 0;
        _maximumCenterTravel = 0;
        _twoFingerMotion = GestureAction.None;
        if (contacts.Count != 2)
            _lastTwoFingerTap = null;
    }

    private void ProcessMovement(IReadOnlyList<TouchContact> contacts, FingerBindings bindings, AppSettings settings, long now)
    {
        RecordFingerTravel(contacts);
        var fourFingers = contacts.Count == 4;
        var settled = now - _startedAt >= (fourFingers ? FourFingerSettleMs : ThreeFingerSettleMs);

        var center = Center(contacts);
        var dx = center.X - _origin.X;
        var dy = center.Y - _origin.Y;
        var travel = Distance(dx, dy);
        _maximumCenterTravel = Math.Max(_maximumCenterTravel, travel);
        if (bindings.Drag.Action == GestureAction.LeftDrag)
        {
            var gain = DragGain(center, settings);
            if (!settled || travel < settings.DragThresholdMm || travel == 0)
                return;

            if (!TryHoldPrimaryButton())
            {
                IgnoreUntilLift();
                return;
            }

            _phase = Phase.Dragging;
            _previous = center;
            _remainderX = _remainderY = 0;
            _lastCursorRead = null;
            var beyondThreshold = 1 - settings.DragThresholdMm / travel;
            ShowStatus("正在拖动");
            MoveCursor(dx * beyondThreshold, dy * beyondThreshold, gain, now);
            return;
        }

        var hasPinch = IsActionable(bindings.PinchIn) || IsActionable(bindings.PinchOut);
        if (hasPinch)
        {
            var change = Spread(contacts, center) - _initialSpread;
            var pinch = change < 0 ? bindings.PinchIn : bindings.PinchOut;
            if (IsActionable(pinch) && Math.Abs(change) >= Math.Max(4.5, _initialSpread * 0.20) &&
                travel <= Math.Abs(change) * 1.15 + 3)
            {
                _fourMotionSeen = fourFingers;
                if (!settled)
                    return;

                IgnoreUntilLift();
                RunAction(pinch);
                return;
            }
        }

        var horizontal = Math.Abs(dx);
        var vertical = Math.Abs(dy);
        GestureBinding? swipe = null;
        var direction = 0;
        if (horizontal >= settings.SwipeThresholdMm && horizontal > vertical * 1.2 &&
            IsDirectionalSwipe(contacts, dx, horizontal: true, hasPinch))
        {
            swipe = dx < 0 ? bindings.Left : bindings.Right;
            direction = Math.Sign(dx);
        }
        else if (vertical >= settings.SwipeThresholdMm && vertical > horizontal * 1.2 &&
            IsDirectionalSwipe(contacts, dy, horizontal: false, hasPinch))
        {
            swipe = dy < 0 ? bindings.Up : bindings.Down;
            direction = Math.Sign(dy) * 2;
        }

        if (fourFingers)
        {
            _fourMotionSeen |= direction != 0;
            _fourSwipeStreak = direction == 0 ? 0 : direction == _fourSwipeDirection ? _fourSwipeStreak + 1 : 1;
            _fourSwipeDirection = direction;
            settled = now - _startedAt >= FourFingerSwipeSettleMs && _fourFrameCount >= FourFingerMinFrames &&
                _fourSwipeStreak >= 2;
        }

        if (settled && IsActionable(swipe))
        {
            IgnoreUntilLift();
            RunAction(swipe);
        }
    }

    private void ProcessTwoFingerMovement(IReadOnlyList<TouchContact> contacts, AppSettings settings, long now)
    {
        RecordFingerTravel(contacts);
        _twoFingerMotion = GestureAction.None;
        if (now - _startedAt > TwoFingerMotionMs)
            return;

        var center = Center(contacts);
        var dx = center.X - _origin.X;
        var dy = center.Y - _origin.Y;
        var spanChange = Math.Abs(Spread(contacts, center) - _initialSpread);
        var twist = TwoFingerTwist(contacts);
        if (_initialSpread >= 6 && Distance(dx, dy) <= 5 && spanChange <= _initialSpread * 0.18 &&
            Math.Abs(twist) >= Math.PI / 6)
        {
            _twoFingerMotion = twist > 0 ? GestureAction.RotateClockwise : GestureAction.RotateCounterclockwise;
            return;
        }

        if (Math.Abs(dx) < Math.Max(13, settings.SwipeThresholdMm) || Math.Abs(dx) <= Math.Abs(dy) * 2.2 ||
            spanChange > Math.Max(2.5, _initialSpread * 0.20) || Math.Abs(twist) > Math.PI / 10 ||
            !IsParallelSwipe(contacts, dx, horizontal: true))
            return;

        var startsNearRightEdge = _initialContacts.All(finger => finger.X >= 0.80) && _origin.X >= _width * 0.88;
        _twoFingerMotion = dx < 0 && startsNearRightEdge ? GestureAction.Notifications
            : dx < 0 ? GestureAction.HistoryForward : GestureAction.HistoryBack;
    }

    private void ProcessLift(IReadOnlyList<TouchContact> contacts, GestureBinding tap, long now)
    {
        var twoFingers = _initialContacts.Length == 2;
        if (now - _startedAt > (twoFingers ? TwoFingerMotionMs : TapDurationMs) || now - _firstLiftAt > TapLiftMs ||
            contacts.Count >= _initialContacts.Length || !ContainsFingers(_initialContacts, contacts) ||
            (!twoFingers && !IsActionable(tap)))
        {
            _lastTwoFingerTap = null;
            IgnoreUntilLift();
            return;
        }

        RecordFingerTravel(contacts);
        if (!twoFingers && _maximumFingerTravel > TapTravelMm)
        {
            IgnoreUntilLift();
        }
        else if (contacts.Count == 0)
        {
            _phase = Phase.Idle;
            if (twoFingers)
                FinishTwoFingerGesture(now);
            else
                RunAction(tap);
        }
    }

    private void FinishTwoFingerGesture(long now)
    {
        if (_twoFingerMotion != GestureAction.None)
        {
            _lastTwoFingerTap = null;
            RunAction(new GestureBinding(_twoFingerMotion));
            return;
        }

        if (_maximumFingerTravel > TapTravelMm || now - _startedAt > TapDurationMs)
        {
            _lastTwoFingerTap = null;
            return;
        }

        var foreground = WindowActions.ForegroundWindow;
        var lastTap = _lastTwoFingerTap;
        if (foreground != 0 && lastTap is { } previous && _startedAt - previous.Time <= DoubleTapGapMs &&
            previous.Device == _deviceHandle && previous.Window == foreground &&
            Distance(_origin.X - previous.Center.X, _origin.Y - previous.Center.Y) <= 12)
        {
            _lastTwoFingerTap = null;
            RunAction(new GestureBinding(GestureAction.SmartZoom));
        }
        else
        {
            _lastTwoFingerTap = (now, _deviceHandle, foreground, _origin);
        }
    }

    private void ProcessDrag(IReadOnlyList<TouchContact> contacts, AppSettings settings, long now)
    {
        if (contacts.Count == 4 && _initialContacts.Length == 3 && ContainsFingers(contacts, _initialContacts))
        {
            _strayFourthAt ??= now;
            contacts = KeepOriginalFingers(contacts);
        }
        else
        {
            _strayFourthAt = null;
        }

        if (contacts.Count > _initialContacts.Length)
        {
            RequestButtonRelease();
            IgnoreUntilLift();
            return;
        }

        if (contacts.Count < _initialContacts.Length)
        {
            _releaseAt ??= now + settings.ReleaseDelayMs;
            MaintainInput(now);
            return;
        }

        var center = Center(contacts);
        if (_releaseAt.HasValue || !ContainsFingers(_initialContacts, contacts))
        {
            // A finger returned or was replaced. Resume from the new center without a jump.
            _releaseAt = null;
            _initialContacts = contacts.ToArray();
            _lastCursorRead = null;
            _dragAcceleration.Reset(center, Stopwatch.GetTimestamp());
        }
        else
        {
            MoveCursor(center.X - _previous.X, center.Y - _previous.Y, DragGain(center, settings), now);
        }
        _previous = center;
    }

    private void MaintainInput(long now)
    {
        if (_releaseRequested)
            ReleaseButton();
        ReleaseKeys();

        var strayFourthExpired = _strayFourthAt is { } start && now - start >= StrayFourthGraceMs;
        if (_phase == Phase.Dragging && (_releaseAt <= now || strayFourthExpired || now - _lastFrameAt >= LostFramesMs))
        {
            RequestButtonRelease();
            IgnoreUntilLift();
        }
        else if (_phase is Phase.Tracking or Phase.Lifting && (strayFourthExpired || now - _lastFrameAt >= LostFramesMs))
        {
            IgnoreUntilLift();
        }
    }

    private void IgnoreUntilLift()
    {
        _strayFourthAt = null;
        _threeBeforeFour = null;
        _lastTwoFingerTap = null;
        _phase = _lastCount == 0 ? Phase.Idle : Phase.Ignoring;
    }

    private TouchContact[] KeepOriginalFingers(IReadOnlyList<TouchContact> contacts) =>
        contacts.Where(finger => IndexOfFinger(_initialContacts, finger.Id) >= 0).ToArray();

    private PointF Center(IReadOnlyList<TouchContact> contacts)
    {
        double x = 0;
        double y = 0;
        foreach (var contact in contacts)
        {
            x += contact.X;
            y += contact.Y;
        }
        return new PointF((float)(x * _width / contacts.Count), (float)(y * _height / contacts.Count));
    }

    private double Spread(IReadOnlyList<TouchContact> contacts, PointF center)
    {
        double sumSquares = 0;
        foreach (var contact in contacts)
        {
            var dx = contact.X * _width - center.X;
            var dy = contact.Y * _height - center.Y;
            sumSquares += dx * dx + dy * dy;
        }

        return Math.Sqrt(sumSquares / contacts.Count);
    }

    private double TwoFingerTwist(IReadOnlyList<TouchContact> contacts)
    {
        var first = contacts[IndexOfFinger(contacts, _initialContacts[0].Id)];
        var second = contacts[IndexOfFinger(contacts, _initialContacts[1].Id)];
        var initialAngle = Math.Atan2((_initialContacts[1].Y - _initialContacts[0].Y) * _height,
            (_initialContacts[1].X - _initialContacts[0].X) * _width);
        var angle = Math.Atan2((second.Y - first.Y) * _height, (second.X - first.X) * _width);
        return Math.IEEERemainder(angle - initialAngle, Math.Tau);
    }

    private bool IsParallelSwipe(IReadOnlyList<TouchContact> contacts, double distance, bool horizontal)
    {
        var direction = Math.Sign(distance);
        var minimum = Math.Abs(distance) * 0.35;
        var matchingFingers = 0;
        foreach (var finger in contacts)
        {
            var start = _initialContacts[IndexOfFinger(_initialContacts, finger.Id)];
            var travel = horizontal ? (finger.X - start.X) * _width : (finger.Y - start.Y) * _height;
            if (travel * direction >= minimum)
                matchingFingers++;
        }

        return matchingFingers * 4 >= contacts.Count * 3;
    }

    private bool IsDirectionalSwipe(IReadOnlyList<TouchContact> contacts, double distance, bool horizontal, bool hasPinch)
    {
        if (contacts.Count != 4)
            return !hasPinch || IsParallelSwipe(contacts, distance, horizontal);

        var direction = Math.Sign(distance);
        var minimum = Math.Max(2, Math.Abs(distance) * 0.45);
        foreach (var finger in contacts)
        {
            var start = _initialContacts[IndexOfFinger(_initialContacts, finger.Id)];
            var x = (finger.X - start.X) * _width;
            var y = (finger.Y - start.Y) * _height;
            var along = (horizontal ? x : y) * direction;
            var across = Math.Abs(horizontal ? y : x);
            if (along < minimum || across > Math.Max(3, along * 0.8))
                return false;
        }

        return true;
    }

    private static double Distance(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static bool IsActionable(GestureBinding? binding) =>
        binding is { Action: not (GestureAction.None or GestureAction.LeftDrag) };

    private static bool ContainsFingers(IReadOnlyList<TouchContact> contacts, IReadOnlyList<TouchContact> required)
    {
        foreach (var finger in required)
        {
            if (IndexOfFinger(contacts, finger.Id) < 0)
                return false;
        }

        return true;
    }

    private static int IndexOfFinger(IReadOnlyList<TouchContact> contacts, int id)
    {
        for (var i = 0; i < contacts.Count; i++)
        {
            if (contacts[i].Id == id)
                return i;
        }

        return -1;
    }

    private void RecordFingerTravel(IReadOnlyList<TouchContact> contacts)
    {
        foreach (var contact in contacts)
        {
            var initial = _initialContacts[IndexOfFinger(_initialContacts, contact.Id)];
            var dx = (contact.X - initial.X) * _width;
            var dy = (contact.Y - initial.Y) * _height;
            _maximumFingerTravel = Math.Max(_maximumFingerTravel, Math.Sqrt(dx * dx + dy * dy));
        }
    }

    private bool TryHoldPrimaryButton()
    {
        if (_buttonUp != 0)
            return false;

        // Respect the logical primary button when Windows is configured for a left-handed mouse.
        var swapped = Native.GetSystemMetrics(23) != 0; // SM_SWAPBUTTON
        if (IsKeyDown(swapped ? 2 : 1))
            return false;

        if (!Native.Send(Input.Mouse(swapped ? Native.RightDown : Native.LeftDown)))
        {
            ShowInputError();
            return false;
        }

        _buttonUp = swapped ? Native.RightUp : Native.LeftUp;
        return true;
    }

    private void RequestButtonRelease()
    {
        _releaseAt = null;
        if (_buttonUp != 0)
        {
            _releaseRequested = true;
            ReleaseButton();
        }
    }

    private void ReleaseButton()
    {
        if (Native.Send(Input.Mouse(_buttonUp)))
        {
            _buttonUp = 0;
            _releaseRequested = false;
            ShowStatus("拖动已结束");
        }
        else
        {
            ShowInputError();
        }
    }

    private double DragGain(PointF center, AppSettings settings) => settings.DragAccelerationEnabled
        ? settings.DragSpeed * _dragAcceleration.GetGain(center, Stopwatch.GetTimestamp())
        : settings.DragSpeed;

    private void MoveCursor(double dx, double dy, double gain, long now)
    {
        _remainderX += dx * gain * PixelsPerMillimeter;
        _remainderY += dy * gain * PixelsPerMillimeter;
        var x = (int)Math.Round(_remainderX);
        var y = (int)Math.Round(_remainderY);
        if ((x == 0 && y == 0) || !Native.GetPhysicalCursorPos(out var cursor))
            return;

        var desktop = SystemInformation.VirtualScreen;
        if (desktop.IsEmpty)
            return;

        // Several HID reports can arrive together, before Windows dispatches the previous move.
        var position = _lastCursorRead == cursor && now - _cursorSentAt < 12 ? _cursorTarget : cursor;
        var target = new Point(Math.Clamp(position.X + x, desktop.Left, desktop.Right - 1),
            Math.Clamp(position.Y + y, desktop.Top, desktop.Bottom - 1));
        _remainderX -= x;
        _remainderY -= y;
        if (target == position)
            return;

        const uint absoluteMove = Native.Move | Native.VirtualDesktop | Native.Absolute;
        var absoluteX = (int)((target.X - desktop.Left + 0.5) * 65536 / desktop.Width);
        var absoluteY = (int)((target.Y - desktop.Top + 0.5) * 65536 / desktop.Height);
        if (Native.Send(Input.Mouse(absoluteMove, absoluteX, absoluteY)))
        {
            _lastCursorRead = cursor;
            _cursorTarget = target;
            _cursorSentAt = now;
        }
        else
        {
            ShowInputError();
        }
    }

    private void RunAction(GestureBinding? binding)
    {
        if (binding is null)
            return;

        var action = IsTaskViewShortcut(binding) ? GestureAction.TaskView : binding.Action;
        if (PauseTaskView && action == GestureAction.TaskView)
            return;

        switch (action)
        {
            case GestureAction.Shortcut:
                if (binding.Keys is { Length: > 0 } keys && RunShortcut(keys))
                {
                    ShowStatus("已执行快捷键");
                    ActionTriggered?.Invoke(action);
                }
                break;
            case GestureAction.TaskView:
                var win = binding.Keys is { } taskViewKeys && taskViewKeys.Contains((int)Keys.RWin) ? Keys.RWin : Keys.LWin;
                if (!IsKeyDown((int)Keys.Tab))
                    SendAction(action, "已发送任务视图快捷键", win, Keys.Tab);
                break;
            case GestureAction.AppWindows:
                ShowStatus(_appWindows.Open());
                break;
            case GestureAction.DesktopPrevious:
                SendAction(action, "已发送左侧桌面快捷键", Keys.LWin, Keys.ControlKey, Keys.Left);
                break;
            case GestureAction.DesktopNext:
                SendAction(action, "已发送右侧桌面快捷键", Keys.LWin, Keys.ControlKey, Keys.Right);
                break;
            case GestureAction.ShowDesktop:
                SendAction(action, "已发送显示桌面快捷键", Keys.LWin, Keys.D);
                break;
            case GestureAction.OpenApps:
                SendAction(action, "已发送开始菜单快捷键", Keys.LWin);
                break;
            case GestureAction.Notifications:
                SendAction(action, "已发送通知中心快捷键", Keys.LWin, Environment.OSVersion.Version.Build >= 22000 ? Keys.N : Keys.A);
                break;
            case GestureAction.Search:
                SendAction(action, "已发送 Windows 搜索快捷键", Keys.LWin, Keys.S);
                break;
            case GestureAction.SwitchApps:
                if (!IsKeyDown((int)Keys.Tab))
                    SendAction(action, "已发送切换应用快捷键", Keys.Menu, Keys.Tab);
                break;
            case GestureAction.HistoryBack:
                SendAction(action, "已发送后退快捷键", Keys.Menu, Keys.Left);
                break;
            case GestureAction.HistoryForward:
                SendAction(action, "已发送前进快捷键", Keys.Menu, Keys.Right);
                break;
            case GestureAction.SmartZoom:
                ToggleSmartZoom();
                break;
            case GestureAction.RotateClockwise:
            case GestureAction.RotateCounterclockwise:
                if (WindowActions.SupportsPdfRotation(WindowActions.ForegroundWindow))
                    SendAction(action, "已发送 PDF 旋转快捷键", Keys.ControlKey,
                        binding.Action == GestureAction.RotateClockwise ? Keys.OemCloseBrackets : Keys.OemOpenBrackets);
                break;
        }
    }

    private static bool IsTaskViewShortcut(GestureBinding binding) =>
        binding is { Action: GestureAction.Shortcut, Keys.Length: 2 } && binding.Keys.Contains((int)Keys.Tab) &&
        (binding.Keys.Contains((int)Keys.LWin) || binding.Keys.Contains((int)Keys.RWin));

    private void ToggleSmartZoom()
    {
        var window = WindowActions.ForegroundWindow;
        if (window == 0)
            return;

        var zoomOut = window == _zoomedWindow;
        var key = zoomOut ? Keys.OemMinus : Keys.Oemplus;
        if (RunShortcut([(int)Keys.ControlKey, (int)key]))
        {
            _zoomedWindow = zoomOut ? 0 : window;
            ShowStatus(zoomOut ? "已发送缩小快捷键" : "已发送放大快捷键");
            ActionTriggered?.Invoke(GestureAction.SmartZoom);
        }
    }

    private void SendAction(GestureAction action, string status, params Keys[] keys)
    {
        if (RunShortcut(keys.Select(key => (int)key)))
        {
            ShowStatus(status);
            ActionTriggered?.Invoke(action);
        }
    }

    private bool RunShortcut(IEnumerable<int> shortcut)
    {
        if (_keysToRelease.Count != 0)
            return false;

        var keys = shortcut.Distinct().Where(key => !IsKeyDown(key)).ToArray();
        if (keys.Length == 0)
            return false;

        var inputs = new Input[keys.Length * 2];
        for (var i = 0; i < keys.Length; i++)
        {
            inputs[i] = Input.Key(keys[i], released: false);
            inputs[inputs.Length - i - 1] = Input.Key(keys[i], released: true);
        }

        var sent = Native.Send(inputs);
        if (sent == inputs.Length)
            return true;

        var heldKeys = Math.Min(sent, inputs.Length - sent);
        for (var i = heldKeys - 1; i >= 0; i--)
            _keysToRelease.Add(keys[i]);
        ReleaseKeys();
        ShowInputError();
        return false;
    }

    private void ReleaseKeys()
    {
        if (_keysToRelease.Count == 0)
            return;

        var releases = _keysToRelease.Select(key => Input.Key(key, released: true)).ToArray();
        var sent = Native.Send(releases);
        _keysToRelease.RemoveRange(0, sent);
    }

    private static bool IsKeyDown(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

    private void ShowInputError() => ShowStatus("Windows 未接收输入，当前窗口可能以更高权限运行。");

    private void ShowStatus(string text)
    {
        if (text == _lastStatus)
            return;

        _lastStatus = text;
        StatusChanged?.Invoke(text);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;

        internal static Input Mouse(uint flags, int x = 0, int y = 0) => new()
        {
            Type = 0,
            Data = new InputData { Mouse = new MouseInput { X = x, Y = y, Flags = flags } }
        };

        internal static Input Key(int key, bool released) => new()
        {
            Type = 1,
            Data = new InputData
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = (ushort)key,
                    Flags = (released ? 2u : 0) | (IsExtendedKey(key) ? 1u : 0)
                }
            }
        };

        private static bool IsExtendedKey(int key) => key is
            0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2C or 0x2D or 0x2E or
            0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5 or >= 0xA6 and <= 0xB7;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal MouseInput Mouse;
        [FieldOffset(0)] internal KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X;
        internal int Y;
        internal uint WheelData;
        internal uint Flags;
        internal uint Timestamp;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort VirtualKey;
        internal ushort ScanCode;
        internal uint Flags;
        internal uint Timestamp;
        internal nuint ExtraInfo;
    }

    private static class Native
    {
        internal const uint Move = 0x01;
        internal const uint LeftDown = 0x02;
        internal const uint LeftUp = 0x04;
        internal const uint RightDown = 0x08;
        internal const uint RightUp = 0x10;
        internal const uint VirtualDesktop = 0x4000;
        internal const uint Absolute = 0x8000;
        private static readonly int InputSize = Marshal.SizeOf<Input>();

        internal static bool Send(Input input) => SendInput(1, ref input, InputSize) == 1;
        internal static int Send(Input[] inputs) => (int)SendInput((uint)inputs.Length, inputs, InputSize);

        [DllImport("user32.dll")]
        internal static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetPhysicalCursorPos(out Point point);

        [DllImport("user32.dll")]
        private static extern uint SendInput(uint count, ref Input inputs, int size);

        [DllImport("user32.dll")]
        private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
    }
}
