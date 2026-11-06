using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DFHarmonica.Audio;
using DFHarmonica.Core;
using DFHarmonica.Interop;
using DFHarmonica.Overlay;
using DFHarmonica.Theme;
using Microsoft.Win32;

namespace DFHarmonica;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly PlaybackEngine _engine = new();
    private readonly InputPoller _input = new();
    private readonly Stopwatch _frameClock = new();
    private readonly OverlayWindow _overlay;
    private readonly MusicPlayer _music;
    private readonly HitSoundPlayer _hits = new();
    private readonly SongLibrary _library = new();
    private readonly BackgroundLibrary _backgrounds = new();
    private readonly Dictionary<string, BitmapSource> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private HotkeyManager? _hotkeys;
    private MidiSong? _song;
    private int _transpose;
    private double _lastFrame, _lastTopmost, _lastStatus;
    private bool _ready;
    private bool _wasListening;
    private bool _seeking; // 使用者正在拖進度條，不要被狀態更新蓋掉

    public MainWindow()
    {
        ThemeManager.Apply(ParseMode(_settings.ThemeMode), _settings.Palette);
        InitializeComponent();
        _overlay = new OverlayWindow(_settings);
        _music = new MusicPlayer(() => _engine.Snapshot);
        foreach (var view in Views)
        {
            view.Engine = _engine;
            view.Input = _input;
        }
        BuildPaletteSwatches();
        SyncThemeControls();
        MigrateRecentToLibrary();
        RefreshLibrary();
        VersionText.Text = $"v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}・不模擬任何輸入";
        SystemEvents.UserPreferenceChanged += OnSystemThemeChanged;

        SpeedSlider.Value = _settings.Speed;
        LookAheadSlider.Value = _settings.LookAheadSeconds;
        OpacitySlider.Value = _settings.OverlayOpacity;
        BackgroundSlider.Value = _settings.BackgroundOpacity;
        InputCheck.IsChecked = _settings.InputEnabled;
        FollowCheck.IsChecked = _settings.FollowMode;
        OverlayCheck.IsChecked = _settings.OverlayVisible;
        OverlayCheckMain.IsChecked = _settings.OverlayVisible;
        NoteOpacitySlider.Value = _settings.NoteOpacity;
        MusicVolumeSlider.Value = _settings.MusicVolume;
        HitVolumeSlider.Value = _settings.HitSoundVolume;
        HitSoundCheck.IsChecked = _settings.HitSoundEnabled;
        HitSoundCheckMain.IsChecked = _settings.HitSoundEnabled;
        MusicModeBox.SelectedItem = MusicModeBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == _settings.MusicMode) ?? MusicModeBox.Items[1];
        AudioDeviceText.Text = (_music.Available ? $"配樂：{_music.DeviceName}" : "配樂：找不到 MIDI 合成器，無法播放配樂")
                               + (_hits.Available ? "" : "\n按鍵音效：無法開啟音訊輸出");
        HintOpacitySlider.Value = _settings.HintOpacity;
        BackgroundDimSlider.Value = _settings.BackgroundDim;
        BackgroundBlurSlider.Value = _settings.BackgroundBlur;
        BackgroundPanelSlider.Value = _settings.BackgroundPanelOpacity;
        ApplyBackground();
        HotkeyPlayBox.Text = _settings.HotkeyPlayPause;
        HotkeyRestartBox.Text = _settings.HotkeyRestart;
        HotkeyOverlayBox.Text = _settings.HotkeyToggleOverlay;
        HotkeyLayoutBox.Text = _settings.HotkeyLayout;
        foreach (var box in HotkeyBoxes)
        {
            box.IsReadOnly = true;
            box.PreviewKeyDown += HotkeyBox_PreviewKeyDown;
        }

        _input.LanePressed += OnLanePressed;
        _ready = true;
        ApplySettingsToView();
        UpdateTransposeText();
        UpdateElevationText();

        SourceInitialized += (_, _) =>
        {
            ThemeManager.ApplyTitleBar(this);
            _hotkeys = new HotkeyManager(new WindowInteropHelper(this).Handle);
            RegisterHotkeys();
        };
        Loaded += (_, _) =>
        {
            if (_settings.AlignOnStart) _overlay.AlignToGamePanel(resetHeight: true);
            if (_settings.OverlayVisible) _overlay.Show();
            OverlayQuickButton.Content = _settings.OverlayVisible ? "\uE890" : "\uED1A";
            _frameClock.Start();
            CompositionTarget.Rendering += OnFrame;

            // 支援「以此程式開啟」或拖放 .mid 到 exe 上
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1])) ImportAndLoad(args[1]);
        };
    }

    private WaterfallView[] Views => new[] { _overlay.View, PreviewView };

    private TextBox[] HotkeyBoxes => new[] { HotkeyPlayBox, HotkeyRestartBox, HotkeyOverlayBox, HotkeyLayoutBox };

    // ───────────── 每幀更新 ─────────────

    private void OnFrame(object? sender, EventArgs e)
    {
        double now = _frameClock.Elapsed.TotalSeconds;
        double dt = Math.Min(now - _lastFrame, 0.1); // 卡頓時不要讓音符一口氣跳過
        _lastFrame = now;

        // 主視窗在前景時不讀鍵：在主介面打字、點按鈕不該被當成演奏
        bool listen = _settings.InputEnabled && !_overlay.LayoutMode && !IsActive;
        if (listen) _input.Poll();
        else if (_wasListening) _input.Clear();
        _wasListening = listen;
        _engine.Update(dt);
        _overlay.View.InvalidateVisual();
        if (PlayPage.IsVisible) PreviewView.InvalidateVisual();

        if (now - _lastTopmost > 1.0)
        {
            _lastTopmost = now;
            _overlay.EnsureTopmost();
        }
        if (now - _lastStatus > 0.1)
        {
            _lastStatus = now;
            UpdateStatus();
            UpdateInputLive();
        }
    }

    private void OnLanePressed(int lane, Mods mods, bool newPress)
    {
        // 音效先播，延遲最低；只在播放中、而且是新按下的鍵才發聲
        if (newPress && _settings.HitSoundEnabled && _engine.State == PlayState.Playing)
            _hits.Play();
        var result = _engine.OnLanePressed(lane, mods);
        if (result != PressResult.Ignored)
            _overlay.View.Flash(lane, result == PressResult.Wrong);
    }

    private void UpdateStatus()
    {
        bool running = _engine.State is PlayState.Playing or PlayState.Countdown;
        PlayButton.Content = running ? "\uE769" : "\uE768";
        PlayButton.ToolTip = running ? "暫停" : "開始";
        if (_engine.Notes.Count == 0)
        {
            StatusText.Text = "尚未載入譜面";
            TimeText.Text = "";
            SeekSlider.Maximum = 1;
            SeekSlider.Value = 0;
            return;
        }
        string state = _engine.State switch
        {
            PlayState.Idle => "準備就緒",
            PlayState.Countdown => "倒數中…",
            PlayState.Playing => _engine.WaitingNote != null ? "跟練：等待按下" : "播放中",
            PlayState.Paused => "已暫停",
            PlayState.Finished => "完成！",
            _ => "",
        };
        if (_settings.InputEnabled)
            state += $"・按對 {_engine.HitCount}/{_engine.PlayableCount}";
        StatusText.Text = state;
        double elapsed = Math.Clamp(_engine.SongTime, 0, _engine.EndTime);
        TimeText.Text = $"{FormatTime(elapsed)} / {FormatTime(_engine.EndTime)}";
        if (!_seeking)
        {
            SeekSlider.Maximum = Math.Max(_engine.EndTime, 0.1);
            SetSeekValue(elapsed);
        }
    }

    private void UpdateInputLive()
    {
        if (!_settings.InputEnabled)
        {
            InputLiveText.Text = "讀鍵關閉中";
            return;
        }
        var keys = Enumerable.Range(0, GameKeyMap.LaneCount)
            .Where(i => _input.LaneDown[i])
            .Select(i => GameKeyMap.LaneLabels[i])
            .ToList();
        var mods = _input.ModsDown;
        if (mods.HasFlag(Mods.Low)) keys.Add("左鍵");
        if (mods.HasFlag(Mods.High)) keys.Add("右鍵");
        if (mods.HasFlag(Mods.Sharp)) keys.Add("中鍵");
        InputLiveText.Text = $"目前按住：{(keys.Count > 0 ? string.Join(" + ", keys) : "無")}・累計 {_input.PressCount} 次";
    }

    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void UpdateElevationText()
    {
        bool elevated = IsElevated();
        ElevationText.Text = elevated
            ? "✓ 已以系統管理員身分執行"
            : "⚠ 未以管理員執行，遊戲中可能讀不到鍵";
        ElevationText.SetResourceReference(TextBlock.ForegroundProperty, elevated ? "SuccessBrush" : "DangerBrush");
        ElevateButton.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        _overlay.SaveBounds();
        _settings.Save();
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // 使用者在 UAC 視窗按了取消
        }
        Application.Current.Shutdown();
    }

    private static string FormatTime(double s) => $"{(int)s / 60}:{(int)s % 60:00}";

    // ───────────── 曲目 ─────────────

    private void OpenMidi_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "MIDI 檔案 (*.mid;*.midi)|*.mid;*.midi|所有檔案 (*.*)|*.*",
            InitialDirectory = _settings.LastFolder ?? "",
        };
        if (dlg.ShowDialog(this) != true) return;
        _settings.LastFolder = Path.GetDirectoryName(dlg.FileName);
        ImportAndLoad(dlg.FileName);
    }

    private void LibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path) LoadSong(path);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var midis = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".mid" or ".midi").ToList();
        if (midis.Count == 0) return;
        // 多個檔案一起拖進來：全部匯入，載入第一首
        foreach (var f in midis.Skip(1)) TryImport(f, showError: true);
        ImportAndLoad(midis[0]);
    }

    /// <summary>先確認是可讀的 MIDI，再複製進曲庫；回傳曲庫裡的路徑。</summary>
    private string? TryImport(string source, bool showError)
    {
        try
        {
            MidiReader.Load(source);
            return _library.Import(source);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or UnauthorizedAccessException)
        {
            if (showError)
                MessageBox.Show(this, $"{Path.GetFileName(source)}\n{ex.Message}", "無法匯入 MIDI",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private void ImportAndLoad(string source)
    {
        if (TryImport(source, showError: true) is { } path) LoadSong(path);
    }

    private void LoadSong(string path)
    {
        try
        {
            _song = MidiReader.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "無法開啟 MIDI", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _settings.AddRecent(path);
        _settings.Save();
        RefreshLibrary();
        SongTitleText.Text = _song.Title;
        SongTitleText.ToolTip = path;
        VoiceBox.ItemsSource = _song.Voices;
        VoiceBox.SelectedItem = _song.DefaultVoice; // 觸發 SelectionChanged → 自動移調並建立譜面
        NavPlay.IsChecked = true;
    }

    private void UnloadSong()
    {
        _song = null;
        VoiceBox.ItemsSource = null;
        _engine.Load(Array.Empty<ChartNote>());
        _music.Load(null, null, 0);
        SongTitleText.Text = "尚未開啟曲目";
        SongTitleText.ToolTip = null;
        ChartInfoText.Text = "開啟一個 MIDI 檔，程式會自動挑選旋律聲部並移調到口琴音域";
    }

    private void DeleteSong_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path) return;
        var answer = MessageBox.Show(this,
            $"要從曲庫刪除「{Path.GetFileNameWithoutExtension(path)}」嗎？\n\n檔案會移到資源回收筒，可以還原；你原本放在其他地方的檔案不受影響。",
            "刪除曲目", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;

        if (_song != null && string.Equals(_song.FilePath, path, StringComparison.OrdinalIgnoreCase))
            UnloadSong();
        if (!_library.Delete(path))
        {
            MessageBox.Show(this, "刪除失敗，檔案可能正在被其他程式使用。", "刪除曲目",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _settings.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _settings.Save();
        RefreshLibrary();
    }

    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_library.Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_library.Folder}\"") { UseShellExecute = true });
    }

    /// <summary>舊版只記路徑：把最近清單裡還找得到的檔案匯入曲庫，找不到的移除。</summary>
    private void MigrateRecentToLibrary()
    {
        if (_settings.RecentFiles.All(_library.Contains)) return;
        var migrated = new List<string>();
        foreach (var p in _settings.RecentFiles)
        {
            string? path = _library.Contains(p) ? p : File.Exists(p) ? TryImport(p, showError: false) : null;
            if (path != null && !migrated.Contains(path, StringComparer.OrdinalIgnoreCase)) migrated.Add(path);
        }
        _settings.RecentFiles = migrated;
        _settings.Save();
    }

    /// <summary>曲庫清單：最近播放的排前面，其餘依名稱。</summary>
    private void RefreshLibrary()
    {
        var files = _library.List();
        int Rank(string f)
        {
            int i = _settings.RecentFiles.FindIndex(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? int.MaxValue : i;
        }
        var items = files
            .OrderBy(Rank).ThenBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.CurrentCultureIgnoreCase)
            .Select(f =>
            {
                bool current = _song != null && string.Equals(_song.FilePath, f, StringComparison.OrdinalIgnoreCase);
                var info = new FileInfo(f);
                string detail = $"{info.Length / 1024.0:0.#} KB・匯入於 {info.CreationTime:yyyy/MM/dd}";
                return new LibraryItem(Path.GetFileNameWithoutExtension(f), f,
                    current ? "目前曲目・" + detail : detail, current ? "\uE768" : "\uE8D6");
            })
            .ToList();
        LibraryList.ItemsSource = items;
        LibraryEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibrarySubText.Text = $"共 {items.Count} 首・點一下載入，拖 .mid 進視窗即可匯入";
    }

    public sealed record LibraryItem(string Name, string Path, string Info, string Icon);

    private void VoiceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VoiceBox.SelectedItem is not MidiVoice voice) return;
        _transpose = ChartBuilder.SuggestTranspose(voice.Notes);
        RebuildChart();
    }

    private void TransposeDown_Click(object sender, RoutedEventArgs e) => ChangeTranspose(_transpose - 1);
    private void TransposeUp_Click(object sender, RoutedEventArgs e) => ChangeTranspose(_transpose + 1);

    private void TransposeAuto_Click(object sender, RoutedEventArgs e)
    {
        if (VoiceBox.SelectedItem is MidiVoice voice)
            ChangeTranspose(ChartBuilder.SuggestTranspose(voice.Notes));
    }

    private void ChangeTranspose(int value)
    {
        _transpose = Math.Clamp(value, -36, 36);
        RebuildChart();
    }

    private void RebuildChart()
    {
        UpdateTransposeText();
        if (VoiceBox.SelectedItem is not MidiVoice voice) return;
        var chart = ChartBuilder.Build(voice.Notes, _transpose);
        _engine.Load(chart);
        _music.Load(_song, voice, _transpose);
        UpdateChartInfo();
    }

    private void UpdateChartInfo()
    {
        if (_engine.Notes.Count == 0) return;
        var chart = _engine.Notes;
        int outOfRange = chart.Count(n => !n.InRange);
        int withMods = chart.Count(n => n.InRange && n.Combo.Mods != Mods.None);
        string text = $"{chart.Count} 個音・需按滑鼠 {withMods} 個・長度 {FormatTime(_engine.EndTime)}"
                      + (outOfRange > 0 ? $"・超出音域 {outOfRange} 個（灰色）" : "");
        if (_music.Mode == MusicMode.Accompaniment && !_music.HasAccompaniment)
            text += "・這首只有一個聲部，配樂改播全部聲部";
        ChartInfoText.Text = text;
    }

    private void UpdateTransposeText() =>
        TransposeText.Text = _transpose == 0 ? "0" : $"{_transpose:+0;-0} 半音";

    // ───────────── 播放 ─────────────

    private void Play_Click(object sender, RoutedEventArgs e) => _engine.TogglePlay();
    private void Restart_Click(object sender, RoutedEventArgs e) => _engine.Restart();

    private void SeekSlider_DragStart(object sender, MouseButtonEventArgs e) => _seeking = true;

    private void SeekSlider_DragEnd(object sender, EventArgs e) => _seeking = false;

    private bool _settingSeek;

    private void SetSeekValue(double value)
    {
        _settingSeek = true;
        SeekSlider.Value = value;
        _settingSeek = false;
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _settingSeek || _engine.Notes.Count == 0) return;
        _engine.Seek(SeekSlider.Value);
        TimeText.Text = $"{FormatTime(SeekSlider.Value)} / {FormatTime(_engine.EndTime)}";
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.Speed = Math.Round(SpeedSlider.Value, 2);
        ApplySettingsToView();
    }

    private void LookAheadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.LookAheadSeconds = LookAheadSlider.Value;
        ApplySettingsToView();
    }

    // ───────────── 讀鍵 ─────────────

    private void InputCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.InputEnabled = InputCheck.IsChecked == true;
        _input.Clear();
        ApplySettingsToView();
    }

    private void FollowCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.FollowMode = FollowCheck.IsChecked == true;
        ApplySettingsToView();
    }

    // ───────────── 懸浮窗 ─────────────

    private void OverlayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SetOverlayVisible(((CheckBox)sender).IsChecked == true);
    }

    private void SetOverlayVisible(bool visible)
    {
        _settings.OverlayVisible = visible;
        if (OverlayCheck.IsChecked != visible) OverlayCheck.IsChecked = visible;
        if (OverlayCheckMain.IsChecked != visible) OverlayCheckMain.IsChecked = visible;
        if (visible) _overlay.Show();
        else
        {
            if (_overlay.LayoutMode) ToggleLayoutMode();
            _overlay.Hide();
        }
        OverlayQuickButton.Content = visible ? "\uE890" : "\uED1A";
        ApplySettingsToView();
    }

    private void Layout_Click(object sender, RoutedEventArgs e) => ToggleLayoutMode();

    private void OverlayQuick_Click(object sender, RoutedEventArgs e) => SetOverlayVisible(!_overlay.IsVisible);

    private void AlignPanel_Click(object sender, RoutedEventArgs e)
    {
        _overlay.AlignToGamePanel(resetHeight: false);
        if (!_overlay.IsVisible) SetOverlayVisible(true);
        _settings.Save();
    }

    private void ToggleLayoutMode()
    {
        if (!_overlay.IsVisible) SetOverlayVisible(true);
        _overlay.LayoutMode = !_overlay.LayoutMode;
        LayoutButton.Content = _overlay.LayoutMode ? "完成調整" : "調整版面";
        LayoutQuickButton.Content = _overlay.LayoutMode ? "\uE73E" : "\uE7C2";
        LayoutQuickButton.ToolTip = _overlay.LayoutMode ? "完成調整" : "調整懸浮窗版面（拖曳、縮放）";
        if (!_overlay.LayoutMode) _settings.Save();
    }

    private void MusicModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MusicModeBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _music.Mode = Enum.TryParse<MusicMode>(tag, out var m) ? m : MusicMode.All;
        if (!_ready) return;
        UpdateChartInfo();
        _settings.MusicMode = tag;
        _settings.Save();
    }

    private void MusicVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.MusicVolume = MusicVolumeSlider.Value;
        ApplySettingsToView();
    }

    private void HitVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.HitSoundVolume = HitVolumeSlider.Value;
        ApplySettingsToView();
    }

    private void HitSoundCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool on = ((CheckBox)sender).IsChecked == true;
        _settings.HitSoundEnabled = on;
        _ready = false; // 同步另一個開關時不要重複觸發
        HitSoundCheck.IsChecked = on;
        HitSoundCheckMain.IsChecked = on;
        _ready = true;
    }

    private void TestHitSound_Click(object sender, RoutedEventArgs e) => _hits.Play();

    private void NoteOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.NoteOpacity = NoteOpacitySlider.Value;
        ApplySettingsToView();
    }

    private void HintOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.HintOpacity = HintOpacitySlider.Value;
        ApplySettingsToView();
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.OverlayOpacity = OpacitySlider.Value;
        ApplySettingsToView();
    }

    private void BackgroundSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.BackgroundOpacity = BackgroundSlider.Value;
        ApplySettingsToView();
    }

    private void ApplySettingsToView()
    {
        _engine.Speed = _settings.Speed;
        _engine.FollowMode = _settings.InputEnabled && _settings.FollowMode;
        FollowCheck.IsEnabled = _settings.InputEnabled;
        SpeedText.Text = $"{_settings.Speed:0.00}×";
        LookAheadText.Text = $"{_settings.LookAheadSeconds:0.##} 秒";
        OpacityText.Text = $"{_settings.OverlayOpacity:P0}";
        BackgroundText.Text = $"{_settings.BackgroundOpacity:P0}";
        NoteOpacityText.Text = $"{_settings.NoteOpacity:P0}";
        MusicVolumeText.Text = $"{_settings.MusicVolume:P0}";
        HitVolumeText.Text = $"{_settings.HitSoundVolume:P0}";
        _music.Volume = _settings.MusicVolume;
        _hits.Volume = _settings.HitSoundVolume;
        HintOpacityText.Text = $"{_settings.HintOpacity:P0}";

        foreach (var view in Views)
        {
            view.InputEnabled = _settings.InputEnabled && view != PreviewView; // 主介面預覽不顯示按鍵
            view.LookAheadSeconds = _settings.LookAheadSeconds;
            view.BackgroundOpacity = _settings.BackgroundOpacity;
            view.NoteOpacity = _settings.NoteOpacity;
            view.HintOpacity = _settings.HintOpacity;
            view.PlayHotkeyText = _settings.HotkeyPlayPause;
            view.LayoutHotkeyText = _settings.HotkeyLayout;
        }
        _overlay.Opacity = _settings.OverlayOpacity;
    }

    // ───────────── 頁面與主題 ─────────────

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PlayPage == null) return; // InitializeComponent 期間
        PlayPage.Visibility = NavPlay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LibraryPage.Visibility = NavLibrary.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private static AppThemeMode ParseMode(string s) =>
        Enum.TryParse<AppThemeMode>(s, out var m) ? m : AppThemeMode.System;

    private void BuildPaletteSwatches()
    {
        foreach (var p in ThemeManager.Palettes)
        {
            var brush = new SolidColorBrush(p.Accent);
            brush.Freeze();
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                GroupName = "Palette",
                Tag = brush,
                Content = p.Name,
                Name = "Palette" + p.Key,
            };
            rb.Checked += (_, _) =>
            {
                if (_ready) SetTheme(ThemeManager.Mode, p.Key);
            };
            PalettePanel.Children.Add(rb);
        }
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var mode = sender == ModeLight ? AppThemeMode.Light : sender == ModeDark ? AppThemeMode.Dark : AppThemeMode.System;
        SetTheme(mode, ThemeManager.Palette.Key);
    }

    private void QuickTheme_Click(object sender, RoutedEventArgs e) =>
        SetTheme(ThemeManager.Current.IsDark ? AppThemeMode.Light : AppThemeMode.Dark, ThemeManager.Palette.Key);

    private void SetTheme(AppThemeMode mode, string palette)
    {
        ThemeManager.Apply(mode, palette);
        _settings.ThemeMode = mode.ToString();
        _settings.Palette = palette;
        _settings.Save();
        SyncThemeControls();
    }

    private void SyncThemeControls()
    {
        bool wasReady = _ready;
        _ready = false; // 避免同步勾選時又觸發 SetTheme
        ModeSystem.IsChecked = ThemeManager.Mode == AppThemeMode.System;
        ModeLight.IsChecked = ThemeManager.Mode == AppThemeMode.Light;
        ModeDark.IsChecked = ThemeManager.Mode == AppThemeMode.Dark;
        foreach (RadioButton rb in PalettePanel.Children)
            rb.IsChecked = rb.Name == "Palette" + ThemeManager.Palette.Key;
        _ready = wasReady;

        bool dark = ThemeManager.Current.IsDark;
        QuickThemeIcon.Text = dark ? "\uE706" : "\uE708";
        QuickThemeText.Text = dark ? "淺色模式" : "深色模式";
    }

    private void OnSystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && ThemeManager.Mode == AppThemeMode.System)
            Dispatcher.BeginInvoke(() =>
            {
                ThemeManager.Apply(AppThemeMode.System, ThemeManager.Palette.Key);
                SyncThemeControls();
            });
    }

    // ───────────── 主介面背景 ─────────────

    private void ImportBackground()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "圖片 (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;

        string? last = null;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                LoadBitmap(file, 0); // 先確認讀得出來
                last = _backgrounds.Import(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                           or FileFormatException or ArgumentException)
            {
                MessageBox.Show(this, $"{Path.GetFileName(file)}\n無法使用這張圖片：{ex.Message}", "主介面背景",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        if (last != null) SelectBackground(last); // 匯入後直接套用最後一張
    }

    private void SelectBackground(string? path)
    {
        _settings.BackgroundImage = path;
        _settings.Save();
        ApplyBackground();
    }

    private void DeleteBackground(string path)
    {
        var answer = MessageBox.Show(this,
            $"要刪除背景圖「{Path.GetFileName(path)}」嗎？\n\n檔案會移到資源回收筒，可以還原；你原本的圖片不受影響。",
            "刪除背景圖", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;

        bool inUse = string.Equals(_settings.BackgroundImage, path, StringComparison.OrdinalIgnoreCase);
        if (inUse) SelectBackground(null);
        _thumbnails.Remove(path);
        if (!_backgrounds.Delete(path))
            MessageBox.Show(this, "刪除失敗，檔案可能正在被其他程式使用。", "刪除背景圖",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshBackgroundGallery();
    }

    /// <param name="decodeWidth">解碼寬度；0 表示原尺寸。縮圖用小尺寸省記憶體。</param>
    private static BitmapImage LoadBitmap(string path, int decodeWidth = 2560)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path);
        bmp.CacheOption = BitmapCacheOption.OnLoad; // 讀完就放開檔案，之後才能刪除
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void ApplyBackground()
    {
        // 舊版設定可能指向圖庫外的檔案：匯入圖庫後改用圖庫裡的那份
        if (_settings.BackgroundImage is { } p && File.Exists(p) && !_backgrounds.Contains(p))
        {
            try { _settings.BackgroundImage = _backgrounds.Import(p); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        BitmapImage? bmp = null;
        if (_settings.BackgroundImage is { } path && File.Exists(path))
        {
            try { bmp = LoadBitmap(path); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException
                                           or UnauthorizedAccessException or ArgumentException) { bmp = null; }
        }

        bool on = bmp != null;
        BackgroundImage.Source = bmp;
        BackgroundImage.Visibility = BackgroundDim.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        BackgroundDim.Opacity = _settings.BackgroundDim;
        double blur = _settings.BackgroundBlur;
        BackgroundImage.Effect = on && blur > 0.5
            ? new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
            : null;
        BackgroundImage.Margin = new Thickness(-blur); // 模糊會讓邊緣變透明，往外多撐一點蓋掉
        ThemeManager.SetTranslucent(on, _settings.BackgroundPanelOpacity);

        BackgroundDimSlider.IsEnabled = BackgroundBlurSlider.IsEnabled = BackgroundPanelSlider.IsEnabled = on;
        BackgroundPanelText.Text = $"{_settings.BackgroundPanelOpacity:P0}";
        BackgroundDimText.Text = $"{_settings.BackgroundDim:P0}";
        BackgroundBlurText.Text = $"{_settings.BackgroundBlur:0}";
        RefreshBackgroundGallery();
    }

    /// <summary>圖庫：「無背景」＋ 已匯入的圖片（依匯入時間）＋「匯入」。</summary>
    private void RefreshBackgroundGallery()
    {
        BackgroundGallery.Children.Clear();
        BackgroundGallery.Children.Add(MakeTile(null));
        foreach (var path in _backgrounds.List().OrderBy(File.GetCreationTime))
            BackgroundGallery.Children.Add(MakeTile(path));

        var add = new Button
        {
            Style = (Style)FindResource("TileButton"),
            Width = 122, Height = 69, Margin = new Thickness(0, 0, 10, 10),
            ToolTip = "匯入圖片（可一次選多張）",
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "\uE710", Style = (Style)FindResource("Icon"), FontSize = 16,
                        HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = "匯入", FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        add.Click += (_, _) => ImportBackground();
        BackgroundGallery.Children.Add(add);
    }

    private FrameworkElement MakeTile(string? path)
    {
        bool selected = path == null
            ? _settings.BackgroundImage == null || !File.Exists(_settings.BackgroundImage)
            : string.Equals(_settings.BackgroundImage, path, StringComparison.OrdinalIgnoreCase);

        var face = new Button
        {
            Style = (Style)FindResource("TileButton"),
            ToolTip = path == null ? "不使用背景圖" : Path.GetFileName(path),
            BorderThickness = new Thickness(selected ? 3 : 1),
        };
        if (selected) face.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");

        if (path == null)
        {
            face.Content = new TextBlock { Text = "無背景", FontSize = 12 };
        }
        else
        {
            try
            {
                if (!_thumbnails.TryGetValue(path, out var thumb))
                    _thumbnails[path] = thumb = LoadBitmap(path, 240);
                face.Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException
                                           or UnauthorizedAccessException or ArgumentException)
            {
                face.Content = new TextBlock { Text = "無法讀取", FontSize = 11 };
            }
        }
        face.Click += (_, _) => SelectBackground(path);

        var tile = new Grid { Width = 122, Height = 69, Margin = new Thickness(0, 0, 10, 10) };
        tile.Children.Add(face);
        if (path != null)
        {
            var del = new Button
            {
                Style = (Style)FindResource("TileDeleteButton"),
                Content = "\uE711",
                ToolTip = "刪除這張背景圖",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 5, 5, 0),
            };
            del.Click += (_, _) => DeleteBackground(path);
            tile.Children.Add(del);
        }
        return tile;
    }

    private void BackgroundPanelSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.BackgroundPanelOpacity = Math.Round(BackgroundPanelSlider.Value, 2);
        BackgroundPanelText.Text = $"{_settings.BackgroundPanelOpacity:P0}";
        if (BackgroundImage.Source != null)
            ThemeManager.SetTranslucent(true, _settings.BackgroundPanelOpacity);
    }

    private void BackgroundDimSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.BackgroundDim = BackgroundDimSlider.Value;
        BackgroundDim.Opacity = _settings.BackgroundDim;
        BackgroundDimText.Text = $"{_settings.BackgroundDim:P0}";
    }

    private void BackgroundBlurSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.BackgroundBlur = Math.Round(BackgroundBlurSlider.Value);
        // 拖動時只換模糊效果，不重新讀圖
        double blur = _settings.BackgroundBlur;
        BackgroundImage.Effect = blur > 0.5
            ? new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
            : null;
        BackgroundImage.Margin = new Thickness(-blur);
        BackgroundBlurText.Text = $"{blur:0}";
    }

    // ───────────── 熱鍵 ─────────────

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var box = (TextBox)sender;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var gesture = HotkeyManager.FormatGesture(key, Keyboard.Modifiers);
        if (gesture == null) return;

        if (Keyboard.Modifiers == ModifierKeys.None && IsGameKey(key))
        {
            HotkeyErrorText.Text = $"「{gesture}」是口琴或遊戲會用到的按鍵，請換一個（例如 F 鍵或加上 Ctrl）。";
            return;
        }

        box.Text = gesture;
        switch (box.Tag as string)
        {
            case "PlayPause": _settings.HotkeyPlayPause = gesture; break;
            case "Restart": _settings.HotkeyRestart = gesture; break;
            case "ToggleOverlay": _settings.HotkeyToggleOverlay = gesture; break;
            case "Layout": _settings.HotkeyLayout = gesture; break;
        }
        RegisterHotkeys();
        ApplySettingsToView();
        _settings.Save();
    }

    /// <summary>不加修飾鍵的熱鍵會攔截按鍵，不能與口琴鍵或常用遊戲鍵衝突。</summary>
    private static bool IsGameKey(Key key)
    {
        int vk = KeyInterop.VirtualKeyFromKey(key);
        return GameKeyMap.LaneVirtualKeys.Contains(vk)
               || key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9
                   or Key.Space or Key.Tab or Key.Escape or Key.Enter or Key.Back;
    }

    private void RegisterHotkeys()
    {
        if (_hotkeys == null) return;
        _hotkeys.UnregisterAll();
        var errors = new List<string>();
        void Add(string gesture, Action action)
        {
            if (_hotkeys.Register(gesture, action) is { } err) errors.Add(err);
        }
        Add(_settings.HotkeyPlayPause, () => _engine.TogglePlay());
        Add(_settings.HotkeyRestart, () => _engine.Restart());
        Add(_settings.HotkeyToggleOverlay, () => SetOverlayVisible(!_overlay.IsVisible));
        Add(_settings.HotkeyLayout, ToggleLayoutMode);
        HotkeyErrorText.Text = string.Join("\n", errors);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        CompositionTarget.Rendering -= OnFrame;
        SystemEvents.UserPreferenceChanged -= OnSystemThemeChanged;
        if (_overlay.IsVisible || _overlay.LayoutMode) _overlay.SaveBounds();
        _settings.Save();
        _hotkeys?.Dispose();
        _music.Dispose();
        _hits.Dispose();
        _overlay.Close();
    }
}
