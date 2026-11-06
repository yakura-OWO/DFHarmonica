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

    private readonly Func<ClockSnapshot> _clock;
    private readonly MidiOut? _out;
    private readonly Action<int>? _sink; // 測試用：取代實際的 MIDI 裝置
    private readonly Thread? _thread;
    private readonly object _lock = new();
    private readonly int[] _channelVolume = new int[16];
    private volatile bool _running = true;
    private volatile bool _dirty = true;
    private volatile bool _volumeDirty;

    private List<MidiChannelEvent> _events = new();
    private (int Track, int Channel)? _melody;
    private int _transpose;
    private MusicMode _mode = MusicMode.Accompaniment;
    private double _volume = 0.7;

    public string? DeviceName { get; }

    /// <summary>除了旋律聲部之外是否還有其他音符可以當伴奏。</summary>
    public bool HasAccompaniment { get; private set; }

    /// <summary>實際使用的模式：沒有伴奏時，「只播伴奏」自動改成「全部聲部」。</summary>
    public MusicMode EffectiveMode =>
        _mode == MusicMode.Accompaniment && !HasAccompaniment ? MusicMode.All : _mode;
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
        lock (_lock)
        {
            _events = song?.Events ?? new List<MidiChannelEvent>();
            _melody = melody == null ? null : (melody.TrackIndex, melody.Channel);
            _transpose = transpose;
            var m = _melody;
            HasAccompaniment = _events.Any(e => e.IsNoteOn && (e.TrackIndex, e.Channel) != m);
        }
        _dirty = true;
    }

    public MusicMode Mode
    {
        get => _mode;
        set { _mode = value; _dirty = true; }
    }

    /// <summary>0~1</summary>
    public double Volume
    {
        get => _volume;
        set { _volume = Math.Clamp(value, 0, 1); _volumeDirty = true; }
    }

    private void Run()
    {
        TimeBeginPeriod(1);
        try
        {
            int index = 0, generation = -1;
            bool sounding = false;
            List<MidiChannelEvent> events = _events;

            while (_running)
            {
                var snap = _clock();
                double now = snap.Now();

                if (_dirty || snap.Generation != generation || !ReferenceEquals(events, _events))
                {
                    // 重新定位：關掉所有音，補送目前位置之前的音色與控制器設定
                    _dirty = false;
                    generation = snap.Generation;
                    lock (_lock) events = _events;
                    AllNotesOff();
                    index = Chase(events, now);
                    sounding = false;
                }
                if (_volumeDirty)
                {
                    // 只重送各聲道音量，不打斷正在響的音
                    _volumeDirty = false;
                    for (int ch = 0; ch < 16; ch++)
                        Raw(0xB0 | ch, 7, Scaled(_channelVolume[ch]));
                }

                if (snap.Rate == 0 || EffectiveMode == MusicMode.Off)
                {
                    // 暫停、倒數或跟練等待：配樂跟著停
                    if (sounding) AllNotesOff();
                    sounding = false;
                }
                else
                {
                    sounding = true;
                    // 跟練時，和等待中的音同一時刻的配樂要等玩家按下後才一起響
                    while (index < events.Count && events[index].Time <= now && events[index].Time < snap.Limit)
                        Send(events[index++]);
                }
                Thread.Sleep(1);
            }
        }
        finally
        {
            AllNotesOff();
            TimeEndPeriod(1);
        }
    }

    /// <summary>送出位置之前的非音符事件（音色、音量、踏板等），回傳第一個未播放事件的索引。</summary>
    private int Chase(List<MidiChannelEvent> events, double now)
    {
        Array.Fill(_channelVolume, 100);
        for (int ch = 0; ch < 16; ch++)
            Raw(0xB0 | ch, 7, Scaled(100));
        int i = 0;
        for (; i < events.Count && events[i].Time < now; i++)
        {
            if (events[i].Kind is not (0x80 or 0x90 or 0xA0))
                Send(events[i]);
        }
        return i;
    }

    private void Send(MidiChannelEvent e)
    {
        int ch = e.Channel;
        if (e.Kind is 0x80 or 0x90 or 0xA0)
        {
            if (!ShouldPlay(e.TrackIndex, ch)) return;
            int pitch = ch == DrumChannel ? e.Data1 : e.Data1 + _transpose;
            if (pitch is < 0 or > 127) return;
            Raw(e.Status, pitch, e.Data2);
            return;
        }
        if (e.Kind == 0xB0 && e.Data1 == 7)
        {
            _channelVolume[ch] = e.Data2;
            Raw(e.Status, 7, Scaled(e.Data2));
            return;
        }
        Raw(e.Status, e.Data1, e.Data2);
    }

    private bool ShouldPlay(int track, int channel) => EffectiveMode switch
    {
        MusicMode.All => true,
        MusicMode.Accompaniment => _melody != (track, channel),
        MusicMode.Melody => _melody == (track, channel),
        _ => false,
    };

    private int Scaled(int value) => (int)Math.Round(value * _volume);

    private void AllNotesOff()
    {
        for (int ch = 0; ch < 16; ch++)
        {
            Raw(0xB0 | ch, 64, 0);   // 放開延音踏板
            Raw(0xB0 | ch, 123, 0);  // 所有音符關閉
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
        _thread?.Join(500);
        _out?.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint ms);

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint ms);
}
