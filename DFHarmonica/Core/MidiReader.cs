using System.IO;
using System.Text;

namespace DFHarmonica.Core;

public sealed class MidiNote
{
    public int Pitch { get; init; }
    public long StartTick { get; init; }
    public long EndTick { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
}

/// <summary>一個 MIDI 軌道中的一個聲道，視為一個可選擇的「聲部」。</summary>
public sealed class MidiVoice
{
    public string TrackName { get; set; } = "";

    public string Name => TrackName.Length > 0
        ? Loc.T("voice.named", TrackIndex + 1, TrackName, Channel + 1)
        : Loc.T("voice.plain", TrackIndex + 1, Channel + 1);
    public int TrackIndex { get; init; }
    public int Channel { get; init; }
    public bool IsDrum => Channel == 9;
    public List<MidiNote> Notes { get; } = new();

    public override string ToString() =>
        Loc.T(IsDrum ? "voice.itemDrum" : "voice.item", Name, Notes.Count);
}

/// <summary>一個聲道事件（音符、音色、控制器、滑音等），用來播放配樂。</summary>
public readonly record struct MidiChannelEvent(double Time, int TrackIndex, byte Status, byte Data1, byte Data2)
{
    public int Kind => Status & 0xF0;
    public int Channel => Status & 0x0F;
    public bool IsNoteOn => Kind == 0x90 && Data2 > 0;
}

public sealed class MidiSong
{
    public required string FilePath { get; init; }
    public required List<MidiVoice> Voices { get; init; }

    /// <summary>所有聲道事件，依時間排序（同時間的音符關閉排在開啟之前）。</summary>
    public required List<MidiChannelEvent> Events { get; init; }

    public string Title => Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>預設聲部：音符最多的非鼓聲部。</summary>
    public MidiVoice? DefaultVoice =>
        Voices.Where(v => !v.IsDrum).OrderByDescending(v => v.Notes.Count).FirstOrDefault()
        ?? Voices.FirstOrDefault();
}

/// <summary>標準 MIDI 檔（format 0/1）解析器：取出音符做譜面，並保留所有聲道事件做配樂。</summary>
public static class MidiReader
{
    /// <summary>超過這個大小就不讀（一般 MIDI 只有幾十 KB）。</summary>
    private const long MaxFileSize = 16 * 1024 * 1024;

    /// <summary>
    /// 讀取 MIDI。檔案損壞或格式不對時一律丟出 <see cref="InvalidDataException"/>（或不支援時的
    /// <see cref="NotSupportedException"/>），不會讓呼叫端遇到其他意外的例外。
    /// </summary>
    public static MidiSong Load(string path)
    {
        if (new FileInfo(path).Length > MaxFileSize)
            throw new InvalidDataException(Loc.T("midi.tooLarge"));
        var data = File.ReadAllBytes(path);
        try
        {
            return Parse(path, data);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException(Loc.T("midi.corrupt"), ex);
        }
    }

