using System.Diagnostics;

namespace DFHarmonica.Core;

/// <summary>
/// 給其他執行緒（配樂）用的時鐘快照：在 <see cref="Timestamp"/> 時譜面時間為 <see cref="SongTime"/>，
/// 之後以 <see cref="Rate"/> 倍速前進，但不超過 <see cref="Limit"/>。<see cref="Generation"/> 改變代表重新開始。
/// </summary>
public readonly record struct ClockSnapshot(double SongTime, long Timestamp, double Rate, double Limit, int Generation)
{
    /// <summary>距離這份快照發布已經過的實際秒數。</summary>
    public double Age => (Stopwatch.GetTimestamp() - Timestamp) / (double)Stopwatch.Frequency;

    /// <summary>
    /// 目前的譜面時間。外推最多 <see cref="PlaybackEngine.MaxFrameSeconds"/>：畫面卡住時譜面每幀也只前進這麼多，
    /// 配樂用同一個上限才不會自己往前跑、和瀑布錯開。
    /// </summary>
    public double Now() =>
        Math.Min(SongTime + Math.Min(Age, PlaybackEngine.MaxFrameSeconds) * Rate, Limit);
}

public enum PlayState { Idle, Countdown, Playing, Paused, Finished }

public enum PressResult { Ignored, Hit, Wrong }

/// <summary>譜面時鐘與判定。跟練模式下，時間會停在下一個音，直到按對為止。</summary>
public sealed class PlaybackEngine
{
    public const double CountdownSeconds = 3.0;

    /// <summary>每幀最多前進的實際秒數；卡頓時不讓音符一口氣跳過。</summary>
    public const double MaxFrameSeconds = 0.1;
    private const double LeadIn = 2.0;      // 第一個音之前的空白（譜面秒）
    private const double EarlyWindow = 0.35; // 跟練模式可以提早按的範圍（譜面秒）
    private const double HitWindow = 0.15;   // 一般模式判定範圍（譜面秒）

    private int _cursor;
    private int _generation;
    private readonly object _snapshotLock = new();
    private ClockSnapshot _snapshot;

    /// <summary>目前的時鐘快照，可從任何執行緒讀取。</summary>
    public ClockSnapshot Snapshot
    {
        get { lock (_snapshotLock) return _snapshot; }
    }

    public IReadOnlyList<ChartNote> Notes { get; private set; } = Array.Empty<ChartNote>();
    public PlayState State { get; private set; } = PlayState.Idle;
    public double SongTime { get; private set; }
    public double CountdownLeft { get; private set; }
    public double Speed { get; set; } = 1.0;

    private bool _followMode;

    /// <summary>讀鍵開啟且選擇跟練時為 true。</summary>
    public bool FollowMode
    {
        get => _followMode;
        set
        {
            if (_followMode == value) return;
            _followMode = value;
            // 播放途中才開啟時，已經過去的音不再等待，否則時間會倒退回第一個沒按到的音
            if (value)
                while (_cursor < Notes.Count && Notes[_cursor].Time < SongTime) _cursor++;
            WaitingNote = null;
            Publish();
        }
    }

    /// <summary>跟練模式下正在等待玩家按下的音。</summary>
    public ChartNote? WaitingNote { get; private set; }

    public double StartTime => (Notes.Count > 0 ? Notes[0].Time : 0) - LeadIn;
    public double EndTime { get; private set; }
    public int HitCount { get; private set; }
    public int PlayableCount { get; private set; }

    public void Load(IReadOnlyList<ChartNote> notes)
    {
        Notes = notes;
        EndTime = notes.Count > 0 ? notes.Max(n => n.End) : 0;
        PlayableCount = notes.Count(n => n.InRange);
        Reset();
    }

    public void Reset()
    {
        foreach (var n in Notes) n.Hit = false;
        HitCount = 0;
        _cursor = 0;
        WaitingNote = null;
        SongTime = StartTime;
        State = PlayState.Idle;
        _generation++;
        Publish();
    }

    /// <summary>更新給配樂執行緒的時鐘快照；暫停、倒數與跟練等待時速率為 0。</summary>
    private void Publish()
    {
        bool moving = State == PlayState.Playing && WaitingNote == null;
        double limit = FollowMode && NextTarget() is { } t ? t.Time : double.PositiveInfinity;
        var snap = new ClockSnapshot(SongTime, Stopwatch.GetTimestamp(), moving ? Speed : 0, limit, _generation);
        lock (_snapshotLock) _snapshot = snap;
    }

