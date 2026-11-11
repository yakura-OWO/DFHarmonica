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
    private bool _refreshingCombos;
    private bool _seeking; // 使用者正在拖進度條，不要被狀態更新蓋掉

    public MainWindow()
    {
        ThemeManager.Apply(ParseMode(_settings.ThemeMode), _settings.Palette);
        WriteStrings(_settings.Language);
        InitializeComponent();
        _overlay = new OverlayWindow(_settings);
        _music = new MusicPlayer(() => _engine.Snapshot);
        foreach (var view in Views)
        {
            view.Engine = _engine;
            view.Input = _input;
        }
        BuildPaletteSwatches();
        DropForeignRecentFiles();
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
            InputMethod.SetIsInputMethodEnabled(box, false); // 只用來擷取按鍵，不需要輸入法
            box.PreviewKeyDown += HotkeyBox_PreviewKeyDown;
        }

        _input.LanePressed += OnLanePressed;
        LangSystem.IsChecked = _settings.Language == "System";
        LangZh.IsChecked = _settings.Language == "zh-TW";
        LangEn.IsChecked = _settings.Language == "en";
        _ready = true;
        RefreshLocalizedText();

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
        double dt = Math.Min(now - _lastFrame, PlaybackEngine.MaxFrameSeconds); // 卡頓時不要讓音符一口氣跳過
        _lastFrame = now;

        // 主視窗在前景時不讀鍵：在主介面打字、點按鈕不該被當成演奏
        bool listen = _settings.InputEnabled && !_overlay.LayoutMode && !IsActive;
        if (listen)
        {
            if (!_wasListening) _input.Flush(); // 停止讀鍵期間按過的鍵不算
            _input.Poll();
        }
        else if (_wasListening) _input.Clear();
        _wasListening = listen;
        _engine.Update(dt);
        _overlay.View.Tick();
        if (PlayPage.IsVisible) PreviewView.Tick();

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
        PlayButton.ToolTip = Loc.T(running ? "play.pause" : "play.start");
        if (_engine.Notes.Count == 0)
        {
            StatusText.Text = Loc.T("status.noChart");
            TimeText.Text = "";
            SetSeek(1, 0);
            return;
        }
        string state = _engine.State switch
        {
            PlayState.Idle => Loc.T("status.ready"),
            PlayState.Countdown => Loc.T("status.countdown"),
            PlayState.Playing => Loc.T(_engine.WaitingNote != null ? "status.waiting" : "status.playing"),
            PlayState.Paused => Loc.T("status.paused"),
            PlayState.Finished => Loc.T("status.done"),
            _ => "",
        };
        if (_settings.InputEnabled)
            state += Loc.T("status.hits", _engine.HitCount, _engine.PlayableCount);
        StatusText.Text = state;
        double elapsed = Math.Clamp(_engine.SongTime, 0, _engine.EndTime);
        TimeText.Text = $"{FormatTime(elapsed)} / {FormatTime(_engine.EndTime)}";
        if (!_seeking) SetSeek(Math.Max(_engine.EndTime, 0.1), elapsed);
    }

    private void UpdateInputLive()
    {
        if (!_settings.InputEnabled)
        {
            InputLiveText.Text = Loc.T("input.off");
            return;
        }
        var keys = Enumerable.Range(0, GameKeyMap.LaneCount)
            .Where(i => _input.LaneDown[i])
            .Select(i => GameKeyMap.LaneLabels[i])
            .ToList();
        var mods = _input.ModsDown;
        if (mods.HasFlag(Mods.Low)) keys.Add(Loc.T("input.left"));
        if (mods.HasFlag(Mods.High)) keys.Add(Loc.T("input.right"));
        if (mods.HasFlag(Mods.Sharp)) keys.Add(Loc.T("input.middle"));
        InputLiveText.Text = Loc.T("input.live", keys.Count > 0 ? string.Join(" + ", keys) : Loc.T("input.none"), _input.PressCount);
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
            ? Loc.T("input.elevated")
            : Loc.T("input.notElevated");
        ElevationText.SetResourceReference(TextBlock.ForegroundProperty, elevated ? "SuccessBrush" : "DangerBrush");
        ElevateButton.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        _overlay.SaveBounds();
        _settings.Save();
        var app = (App)Application.Current;
        app.ReleaseInstance(); // 先讓出「正在執行」的登記，新的程序才啟動得了
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Win32Exception)
        {
            app.ClaimInstance();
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
            Filter = Loc.T("file.midiFilter"),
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

    /// <summary>先確認是可讀的 MIDI，再複製進曲庫；回傳解析好的曲子，路徑已改成曲庫裡的那份。</summary>
    private MidiSong? TryImport(string source, bool showError)
    {
        try
        {
            var song = MidiReader.Load(source);
            song.FilePath = _library.Import(source);
            return song;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or UnauthorizedAccessException)
        {
            if (showError)
                MessageBox.Show(this, $"{Path.GetFileName(source)}\n{ex.Message}", Loc.T("err.importTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private void ImportAndLoad(string source)
    {
        if (TryImport(source, showError: true) is { } song) LoadSong(song.FilePath, song);
    }

    /// <param name="parsed">剛匯入時已經解析好的曲子，有的話就不再讀一次檔案。</param>
    private void LoadSong(string path, MidiSong? parsed = null)
    {
        try
        {
            _song = parsed ?? MidiReader.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Loc.T("err.openTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _settings.AddRecent(path);
        _settings.Save();
        RefreshLibrary();
        UpdateSongHeader();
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
        UpdateSongHeader();
    }

    private void DeleteSong_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path) return;
        var answer = MessageBox.Show(this,
            Loc.T("song.deleteConfirm", Path.GetFileNameWithoutExtension(path)),
            Loc.T("song.deleteTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;

        if (_song != null && string.Equals(_song.FilePath, path, StringComparison.OrdinalIgnoreCase))
            UnloadSong();
        if (!_library.Delete(path))
        {
            MessageBox.Show(this, Loc.T("err.deleteFailed"), Loc.T("song.deleteTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _settings.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _settings.Save();
        RefreshLibrary();
    }

    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_library.Folder);
        // 用 Windows 資料夾裡的 explorer.exe 完整路徑，不靠搜尋路徑找執行檔
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer, $"\"{_library.Folder}\"") { UseShellExecute = false });
    }

    /// <summary>
    /// 最近清單只留曲庫資料夾裡的檔案。設定檔可能被改過或來自別人，
    /// 裡面的其他路徑（包含網路位置）一律丟掉，不去檢查或讀取。
    /// </summary>
    private void DropForeignRecentFiles()
    {
        if (_settings.RecentFiles.RemoveAll(p => !_library.Contains(p)) > 0)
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
                string detail = Loc.T("library.detail", info.Length / 1024.0, info.CreationTime);
                return new LibraryItem(Path.GetFileNameWithoutExtension(f), f,
                    current ? Loc.T("library.current") + detail : detail, current ? "\uE768" : "\uE8D6");
            })
            .ToList();
        LibraryList.ItemsSource = items;
        LibraryEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibrarySubText.Text = Loc.T("library.sub", items.Count);
    }

    public sealed record LibraryItem(string Name, string Path, string Info, string Icon);

    private void VoiceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingCombos) return;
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
        string text = Loc.T("chart.info", chart.Count, withMods, FormatTime(_engine.EndTime))
                      + (outOfRange > 0 ? Loc.T("chart.outOfRange", outOfRange) : "");
        if (_music.Mode == MusicMode.Accompaniment && !_music.HasAccompaniment)
            text += Loc.T("chart.singleVoice");
        ChartInfoText.Text = text;
    }

    private void UpdateTransposeText() =>
        TransposeText.Text = _transpose == 0 ? "0" : Loc.T("transpose.value", _transpose);

    // ───────────── 播放 ─────────────

    private void Play_Click(object sender, RoutedEventArgs e) => _engine.TogglePlay();
    private void Restart_Click(object sender, RoutedEventArgs e) => _engine.Restart();

    private void SeekSlider_DragStart(object sender, MouseButtonEventArgs e) => _seeking = true;

    private void SeekSlider_DragEnd(object sender, EventArgs e) => _seeking = false;

    private bool _settingSeek;

    /// <summary>
    /// 由程式更新進度條。縮小上限時 WPF 會把目前值壓進範圍並觸發 ValueChanged，
    /// 所以上限和位置都要在旗標保護下設定，才不會被當成使用者跳轉。
    /// </summary>
    private void SetSeek(double maximum, double value)
    {
        _settingSeek = true;
        try
        {
            SeekSlider.Maximum = maximum;
            SeekSlider.Value = value;
        }
        finally
        {
            _settingSeek = false;
        }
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
        UpdateLayoutButtons();
        if (!_overlay.LayoutMode) _settings.Save();
    }

    private void MusicModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingCombos) return;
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
        _hits.KeepReady = on && _settings.InputEnabled;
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
        LookAheadText.Text = Loc.T("lookAhead.value", _settings.LookAheadSeconds);
        OpacityText.Text = $"{_settings.OverlayOpacity:P0}";
        BackgroundText.Text = $"{_settings.BackgroundOpacity:P0}";
        NoteOpacityText.Text = $"{_settings.NoteOpacity:P0}";
        MusicVolumeText.Text = $"{_settings.MusicVolume:P0}";
        HitVolumeText.Text = $"{_settings.HitSoundVolume:P0}";
        _music.Volume = _settings.MusicVolume;
        _hits.Volume = _settings.HitSoundVolume;
        _hits.KeepReady = _settings.HitSoundEnabled && _settings.InputEnabled;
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
            view.InvalidateVisual();
        }
        _overlay.Opacity = _settings.OverlayOpacity;
    }

    // ───────────── 頁面與主題 ─────────────

    private void Lang_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.Language = sender == LangZh ? "zh-TW" : sender == LangEn ? "en" : "System";
        _settings.Save();
        WriteStrings(_settings.Language);
        RefreshLocalizedText();
    }

    /// <summary>把目前語言的文字寫進資源，XAML 以 DynamicResource 取用。</summary>
    private static void WriteStrings(string language)
    {
        Loc.SetLanguage(language);
        var res = Application.Current.Resources;
        foreach (var key in Loc.Keys) res["L." + key] = Loc.T(key);
    }

    /// <summary>更新由程式碼設定、不會自動跟著資源變動的文字。</summary>
    private void RefreshLocalizedText()
    {
        VersionText.Text = Loc.T("app.version", typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "");
        AudioDeviceText.Text = (_music.Available ? Loc.T("audio.music", _music.DeviceName ?? "") : Loc.T("audio.noMusic"))
                               + (_hits.Available ? "" : "\n" + Loc.T("audio.noHit"));
        UpdateElevationText();
        UpdateTransposeText();
        UpdateSongHeader();
        UpdateLayoutButtons();
        ApplySettingsToView();
        SyncThemeControls();
        RefreshLibrary();
        RefreshBackgroundGallery();
        RegisterHotkeys();
        UpdateStatus();
        UpdateInputLive();

        // 下拉選單顯示的是選取當下的文字，要重新選取才會更新
        _refreshingCombos = true;
        foreach (ComboBoxItem item in MusicModeBox.Items)
            item.Content = Loc.T("music." + item.Tag);
        int mode = MusicModeBox.SelectedIndex;
        MusicModeBox.SelectedIndex = -1;
        MusicModeBox.SelectedIndex = mode;
        if (_song != null)
        {
            var voice = VoiceBox.SelectedItem;
            VoiceBox.ItemsSource = null;
            VoiceBox.ItemsSource = _song.Voices;
            VoiceBox.SelectedItem = voice;
        }
        _refreshingCombos = false;
    }

    private void UpdateSongHeader()
    {
        SongTitleText.Text = _song?.Title ?? Loc.T("song.none");
        SongTitleText.ToolTip = _song?.FilePath;
        if (_song == null) ChartInfoText.Text = Loc.T("song.hint");
        else UpdateChartInfo();
    }

    private void UpdateLayoutButtons()
    {
        bool on = _overlay.LayoutMode;
        LayoutButton.Content = Loc.T(on ? "layout.done" : "overlay.layout");
        LayoutQuickButton.Content = on ? "\uE73E" : "\uE7C2";
        LayoutQuickButton.ToolTip = Loc.T(on ? "layout.done" : "overlay.layoutTip");
    }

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
                Name = "Palette" + p.Key,
            };
            rb.SetResourceReference(ContentProperty, "L.palette." + p.Key);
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
        QuickThemeText.Text = Loc.T(dark ? "theme.toLight" : "theme.toDark");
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
            Filter = Loc.T("file.imageFilter"),
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;

        string? last = null;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                LoadBitmap(file, 240); // 先確認讀得出來（以縮圖尺寸解碼）
                last = _backgrounds.Import(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                           or FileFormatException or ArgumentException)
            {
                MessageBox.Show(this, Loc.T("bg.importError", Path.GetFileName(file), ex.Message), Loc.T("settings.background"),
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
            Loc.T("bg.deleteConfirm", Path.GetFileName(path)),
            Loc.T("bg.deleteTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;

        bool inUse = string.Equals(_settings.BackgroundImage, path, StringComparison.OrdinalIgnoreCase);
        if (inUse) SelectBackground(null);
        _thumbnails.Remove(path);
        if (!_backgrounds.Delete(path))
            MessageBox.Show(this, Loc.T("err.deleteFailed"), Loc.T("bg.deleteTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshBackgroundGallery();
    }

    private const long MaxImageBytes = 50L * 1024 * 1024;
    private const long MaxImagePixels = 50_000_000;

    /// <summary>
    /// 讀取圖片。解碼前先只讀檔頭檢查檔案大小與像素數，超過上限就丟出
    /// <see cref="NotSupportedException"/>，避免小檔案、超大尺寸的圖片吃光記憶體。
    /// </summary>
    /// <param name="maxSide">解碼後長、寬的上限（像素）。只縮小不放大，縮圖用小尺寸省記憶體。</param>
    private static BitmapImage LoadBitmap(string path, int maxSide = 2560)
    {
        bool tooLarge = new FileInfo(path).Length > MaxImageBytes;
        int width = 0, height = 0;
        if (!tooLarge)
        {
            using var stream = File.OpenRead(path);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            (width, height) = (frame.PixelWidth, frame.PixelHeight);
            tooLarge = width <= 0 || height <= 0 || (long)width * height > MaxImagePixels;
        }
        if (tooLarge)
            throw new NotSupportedException(Loc.T("bg.tooLarge", MaxImageBytes / (1024 * 1024), MaxImagePixels / 1_000_000));

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path);
        bmp.CacheOption = BitmapCacheOption.OnLoad; // 讀完就放開檔案，之後才能刪除
        // 只指定長邊，另一邊由解碼器等比例算出，而且不超過原始大小。
        // 若一律指定寬度，細長的直圖會被放大，或因寬度最少 1 像素而讓高度幾乎沒縮小。
        if (width >= height) bmp.DecodePixelWidth = Math.Min(width, maxSide);
        else bmp.DecodePixelHeight = Math.Min(height, maxSide);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void ApplyBackground()
    {
        // 背景只用圖庫資料夾裡的檔案；設定檔指向別處（包含網路位置）時當成沒有背景，不去讀它
        if (_settings.BackgroundImage != null && !_backgrounds.Contains(_settings.BackgroundImage))
            _settings.BackgroundImage = null;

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
            ToolTip = Loc.T("bg.addTip"),
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "\uE710", Style = (Style)FindResource("Icon"), FontSize = 16,
                        HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = Loc.T("bg.add"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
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
            ToolTip = path == null ? Loc.T("bg.noneTip") : Path.GetFileName(path),
            BorderThickness = new Thickness(selected ? 3 : 1),
        };
        if (selected) face.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");

        if (path == null)
        {
            face.Content = new TextBlock { Text = Loc.T("bg.none"), FontSize = 12 };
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
                face.Content = new TextBlock { Text = Loc.T("bg.unreadable"), FontSize = 11 };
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
                ToolTip = Loc.T("bg.deleteTip"),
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
        // 輸入法開著時，字母與數字鍵會以 ImeProcessed 回報，真正的按鍵在 ImeProcessedKey
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        var gesture = HotkeyManager.FormatGesture(key, Keyboard.Modifiers);
        if (gesture == null) return;

        if (Keyboard.Modifiers == ModifierKeys.None && IsGameKey(key))
        {
            HotkeyErrorText.Text = Loc.T("hotkey.gameKey", gesture);
            return;
        }
        if (HotkeyBoxes.Any(other => other != box && string.Equals(other.Text, gesture, StringComparison.OrdinalIgnoreCase)))
        {
            HotkeyErrorText.Text = Loc.T("hotkey.duplicate", gesture);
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
