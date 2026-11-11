using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DFHarmonica.Audio;

/// <summary>
/// 按鍵音效（類似 osu! 的 hitsound）。用一條低延遲的 WASAPI 輸出，
/// 按鍵時把預先合成好的「趴」聲丟進混音器，連按時可以互相疊加。
/// 輸出只在 <see cref="KeepReady"/> 為 true 時持續運作，其餘時間播完就停。
/// </summary>
public sealed class HitSoundPlayer : IDisposable
{
    private const int SampleRate = 44100;

    private readonly WasapiOut? _output;
    private readonly MixingSampleProvider? _mixer;
    private readonly float[] _clap = SynthesizeClap();

    public bool Available => _output != null;

    /// <summary>0~1</summary>
    public double Volume { get; set; } = 0.7;

    public HitSoundPlayer()
    {
        try
        {
            _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2));
            _output = new WasapiOut(AudioClientShareMode.Shared, true, 20);
            _output.Init(_mixer);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
                                       or ArgumentException)
        {
            _output?.Dispose();
            _output = null;
            _mixer = null;
        }
    }

    /// <summary>
    /// true：輸出持續運作（沒聲音時送靜音），按鍵音效不會有啟動延遲；演奏時使用。
    /// false：沒有聲音要播時輸出自己停下來，不佔用音訊裝置。
    /// </summary>
    public bool KeepReady
    {
        set
        {
            if (_mixer == null) return;
            _mixer.ReadFully = value;
            if (value) Start();
        }
    }

    public void Play()
    {
        if (_mixer == null || Volume <= 0) return;
        _mixer.AddMixerInput(new OneShot(_clap, (float)Volume, _mixer.WaveFormat));
        Start();
    }

    private void Start()
    {
        try
        {
            if (_output!.PlaybackState != PlaybackState.Playing) _output.Play();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // 音訊裝置被拔除或切換時略過這一聲
        }
    }

    public void Dispose() => _output?.Dispose();

    /// <summary>
    /// 合成「趴」：三個極短的噪音爆發（拍手的特徵）加上衰減尾巴，再疊一點低頻讓聲音有厚度。
    /// </summary>
    private static float[] SynthesizeClap()
    {
        int n = (int)(SampleRate * 0.14);
        var buf = new float[n];
        var rng = new Random(7);
        double hp = 0, lpState = 0, prevNoise = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / SampleRate;
            double white = rng.NextDouble() * 2 - 1;
            // 簡單帶通：高通去掉低頻，再低通去掉刺耳的高頻
            hp = 0.85 * (hp + white - prevNoise);
            prevNoise = white;
            lpState += 0.45 * (hp - lpState);
            double noise = lpState;

            double env = 0;
            foreach (double onset in new[] { 0.0, 0.009, 0.018 })
                if (t >= onset) env = Math.Max(env, Math.Exp(-(t - onset) / 0.004));
            if (t >= 0.018) env = Math.Max(env, 0.6 * Math.Exp(-(t - 0.018) / 0.035));

            double body = Math.Sin(2 * Math.PI * 190 * t) * Math.Exp(-t / 0.02) * 0.35;
            buf[i] = (float)(noise * env * 1.6 + body);
        }

        float peak = buf.Max(Math.Abs);
        for (int i = 0; i < n; i++) buf[i] = buf[i] / peak * 0.8f;
        return buf;
    }

    /// <summary>單次播放一段單聲道樣本，輸出成立體聲。</summary>
    private sealed class OneShot(float[] samples, float volume, WaveFormat format) : ISampleProvider
    {
        private int _pos;

        public WaveFormat WaveFormat { get; } = format;

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = Math.Min(count / 2, samples.Length - _pos);
            for (int i = 0; i < frames; i++)
            {
                float v = samples[_pos++] * volume;
                buffer[offset + i * 2] = v;
                buffer[offset + i * 2 + 1] = v;
            }
            return frames * 2;
        }
    }
}