    /// <summary>
    /// 跳到指定的譜面時間。之後的音重新變成未按，之前的音不再判定；
    /// 待機或已結束時改成暫停，按開始會倒數後從這裡接著播。
    /// </summary>
    public void Seek(double time)
    {
        if (Notes.Count == 0) return;
        time = Math.Clamp(time, StartTime, EndTime);
        _cursor = 0;
        while (_cursor < Notes.Count && Notes[_cursor].Time < time) _cursor++;
        for (int i = _cursor; i < Notes.Count; i++) Notes[i].Hit = false;
        HitCount = Notes.Take(_cursor).Count(n => n.Hit);
        SongTime = time;
        WaitingNote = null;
        if (State is PlayState.Idle or PlayState.Finished) State = PlayState.Paused;
        _generation++; // 讓配樂從新位置重新定位
        Publish();
    }

    public void TogglePlay()
    {
        switch (State)
        {
            case PlayState.Idle:
            case PlayState.Finished:
                Restart();
                break;
            case PlayState.Playing:
            case PlayState.Countdown:
                State = PlayState.Paused;
                break;
            case PlayState.Paused:
                BeginCountdown();
                break;
        }
    }

    public void Restart()
    {
        if (Notes.Count == 0) return;
        Reset();
        BeginCountdown();
    }

    private void BeginCountdown()
    {
        CountdownLeft = CountdownSeconds;
        State = PlayState.Countdown;
    }

    /// <param name="realDt">實際經過的秒數</param>
    public void Update(double realDt)
    {
        switch (State)
        {
            case PlayState.Countdown:
                CountdownLeft -= realDt;
                if (CountdownLeft <= 0) State = PlayState.Playing;
                break;

            case PlayState.Playing:
                double next = SongTime + realDt * Speed;
                WaitingNote = null;
                if (FollowMode)
                {
                    var target = NextTarget();
                    if (target != null && next >= target.Time)
                    {
                        next = target.Time;
                        WaitingNote = target;
                    }
                }
                SongTime = next;
                // 一般模式不會等人：錯過判定範圍的音不再是「下一個音」，否則判定區的提示會一直停在它上面
                if (!FollowMode)
                    while (_cursor < Notes.Count && Notes[_cursor].Time < SongTime - HitWindow) _cursor++;
                if (WaitingNote == null && SongTime > EndTime + 1.0)
                    State = PlayState.Finished;
                break;
        }
        Publish();
    }

    /// <summary>玩家按下音鍵時呼叫。</summary>
    public PressResult OnLanePressed(int lane, Mods mods)
    {
        if (State != PlayState.Playing) return PressResult.Ignored;

        // 以吹出的音高判定：同一個音的其他按法（例如高音 1 用「右鍵 + Z」）也算對
        int pitch = GameKeyMap.PitchOf(new KeyCombo(lane, mods));

        if (FollowMode)
        {
            var target = NextTarget();
            if (target == null || target.Time - SongTime > EarlyWindow) return PressResult.Ignored;
            if (target.Pitch != pitch) return PressResult.Wrong;
            target.Hit = true;
            HitCount++;
            WaitingNote = null;
            return PressResult.Hit;
        }

        // 游標之前的音不是太早、已按到，就是不在音域內，不必再看
        ChartNote? best = null;
        for (int i = _cursor; i < Notes.Count; i++)
        {
            var n = Notes[i];
            if (n.Time - SongTime > HitWindow) break;
            if (n.Hit || !n.InRange || SongTime - n.Time > HitWindow) continue;
            if (n.Pitch == pitch
                && (best == null || Math.Abs(n.Time - SongTime) < Math.Abs(best.Time - SongTime)))
                best = n;
        }
        if (best == null) return PressResult.Wrong;
        best.Hit = true;
        HitCount++;
        return PressResult.Hit;
    }

    /// <summary>下一個尚未按到、且在可演奏範圍內的音。</summary>
    public ChartNote? NextTarget()
    {
        while (_cursor < Notes.Count && (Notes[_cursor].Hit || !Notes[_cursor].InRange))
            _cursor++;
        return _cursor < Notes.Count ? Notes[_cursor] : null;
    }
}
