using DFHarmonica.Core;
using NAudio;
using NAudio.Midi;

namespace DFHarmonica.Audio;

public enum MusicMode { Off, All, Accompaniment, Melody }

/// <summary>
/// 用 Windows 內建的 MIDI 合成器播放同一個 MIDI 檔當配樂。
/// 在獨立執行緒以約 1ms 的間隔跟著 <see cref="PlaybackEngine"/> 的時鐘送出事件，
/// 所以調速、移調、暫停與跟練等待都會和瀑布一致。
/// </summary>
public sealed class MusicPlayer : IDisposable
{
    private const int DrumChannel = 9;
    private const int Channels = 16;

    /// <summary>時鐘倒退超過這個秒數（譜面秒）就視為不連續，重新定位。</summary>
    private const double RewindTolerance = 0.05;

    /// <summary>時鐘超過這麼久（實際秒）沒有更新，就先把聲音停掉，等它恢復再接著播。</summary>
    private const double StallSilenceSeconds = 0.5;

    /// <summary>
    /// 播放設定的不可變快照。介面執行緒每次變更都換一個新的物件，
    /// 配樂執行緒每輪只讀一次，所以不會讀到改到一半的組合。
    /// </summary>
    private sealed record Config(
        List<MidiChannelEvent> Events, (int Track, int Channel)? Melody, int Transpose, MusicMode Mode, bool HasAccompaniment)
    {
        /// <summary>沒有伴奏時，「只播伴奏」自動改成「全部聲部」。</summary>
        public MusicMode EffectiveMode => Mode == MusicMode.Accompaniment && !HasAccompaniment ? MusicMode.All : Mode;

        public bool ShouldPlay(int track, int channel) => EffectiveMode switch
        {
            MusicMode.All => true,
            MusicMode.Accompaniment => Melody != (track, channel),
            MusicMode.Melody => Melody == (track, channel),
            _ => false,
        };
    }

    private readonly Func<ClockSnapshot> _clock;
    private readonly MidiOut? _out;
    private readonly Action<int>? _sink; // 測試用：取代實際的 MIDI 裝置
    private readonly Thread? _thread;
    private readonly object _lock = new();
    private volatile bool _running = true;
    private volatile bool _volumeDirty;
    private volatile float _volume = 0.7f;
    private volatile Config _config = new(new List<MidiChannelEvent>(), null, 0, MusicMode.Accompaniment, false);

    // 以下狀態只有配樂執行緒會碰
    private readonly int[] _channelVolume = new int[Channels];
    private readonly int[] _pedal = new int[Channels];
    /// <summary>
    /// 裝置上應該正在響的音，只記錄通過聲部過濾、真的會送出去的音。
    /// KeyDown 為 false 代表鍵已放開、靠延音踏板維持。
    /// 範圍：同一聲道、同一音高只記一個音（重疊的同音視為重新觸發），
    /// 也不追蹤選擇性延音踏板（CC66）鎖住的音；這兩種情況在暫停或跳轉後不會完整還原。
    /// </summary>
    private readonly Dictionary<(int Channel, int Pitch), (MidiChannelEvent On, bool KeyDown)> _notes = new();

    public string? DeviceName { get; }

    /// <summary>除了旋律聲部之外是否還有其他音符可以當伴奏。</summary>
    public bool HasAccompaniment => _config.HasAccompaniment;

    /// <summary>實際使用的模式：沒有伴奏時，「只播伴奏」自動改成「全部聲部」。</summary>
    public MusicMode EffectiveMode => _config.EffectiveMode;

    public bool Available => _out != null || _sink != null;

    /// <summary>測試用：把 MIDI 訊息送到 <paramref name="sink"/>，不開實際裝置。</summary>
    public MusicPlayer(Func<ClockSnapshot> clock, Action<int> sink)
    {
        _clock = clock;
        _sink = sink;
        DeviceName = "test";
        _thread = new Thread(Run) { IsBackground = true, Name = "MusicPlayer" };
        _thread.Start();
    }