    private static MidiSong Parse(string path, byte[] data)
    {
        int pos = 0;

        if (ReadAscii(data, ref pos, 4) != "MThd")
            throw new InvalidDataException(Loc.T("midi.notMidi"));
        int headerLen = ReadInt32(data, ref pos);
        int headerStart = pos;
        if (headerLen < 6 || headerLen > data.Length - headerStart)
            throw new InvalidDataException(Loc.T("midi.badHeader"));
        int format = ReadUInt16(data, ref pos);
        // format 2 的每一軌是獨立的曲子、各有自己的時間線，疊在一起解析會得到錯的節奏
        if (format > 1)
            throw new NotSupportedException(Loc.T("midi.format", format));
        int trackCount = ReadUInt16(data, ref pos);
        int division = ReadUInt16(data, ref pos);
        pos = headerStart + headerLen;

        if ((division & 0x8000) != 0)
            throw new NotSupportedException(Loc.T("midi.smpte"));
        if (division == 0)
            throw new InvalidDataException(Loc.T("midi.zeroDivision"));

        var tempos = new List<(long Tick, int UsPerQuarter)>();
        var voices = new Dictionary<(int Track, int Channel), MidiVoice>();
        var trackNames = new Dictionary<int, string>();
        var rawEvents = new List<(long Tick, int Track, byte Status, byte D1, byte D2)>();

        for (int t = 0; t < trackCount && pos + 8 <= data.Length; t++)
        {
            string id = ReadAscii(data, ref pos, 4);
            int len = ReadInt32(data, ref pos);
            if (len < 0) break; // 長度欄位損壞
            int end = (int)Math.Min((long)pos + len, data.Length);
            if (id == "MTrk")
                ParseTrack(data, pos, end, t, tempos, voices, trackNames, rawEvents);
            pos = end;
        }

        var tempoMap = BuildTempoMap(tempos, division);
        foreach (var voice in voices.Values)
        {
            foreach (var n in voice.Notes)
            {
                n.Start = tempoMap.ToSeconds(n.StartTick);
                n.End = tempoMap.ToSeconds(n.EndTick);
            }
            voice.Notes.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        var list = voices
            .Where(kv => kv.Value.Notes.Count > 0)
            .OrderBy(kv => kv.Key.Track).ThenBy(kv => kv.Key.Channel)
            .Select(kv => kv.Value)
            .ToList();

        // 音軌名稱可能出現在音符之後，最後才補上
        foreach (var v in list)
        {
            v.TrackName = trackNames.GetValueOrDefault(v.TrackIndex, "");
        }

        if (list.Count == 0)
            throw new InvalidDataException(Loc.T("midi.noNotes"));

        var events = rawEvents
            .Select(e => new MidiChannelEvent(tempoMap.ToSeconds(e.Tick), e.Track, e.Status, e.D1, e.D2))
            .OrderBy(e => e.Time)
            .ThenBy(e => e.IsNoteOn ? 1 : 0)
            .ToList();

        return new MidiSong { FilePath = path, Voices = list, Events = events };
    }

    private static void ParseTrack(byte[] d, int pos, int end, int trackIndex,
        List<(long, int)> tempos, Dictionary<(int, int), MidiVoice> voices, Dictionary<int, string> names,
        List<(long, int, byte, byte, byte)> rawEvents)
    {
        long tick = 0;
        int running = 0;
        var open = new Dictionary<(int Ch, int Pitch), Queue<MidiNote>>();

        while (pos < end)
        {
            tick += ReadVarLen(d, ref pos);
            if (pos >= end) break;

            int status;
            if (d[pos] >= 0x80)
            {
                status = d[pos++];
                if (status < 0xF0) running = status;
            }
            else
            {
                if (running == 0) break; // 檔案損壞
                status = running;
            }

            if (status == 0xFF)
            {
                if (pos >= end) break;
                int type = d[pos++];
                int len = (int)ReadVarLen(d, ref pos);
                if (len > end - pos) break; // 長度超出音軌，檔案損壞
                if (type == 0x51 && len == 3 && pos + 3 <= end)
                    tempos.Add((tick, (d[pos] << 16) | (d[pos + 1] << 8) | d[pos + 2]));
                else if (type == 0x03 && !names.ContainsKey(trackIndex))
                    names[trackIndex] = DecodeText(d, pos, Math.Min(len, end - pos));
                pos += len;
                continue;
            }
            if (status == 0xF0 || status == 0xF7)
            {
                int len = (int)ReadVarLen(d, ref pos);
                if (len > end - pos) break;
                pos += len;
                continue;
            }

            if (status >= 0xF0) break; // 其他系統訊息不該出現在 MIDI 檔的音軌裡，檔案損壞

            int kind = status & 0xF0;
            int ch = status & 0x0F;
            int dataBytes = kind is 0xC0 or 0xD0 ? 1 : 2;
            if (pos + dataBytes > end) break;
            int a = d[pos];
            int b = dataBytes == 2 ? d[pos + 1] : 0;
            if (a >= 0x80 || b >= 0x80) break; // 資料位元組最高位元必須是 0，檔案損壞
            pos += dataBytes;
            rawEvents.Add((tick, trackIndex, (byte)status, (byte)a, (byte)b));

            if (kind == 0x90 && b > 0)
            {
                var note = new MidiNote { Pitch = a, StartTick = tick, EndTick = tick };
                if (!voices.TryGetValue((trackIndex, ch), out var voice))
                {
                    voice = new MidiVoice { TrackIndex = trackIndex, Channel = ch };
                    voices[(trackIndex, ch)] = voice;
                }
                voice.Notes.Add(note);
                if (!open.TryGetValue((ch, a), out var q))
                    open[(ch, a)] = q = new Queue<MidiNote>();
                q.Enqueue(note);
            }
            else if (kind == 0x80 || (kind == 0x90 && b == 0))
            {
                if (open.TryGetValue((ch, a), out var q) && q.Count > 0)
                    q.Dequeue().EndTick = tick;
            }
        }

        foreach (var q in open.Values)
            foreach (var n in q)
                n.EndTick = Math.Max(n.EndTick, tick);
    }

    private static string DecodeText(byte[] d, int pos, int len)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(d, pos, len).Trim('\0', ' ');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(d, pos, len).Trim('\0', ' ');
        }
    }

