namespace DFHarmonica.Core;

/// <summary>口琴的滑鼠修飾鍵：左鍵降八度、右鍵升八度、中鍵升半音。</summary>
[Flags]
public enum Mods
{
    None = 0,
    Low = 1,   // 按住左鍵
    High = 2,  // 按住右鍵
    Sharp = 4, // 按住中鍵
}

public enum Register { Low, Mid, High, HighHigh }

public readonly record struct KeyCombo(int Lane, Mods Mods)
{
    public int ModCount => System.Numerics.BitOperations.PopCount((uint)Mods);
}

/// <summary>
/// 遊戲口琴的鍵位：Z X C V B N M 為中音 1–7，逗號為高音 1。
/// 內部以 MIDI 音高表示，中音 1 = 72，可演奏範圍為低音 1（60）到高高音 #1（97）。
/// </summary>
public static class GameKeyMap
{
    public const int LaneCount = 8;
    public const int MidDo = 72;

    public static readonly int[] LaneOffsets = { 0, 2, 4, 5, 7, 9, 11, 12 };
    public static readonly string[] LaneLabels = { "Z", "X", "C", "V", "B", "N", "M", "," };
    public static readonly int[] LaneVirtualKeys = { 0x5A, 0x58, 0x43, 0x56, 0x42, 0x4E, 0x4D, 0xBC };

    public static int MinPitch { get; }
    public static int MaxPitch { get; }

    private static readonly Dictionary<int, KeyCombo> Best = new();

    static GameKeyMap()
    {
        Mods[] octaves = { Mods.None, Mods.Low, Mods.High };
        for (int lane = 0; lane < LaneCount; lane++)
        {
            foreach (var oct in octaves)
            {
                foreach (var sharp in new[] { Mods.None, Mods.Sharp })
                {
                    var combo = new KeyCombo(lane, oct | sharp);
                    int pitch = PitchOf(combo);
                    // 修飾鍵最少者優先；相同時取較左邊的鍵
                    if (!Best.TryGetValue(pitch, out var cur) || combo.ModCount < cur.ModCount)
                        Best[pitch] = combo;
                }
            }
        }
        MinPitch = Best.Keys.Min();
        MaxPitch = Best.Keys.Max();
    }

    public static int PitchOf(KeyCombo combo)
    {
        int p = MidDo + LaneOffsets[combo.Lane];
        if (combo.Mods.HasFlag(Mods.Low)) p -= 12;
        if (combo.Mods.HasFlag(Mods.High)) p += 12;
        if (combo.Mods.HasFlag(Mods.Sharp)) p += 1;
        return p;
    }

    public static bool TryGetCombo(int pitch, out KeyCombo combo) => Best.TryGetValue(pitch, out combo);

    public static Register RegisterOf(int pitch) => pitch switch
    {
        < MidDo => Register.Low,
        < MidDo + 12 => Register.Mid,
        < MidDo + 24 => Register.High,
        _ => Register.HighHigh,
    };
}