    public MusicPlayer(Func<ClockSnapshot> clock)
    {
        _clock = clock;
        try
        {
            int device = -1;
            for (int i = 0; i < MidiOut.NumberOfDevices; i++)
            {
                var name = MidiOut.DeviceInfo(i).ProductName;
                if (device < 0 || name.Contains("GS Wavetable", StringComparison.OrdinalIgnoreCase))
                {
                    device = i;
                    DeviceName = name;
                }
            }
            if (device >= 0) _out = new MidiOut(device);
        }
        catch (MmException)
        {
            _out = null;
        }

        if (_out != null)
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "MusicPlayer", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    /// <summary>換曲、換聲部或移調時呼叫。</summary>
    public void Load(MidiSong? song, MidiVoice? melody, int transpose)
    {
        var events = song?.Events ?? new List<MidiChannelEvent>();
        (int, int)? m = melody == null ? null : (melody.TrackIndex, melody.Channel);
        bool hasAccompaniment = events.Any(e => e.IsNoteOn && (e.TrackIndex, e.Channel) != m);
        lock (_lock)
            _config = _config with { Events = events, Melody = m, Transpose = transpose, HasAccompaniment = hasAccompaniment };
    }

    public MusicMode Mode
    {
        get => _config.Mode;
        set
        {
            lock (_lock)
                if (_config.Mode != value) _config = _config with { Mode = value };
        }
    }

    /// <summary>0~1</summary>
    public double Volume
    {
        get => _volume;
        set { _volume = (float)Math.Clamp(value, 0, 1); _volumeDirty = true; }
    }

    private void Run()
    {
        TimeBeginPeriod(1);
        try
        {
            Config? cfg = null;
            int index = 0, generation = -1;
            double position = 0;
            bool sounding = false;

            while (_running)
            {
                var snap = _clock();
                double now = snap.Now();
                var current = _config;

                if (!ReferenceEquals(cfg, current) || snap.Generation != generation || now < position - RewindTolerance)
                {
                    // 換曲、改設定、跳轉或時間不連續：重設聲道，再還原目前位置應有的狀態
                    cfg = current;
                    generation = snap.Generation;
                    index = Relocate(cfg, now);
                    sounding = false;
                }
                position = now;

                if (_volumeDirty)
                {
                    // 只重送各聲道音量，不打斷正在響的音
                    _volumeDirty = false;
                    for (int ch = 0; ch < Channels; ch++)
                        Raw(0xB0 | ch, 7, Scaled(_channelVolume[ch]));
                }

                bool moving = snap.Rate != 0 && snap.Age < StallSilenceSeconds && cfg.EffectiveMode != MusicMode.Off;
                if (!moving)
                {
                    // 暫停、倒數、跟練等待或畫面卡住：配樂跟著停
                    if (sounding) Silence();
                    sounding = false;
                }
                else
                {
                    if (!sounding) ResumeHeldNotes(cfg);
                    sounding = true;
                    // 跟練時，和等待中的音同一時刻的配樂要等玩家按下後才一起響
                    var events = cfg.Events;
                    while (index < events.Count && events[index].Time <= now && events[index].Time < snap.Limit)
                        Play(cfg, events[index++]);
                }
                Thread.Sleep(moving ? 1 : 10); // 沒在播的時候不需要每毫秒醒來一次
            }
        }
        finally
        {
            Silence();
            TimeEndPeriod(1);
        }
    }

    /// <summary>
    /// 把所有聲道重設成已知的初始狀態，再套用 <paramref name="now"/> 之前的設定，
    /// 並記下此刻應該還按著的音（先不發聲）。回傳第一個尚未播放事件的索引。
    /// </summary>
    private int Relocate(Config cfg, double now)
    {
        ResetChannels();
        _notes.Clear();

        // 連續變化的控制器、滑音只需要最後的值，逐一重送會在跳轉時塞進大量訊息
        var lastControl = new Dictionary<(int Channel, int Controller), MidiChannelEvent>();
        var lastBend = new MidiChannelEvent?[Channels];
        var lastPressure = new MidiChannelEvent?[Channels];

        var events = cfg.Events;
        int i = 0;
        for (; i < events.Count && events[i].Time < now; i++)
        {
            var e = events[i];
            int ch = e.Channel;
            TrackState(cfg, e);
            switch (e.Kind)
            {
                case 0x80 or 0x90 or 0xA0: break; // 音符由 _notes 記錄，這裡不發聲
                case 0xE0: lastBend[ch] = e; break;
                case 0xD0: lastPressure[ch] = e; break;
                case 0xB0 when e.Data1 == 121:
                    // 重設控制器：之前記下的滑音、壓力與會被重設的控制器都作廢，
                    // 否則稍後補送「最後的值」會把重設前的狀態帶回來
                    lastBend[ch] = null;
                    lastPressure[ch] = null;
                    foreach (var key in lastControl.Keys.Where(k => k.Channel == ch && !SurvivesReset(k.Controller)).ToList())
                        lastControl.Remove(key);
                    Control(e);
                    Raw(0xE0 | ch, 0, 64);
                    break;
                case 0xB0 when e.Data1 >= 120: break; // 全部關閉類訊息只影響音符，已由 TrackState 處理
                case 0xB0 when !IsOrderSensitive(e.Data1): lastControl[(ch, e.Data1)] = e; break;
                default: Control(e); break; // 音色、音色庫與 RPN/NRPN 要照原本的順序
            }
        }
        foreach (var e in lastControl.Values) Control(e);
        for (int ch = 0; ch < Channels; ch++)
        {
            if (lastBend[ch] is { } bend) Control(bend);
            if (lastPressure[ch] is { } pressure) Control(pressure);
        }
        return i;
    }

    /// <summary>「重設控制器」（CC121）不會動到的控制器：音量、左右、音色類與效果量。</summary>
    private static bool SurvivesReset(int controller) =>
        controller is 7 or 10 or (>= 70 and <= 79) or (>= 91 and <= 95);

    /// <summary>音色庫選擇與 RPN/NRPN 資料輸入：值的意義取決於前後順序，不能只留最後一個。</summary>
    private static bool IsOrderSensitive(int controller) => controller is 0 or 32 or 6 or 38 or (>= 96 and <= 101);

    private void ResetChannels()
    {
        for (int ch = 0; ch < Channels; ch++)
        {
            Raw(0xB0 | ch, 120, 0);            // 所有聲音關閉（含餘音）
            Raw(0xB0 | ch, 121, 0);            // 重設控制器
            Raw(0xB0 | ch, 64, 0);             // 延音踏板放開
            Raw(0xB0 | ch, 1, 0);              // 顫音
            Raw(0xB0 | ch, 10, 64);            // 左右置中
            Raw(0xB0 | ch, 11, 127);           // 表情
            Raw(0xB0 | ch, 7, Scaled(100));    // 音量
            Raw(0xB0 | ch, 0, 0);              // 音色庫
            Raw(0xB0 | ch, 32, 0);
            Raw(0xC0 | ch, 0, 0);              // 音色
            Raw(0xE0 | ch, 0, 64);             // 滑音歸零
            Raw(0xB0 | ch, 101, 0);            // 滑音範圍還原成 ±2 半音
            Raw(0xB0 | ch, 100, 0);
            Raw(0xB0 | ch, 6, 2);
            Raw(0xB0 | ch, 38, 0);
            Raw(0xB0 | ch, 101, 127);
            Raw(0xB0 | ch, 100, 127);
            _channelVolume[ch] = 100;
            _pedal[ch] = 0;
        }
    }

    /// <summary>播放一個事件，並更新「應該正在響的音」。</summary>
    private void Play(Config cfg, MidiChannelEvent e)
    {
        TrackState(cfg, e);
        if (e.Kind is 0x80 or 0x90 or 0xA0) EmitNote(cfg, e);
        else Control(e);
    }

    /// <summary>
    /// 依事件更新 <see cref="_notes"/> 與踏板狀態。即時播放與重新定位共用同一套規則，
    /// 兩邊對「現在有哪些音在響」的認知才會一致。
    /// </summary>
    private void TrackState(Config cfg, MidiChannelEvent e)
    {
        int ch = e.Channel;
        switch (e.Kind)
        {
            case 0x90 when e.Data2 > 0:
                if (Audible(cfg, e)) _notes[(ch, e.Data1)] = (e, true);
                break;
            case 0x80 or 0x90:
                // 被過濾掉的聲部沒有送到裝置，不能讓它的放鍵影響正在播放的聲部
                if (Audible(cfg, e)) ReleaseKey((ch, e.Data1));
                break;
            case 0xB0:
                switch (e.Data1)
                {
                    case 64: // 延音踏板
                        _pedal[ch] = e.Data2;
                        if (e.Data2 < 64) DropSustained(ch);
                        break;
                    case 120: // 所有聲音關閉
                        foreach (var key in _notes.Keys.Where(k => k.Channel == ch).ToList()) _notes.Remove(key);
                        break;
                    case 121: // 重設控制器：踏板放開
                        _pedal[ch] = 0;
                        DropSustained(ch);
                        break;
                    case >= 123: // 所有音符關閉（124–127 的模式切換也有同樣效果）
                        foreach (var key in _notes.Keys.Where(k => k.Channel == ch).ToList()) ReleaseKey(key);
                        break;
                }
                break;
        }
    }

    /// <summary>放開一個鍵：踏板踩著時音會繼續響，否則結束。</summary>
    private void ReleaseKey((int Channel, int Pitch) key)
    {
        if (!_notes.TryGetValue(key, out var note)) return;
        if (_pedal[key.Channel] >= 64) _notes[key] = (note.On, false);
        else _notes.Remove(key);
    }

    /// <summary>踏板放開：只靠踏板維持的音結束。</summary>
    private void DropSustained(int ch)
    {
        foreach (var key in _notes.Where(n => n.Key.Channel == ch && !n.Value.KeyDown).Select(n => n.Key).ToList())
            _notes.Remove(key);
    }

    /// <summary>這個音符事件會不會真的送到裝置（通過聲部過濾，移調後仍在範圍內）。</summary>
    private static bool Audible(Config cfg, MidiChannelEvent e) =>
        cfg.ShouldPlay(e.TrackIndex, e.Channel) && SentPitch(cfg, e) is >= 0 and <= 127;

    private static int SentPitch(Config cfg, MidiChannelEvent e) =>
        e.Channel == DrumChannel ? e.Data1 : e.Data1 + cfg.Transpose;

    private void EmitNote(Config cfg, MidiChannelEvent e)
    {
        if (Audible(cfg, e)) Raw(e.Status, SentPitch(cfg, e), e.Data2);
    }

    /// <summary>送出音符以外的事件（音色、控制器、滑音等）。</summary>
    private void Control(MidiChannelEvent e)
    {
        if (e.Kind == 0xB0 && e.Data1 == 7)
        {
            _channelVolume[e.Channel] = e.Data2;
            Raw(e.Status, 7, Scaled(e.Data2));
            return;
        }
        Raw(e.Status, e.Data1, e.Data2);
    }

    /// <summary>
    /// 暫停後續播，或跳轉到長音中間：把應該還在響的音重新發出來，否則要等下一個音才有聲音。
    /// 已放鍵、靠踏板維持的音，發聲後立刻補上放鍵，踏板放開時才會正常結束。
    /// 鼓是一次性的聲音，不重發。
    /// </summary>
    private void ResumeHeldNotes(Config cfg)
    {
        for (int ch = 0; ch < Channels; ch++)
            if (_pedal[ch] > 0) Raw(0xB0 | ch, 64, _pedal[ch]);
        foreach (var (key, note) in _notes)
        {
            if (key.Channel == DrumChannel) continue;
            EmitNote(cfg, note.On);
            if (!note.KeyDown) Raw(0x80 | key.Channel, SentPitch(cfg, note.On), 0);
        }
    }

    private int Scaled(int value) => (int)Math.Round(value * _volume);

    /// <summary>讓所有音停下來；按著的音與踏板狀態仍留著，續播時還原。</summary>
    private void Silence()
    {
        for (int ch = 0; ch < Channels; ch++)
        {
            Raw(0xB0 | ch, 64, 0);   // 放開延音踏板
            Raw(0xB0 | ch, 66, 0);   // 放開選擇性延音踏板
            Raw(0xB0 | ch, 123, 0);  // 所有音符關閉
            Raw(0xB0 | ch, 120, 0);  // 所有聲音關閉：不論還有什麼機制維持著音，暫停時一定靜音
        }
    }

    private void Raw(int status, int d1, int d2)
    {
        try
        {
            int msg = status | (d1 << 8) | (d2 << 16);
            if (_sink != null) _sink(msg);
            else _out?.Send(msg);
        }
        catch (MmException)
        {
            // 裝置被拔除或忙碌時略過
        }
    }

    public void Dispose()
    {
        _running = false;
        // 執行緒還在用裝置時不能釋放；等不到就留給程式結束時由系統回收
        if (_thread == null || _thread.Join(2000))
            _out?.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint ms);

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint ms);
}