    private sealed class TempoMap(List<(long Tick, double Seconds, int UsPerQuarter)> segments, int division)
    {
        public double ToSeconds(long tick)
        {
            // 二分搜尋最後一個起點 <= tick 的速度段（速度變化很多的檔案也不會變慢）
            int lo = 0, hi = segments.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (segments[mid].Tick <= tick) lo = mid;
                else hi = mid - 1;
            }
            var seg = segments[lo];
            return seg.Seconds + (tick - seg.Tick) * seg.UsPerQuarter / 1_000_000.0 / division;
        }
    }

    private static TempoMap BuildTempoMap(List<(long Tick, int UsPerQuarter)> tempos, int division)
    {
        var sorted = tempos.OrderBy(t => t.Tick).ToList();
        var segments = new List<(long, double, int)> { (0, 0.0, 500_000) };
        foreach (var (tick, us) in sorted)
        {
            var (lastTick, lastSec, lastUs) = segments[^1];
            double sec = lastSec + (tick - lastTick) * lastUs / 1_000_000.0 / division;
            if (tick == lastTick) segments[^1] = (tick, lastSec, us);
            else segments.Add((tick, sec, us));
        }
        return new TempoMap(segments, division);
    }

    private static string ReadAscii(byte[] d, ref int pos, int n)
    {
        if (pos + n > d.Length) throw new InvalidDataException(Loc.T("midi.incomplete"));
        var s = Encoding.ASCII.GetString(d, pos, n);
        pos += n;
        return s;
    }

    private static int ReadInt32(byte[] d, ref int pos)
    {
        if (pos + 4 > d.Length) throw new InvalidDataException(Loc.T("midi.incomplete"));
        int v = (d[pos] << 24) | (d[pos + 1] << 16) | (d[pos + 2] << 8) | d[pos + 3];
        pos += 4;
        return v;
    }

    private static int ReadUInt16(byte[] d, ref int pos)
    {
        if (pos + 2 > d.Length) throw new InvalidDataException(Loc.T("midi.incomplete"));
        int v = (d[pos] << 8) | d[pos + 1];
        pos += 2;
        return v;
    }

    private static long ReadVarLen(byte[] d, ref int pos)
    {
        long v = 0;
        for (int i = 0; i < 4 && pos < d.Length; i++)
        {
            byte b = d[pos++];
            v = (v << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return v;
    }
}
