using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DFHarmonica.Core;

public sealed class AppSettings
{
    public double OverlayLeft { get; set; } = 80;
    public double OverlayTop { get; set; } = 80;
    public double OverlayWidth { get; set; } = 578;
    public double OverlayHeight { get; set; } = 450;
    public double OverlayOpacity { get; set; } = 0.95;
    public double BackgroundOpacity { get; set; } = 0.35;
    public bool OverlayVisible { get; set; } = true;
    public double NoteOpacity { get; set; } = 0.6;
    public double HintOpacity { get; set; } = 0.8;

    /// <summary>Off / All / Accompaniment / Melody</summary>
    public string MusicMode { get; set; } = "All";
    public double MusicVolume { get; set; } = 0.7;
    public bool HitSoundEnabled { get; set; } = true;
    public double HitSoundVolume { get; set; } = 0.7;

    /// <summary>音符從頂端落到判定線所需秒數。</summary>
    public double LookAheadSeconds { get; set; } = 2.5;
    public double Speed { get; set; } = 1.0;

    public bool InputEnabled { get; set; } = false;
    public bool FollowMode { get; set; } = true;

    public string HotkeyPlayPause { get; set; } = "F8";
    public string HotkeyRestart { get; set; } = "F9";
    public string HotkeyToggleOverlay { get; set; } = "F10";
    public string HotkeyLayout { get; set; } = "F7";

    public string? LastFolder { get; set; }

    /// <summary>System（跟隨 Windows 顯示語言）/ zh-TW / en</summary>
    public string Language { get; set; } = "System";

    /// <summary>System / Light / Dark</summary>
    public string ThemeMode { get; set; } = "System";
    public string Palette { get; set; } = "Terracotta";

    public List<string> RecentFiles { get; set; } = new();

    /// <summary>主介面背景圖（已複製到程式的 Backgrounds 資料夾）；null 表示不使用。</summary>
    public string? BackgroundImage { get; set; }
    public double BackgroundDim { get; set; } = 0.55;
    public double BackgroundBlur { get; set; } = 0;

    /// <summary>有背景圖時，側欄、卡片與控制項的不透明度。</summary>
    public double BackgroundPanelOpacity { get; set; } = 0.6;

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 12) RecentFiles.RemoveRange(12, RecentFiles.Count - 12);
    }

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>3 = 對齊遊戲口琴面板的版面。舊設定檔沒有這個欄位或版本較舊。</summary>
    public int LayoutVersion { get; set; } = CurrentLayoutVersion;

    /// <summary>首次執行或從舊版面升級時，啟動後自動對齊遊戲面板。</summary>
    [JsonIgnore]
    public bool AlignOnStart { get; private set; }

    private const int CurrentLayoutVersion = 3;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length <= MaxFileBytes)
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                s.Normalize();
                if (!json.Contains($"\"{nameof(LayoutVersion)}\"")) s.LayoutVersion = 0;
                if (s.LayoutVersion < CurrentLayoutVersion)
                {
                    s.LookAheadSeconds = new AppSettings().LookAheadSeconds;
                    s.LayoutVersion = CurrentLayoutVersion;
                    s.AlignOnStart = true;
                }
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 設定檔損壞時使用預設值
        }
        return new AppSettings { AlignOnStart = true };
    }

    private const long MaxFileBytes = 1024 * 1024;

    /// <summary>
    /// 設定檔可能被手動改過或來自別人：把缺少、型別對但內容不合理的值修回安全範圍，
    /// 後面的程式就不必處理 null 或離譜的數字。
    /// </summary>
    private void Normalize()
    {
        var d = new AppSettings();
        static double Fix(double value, double min, double max, double fallback) =>
            double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        static string Text(string? value, string fallback) =>
            string.IsNullOrWhiteSpace(value) || value.Length > 64 ? fallback : value;

        OverlayLeft = Fix(OverlayLeft, -20000, 20000, d.OverlayLeft);
        OverlayTop = Fix(OverlayTop, -20000, 20000, d.OverlayTop);
        OverlayWidth = Fix(OverlayWidth, 200, 10000, d.OverlayWidth);
        OverlayHeight = Fix(OverlayHeight, 120, 10000, d.OverlayHeight);
        OverlayOpacity = Fix(OverlayOpacity, 0.2, 1, d.OverlayOpacity);
        BackgroundOpacity = Fix(BackgroundOpacity, 0, 1, d.BackgroundOpacity);
        NoteOpacity = Fix(NoteOpacity, 0.1, 1, d.NoteOpacity);
        HintOpacity = Fix(HintOpacity, 0.1, 1, d.HintOpacity);
        MusicVolume = Fix(MusicVolume, 0, 1, d.MusicVolume);
        HitSoundVolume = Fix(HitSoundVolume, 0, 1, d.HitSoundVolume);
        LookAheadSeconds = Fix(LookAheadSeconds, 1, 6, d.LookAheadSeconds);
        Speed = Fix(Speed, 0.5, 1.5, d.Speed);
        BackgroundDim = Fix(BackgroundDim, 0, 0.95, d.BackgroundDim);
        BackgroundBlur = Fix(BackgroundBlur, 0, 40, d.BackgroundBlur);
        BackgroundPanelOpacity = Fix(BackgroundPanelOpacity, 0.15, 1, d.BackgroundPanelOpacity);

        MusicMode = Text(MusicMode, d.MusicMode);
        HotkeyPlayPause = Text(HotkeyPlayPause, d.HotkeyPlayPause);
        HotkeyRestart = Text(HotkeyRestart, d.HotkeyRestart);
        HotkeyToggleOverlay = Text(HotkeyToggleOverlay, d.HotkeyToggleOverlay);
        HotkeyLayout = Text(HotkeyLayout, d.HotkeyLayout);
        Language = Text(Language, d.Language);
        ThemeMode = Text(ThemeMode, d.ThemeMode);
        Palette = Text(Palette, d.Palette);

        RecentFiles = (RecentFiles ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p) && p.Length <= 1024)
            .Take(12)
            .ToList();
        if (BackgroundImage is { Length: > 1024 } || string.IsNullOrWhiteSpace(BackgroundImage)) BackgroundImage = null;
        if (!IsLocalDrivePath(LastFolder)) LastFolder = null;
    }

    /// <summary>
    /// 是否為本機磁碟上的路徑（例如 C:\資料夾）。網路位置（\\伺服器\分享、對應的網路磁碟）一律不算，
    /// 這樣設定檔裡的路徑不會讓程式在啟動或開啟檔案視窗時自己連到別台電腦。
    /// </summary>
    private static bool IsLocalDrivePath(string? path)
    {
        if (path is not { Length: >= 3 and <= 1024 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return false;
        try
        {
            return new DriveInfo(path[..1]).DriveType != DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 程式資料夾不可寫入時略過
        }
    }
}
