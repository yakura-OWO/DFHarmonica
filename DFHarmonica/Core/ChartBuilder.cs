namespace DFHarmonica.Core;

public sealed class ChartNote
{
    public double Time { get; init; }
    public double Duration { get; init; }
    public int Pitch { get; init; }
    public bool InRange { get; init; }
    public KeyCombo Combo { get; init; }
    public bool Hit { get; set; }

    /// <summary>同一欄下一個音的起始時間，用來避免方塊互相重疊。</summary>
    public double NextInLane { get; set; } = double.PositiveInfinity;

    public double End => Time + Duration;
}

/// <summary>把 MIDI 音符轉成口琴可演奏的單音譜面。</summary>
public static class ChartBuilder
{
    private const double ChordEpsilon = 0.02; // 20ms 內同時起音視為和弦
    private const double MinDuration = 0.05;

    public static List<ChartNote> Build(IEnumerable<MidiNote> notes, int transpose)
    {
        var result = new List<ChartNote>();
        foreach (var (start, end, pitch) in ToMonophonic(notes))
        {
            int p = pitch + transpose;
            bool ok = GameKeyMap.TryGetCombo(p, out var combo);
            if (!ok)
            {
                // 範圍外的音仍顯示在最接近的軌道上（灰色、不判定）
                int clamped = Math.Clamp(p, GameKeyMap.MinPitch, GameKeyMap.MaxPitch);
                GameKeyMap.TryGetCombo(clamped, out combo);
            }
            result.Add(new ChartNote
            {
                Time = start,
                Duration = Math.Max(end - start, MinDuration),
                Pitch = p,
                InRange = ok,
                Combo = combo,
            });
        }

        var nextTime = new double[GameKeyMap.LaneCount];
        Array.Fill(nextTime, double.PositiveInfinity);
        for (int i = result.Count - 1; i >= 0; i--)
        {
            int lane = result[i].Combo.Lane;
            result[i].NextInLane = nextTime[lane];
            nextTime[lane] = result[i].Time;
        }
        return result;
    }

    /// <summary>挑選讓最多音落在可演奏範圍、且修飾鍵最少的移調值。</summary>
    public static int SuggestTranspose(IEnumerable<MidiNote> notes)
    {
        var pitches = ToMonophonic(notes).Select(n => n.Pitch).ToList();
        if (pitches.Count == 0) return 0;

        int best = 0;
        (int InRange, int Mods, int Abs) bestScore = (-1, 0, 0);
        for (int s = -36; s <= 36; s++)
        {
            int inRange = 0, mods = 0;
            foreach (var p in pitches)
            {
                if (GameKeyMap.TryGetCombo(p + s, out var c))
                {
                    inRange++;
                    mods += c.ModCount;
                }
            }
            var score = (inRange, mods, Math.Abs(s));
            if (score.inRange > bestScore.InRange
                || (score.inRange == bestScore.InRange && score.mods < bestScore.Mods)
                || (score.inRange == bestScore.InRange && score.mods == bestScore.Mods && score.Item3 < bestScore.Abs))
            {
                bestScore = score;
                best = s;
            }
        }
        return best;
    }

    /// <summary>口琴同時只能出一個音：和弦取最高音，重疊的音在下一個起音處截斷。</summary>
    public static List<(double Start, double End, int Pitch)> ToMonophonic(IEnumerable<MidiNote> notes)
    {
        var sorted = notes.OrderBy(n => n.Start).ThenByDescending(n => n.Pitch).ToList();
        var mono = new List<(double Start, double End, int Pitch)>();
        foreach (var n in sorted)
        {
            if (mono.Count > 0 && n.Start - mono[^1].Start < ChordEpsilon)
            {
                // 同一和弦：起音時間用最早的那個，音高與長度換成較高的音
                if (n.Pitch > mono[^1].Pitch) mono[^1] = (mono[^1].Start, n.End, n.Pitch);
                continue;
            }
            mono.Add((n.Start, n.End, n.Pitch));
        }
        for (int i = 0; i < mono.Count - 1; i++)
        {
            var cur = mono[i];
            if (cur.End > mono[i + 1].Start)
                mono[i] = (cur.Start, mono[i + 1].Start, cur.Pitch);
        }
        return mono;
    }
}
