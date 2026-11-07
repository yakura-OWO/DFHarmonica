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
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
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
