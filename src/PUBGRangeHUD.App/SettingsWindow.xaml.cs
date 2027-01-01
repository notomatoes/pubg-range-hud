using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using PUBGRangeHUD.Core;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace PUBGRangeHUD.App;

public partial class SettingsWindow : Window
{
    private HudConfig _config;
    private bool _initializing = true;

    public event Action<HudConfig>? ConfigChanged;
    public event Action? RequestToggleLock;
    public event Action? RequestCaptureNow;
    public event Action? RequestForceRedetectMap;
    public event Action<string>? RequestAnalyzeImageFile;
    public event Action? RequestLoadDemo;
    public event Action? RequestNewRound;

    public SettingsWindow(HudConfig config)
    {
        InitializeComponent();
        _config = config;
        PopulateStaticOptions();
        SyncFromConfig(config);
    }

    private void PopulateStaticOptions()
    {
        _initializing = true;
        CmbMap.Items.Clear();
        foreach (var m in MapCatalog.All)
        {
            string tag = m.HasTopo ? " · 含高程" : "";
            CmbMap.Items.Add(new ComboBoxItem { Content = $"{m.NameZh} ({m.ExtentMeters / 1000.0:0.#}km{tag})", Tag = m.Id });
        }

        CmbPalette.Items.Clear();
        foreach (var (key, val) in SquadPalettes.All)
        {
            CmbPalette.Items.Add(new ComboBoxItem { Content = val.Name, Tag = key });
        }

        CmbMonitor.Items.Clear();
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            string primary = s.Primary ? " [主屏]" : "";
            CmbMonitor.Items.Add(new ComboBoxItem
            {
                Content = $"显示器 {i + 1}: {s.Bounds.Width}×{s.Bounds.Height}{primary}",
                Tag = i.ToString(),
            });
        }
        _initializing = false;
    }

    public void SyncFromConfig(HudConfig config)
    {
        _initializing = true;
        _config = config;

        TglSlot1.IsChecked = config.ShowSlot1;
        TglSlot2.IsChecked = config.ShowSlot2;
        TglSlot3.IsChecked = config.ShowSlot3;
        TglSlot4.IsChecked = config.ShowSlot4;

        SelectByTag(CmbTriggerMode, config.TriggerMode.ToString());
        SelectByTag(CmbTargetMode, config.TargetMode.ToString());
        SelectByTag(CmbMap, config.MapId);
        SelectByTag(CmbSelfSlot, config.SelfSlot.ToString());
        SelectByTag(CmbFps, config.Fps.ToString());
        SelectByTag(CmbPalette, config.Palette);
        SelectByTag(CmbMonitor, config.MonitorIndex.ToString());
        CmbTriggerHotkey.Text = config.TriggerHotkey;

        ChkAutoMap.IsChecked = config.AutoDetectMap;
        ChkEnableWaypointLine.IsChecked = config.EnableWaypointLine;
        ChkAutoOnMN.IsChecked = config.AutoTriggerOnMapKeys;
        ChkEnableManualRefresh.IsChecked = config.EnableManualRefreshHotkey;
        ChkMinimapFallback.IsChecked = config.AllowMinimapScaleFallback;

        SldOpacity.Value = config.OverlayOpacity;
        SldBgOpacity.Value = config.BackgroundOpacity;
        SldFontSize.Value = config.FontSize;
        UpdateSliderLabels();

        ChkShowElev.IsChecked = config.ShowElevation;
        ChkShowElevDelta.IsChecked = config.ShowElevationDelta;
        ChkShowBearing.IsChecked = config.ShowBearing;
        ChkShowDistToMates.IsChecked = config.ShowDistanceToTeammates;
        ChkShowHeader.IsChecked = config.ShowHeader;

        BtnToggleLock.Content = config.OverlayLocked ? "解锁悬浮窗（拖动位置）" : "锁定悬浮窗（鼠标穿透）";
        UpdateRoiLabel();
        _initializing = false;
    }

    public void UpdateDiagnostics(string status, string diag)
    {
        TxtLiveStatus.Text = status;
        TxtDiag.Text = diag;
    }

    private void UpdateSliderLabels()
    {
        TxtOpacity.Text = $"{(int)Math.Round(SldOpacity.Value * 100)}%";
        TxtBgOpacity.Text = $"{(int)Math.Round(SldBgOpacity.Value * 100)}%";
        TxtFontSize.Text = $"{(int)Math.Round(SldFontSize.Value)}px";
    }

    private void UpdateRoiLabel()
    {
        string big = _config.CustomBigMapRoi is { IsValid: true } b
            ? $"大图已校准({b.W:P0}×{b.H:P0})"
            : "大图自动";
        string mini = _config.CustomMinimapRoi is { IsValid: true } m
            ? $"小图已校准({m.W:P0}×{m.H:P0})"
            : "小图自动";
        TxtRoiStatus.Text = $"区域校准：{big} · {mini}";
    }

    private static void SelectByTag(System.Windows.Controls.ComboBox cmb, string tag)
    {
        foreach (ComboBoxItem item in cmb.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                cmb.SelectedItem = item;
                return;
            }
        }
        if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
    }

    private static string? SelectedTag(System.Windows.Controls.ComboBox cmb) =>
        (cmb.SelectedItem as ComboBoxItem)?.Tag?.ToString();

    private static string? ReadEditableCombo(System.Windows.Controls.ComboBox cmb)
    {
        if (cmb.SelectedItem is ComboBoxItem item && item.Content is not null)
            return item.Content.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(cmb.Text) ? null : cmb.Text.Trim();
    }

    private void PushChanges()
    {
        if (_initializing || !IsInitialized) return;

        _config.ShowSlot1 = TglSlot1.IsChecked == true;
        _config.ShowSlot2 = TglSlot2.IsChecked == true;
        _config.ShowSlot3 = TglSlot3.IsChecked == true;
        _config.ShowSlot4 = TglSlot4.IsChecked == true;
        _config.ShowTeammateMatrix = _config.VisibleSlotCount > 1;

        if (Enum.TryParse<TriggerMode>(SelectedTag(CmbTriggerMode), out var tm)) _config.TriggerMode = tm;
        if (Enum.TryParse<RecognitionTargetMode>(SelectedTag(CmbTargetMode), out var target)) _config.TargetMode = target;
        if (SelectedTag(CmbMap) is { } mapId) _config.MapId = mapId;
        if (int.TryParse(SelectedTag(CmbSelfSlot), out int selfSlot)) _config.SelfSlot = selfSlot;
        if (int.TryParse(SelectedTag(CmbFps), out int fps)) _config.Fps = fps;
        if (SelectedTag(CmbPalette) is { } pal) _config.Palette = pal;
        if (int.TryParse(SelectedTag(CmbMonitor), out int mon)) _config.MonitorIndex = mon;
        if (ReadEditableCombo(CmbTriggerHotkey) is { Length: > 0 } hk) _config.TriggerHotkey = hk;

        _config.AutoDetectMap = ChkAutoMap.IsChecked == true;
        _config.EnableWaypointLine = ChkEnableWaypointLine.IsChecked == true;
        _config.AutoTriggerOnMapKeys = ChkAutoOnMN.IsChecked == true;
        _config.EnableManualRefreshHotkey = ChkEnableManualRefresh.IsChecked == true;
        _config.AllowMinimapScaleFallback = ChkMinimapFallback.IsChecked == true;

        _config.OverlayOpacity = Math.Round(SldOpacity.Value, 2);
        _config.BackgroundOpacity = Math.Round(SldBgOpacity.Value, 2);
        _config.FontSize = Math.Round(SldFontSize.Value);

        _config.ShowElevation = ChkShowElev.IsChecked == true;
        _config.ShowElevationDelta = ChkShowElevDelta.IsChecked == true;
        _config.ShowBearing = ChkShowBearing.IsChecked == true;
        _config.ShowDistanceToTeammates = ChkShowDistToMates.IsChecked == true;
        _config.ShowHeader = ChkShowHeader.IsChecked == true;

        UpdateSliderLabels();
        ConfigChanged?.Invoke(_config);
    }

    private void Setting_Changed(object sender, RoutedEventArgs e) => PushChanges();
    private void HotkeyText_LostFocus(object sender, RoutedEventArgs e) => PushChanges();
    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => PushChanges();

    private void BtnSelectAllSlots_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        TglSlot1.IsChecked = TglSlot2.IsChecked = TglSlot3.IsChecked = TglSlot4.IsChecked = true;
        _initializing = false;
        PushChanges();
    }

    private void BtnSelfOnly_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        TglSlot1.IsChecked = _config.SelfSlot == 1;
        TglSlot2.IsChecked = _config.SelfSlot == 2;
        TglSlot3.IsChecked = _config.SelfSlot == 3;
        TglSlot4.IsChecked = _config.SelfSlot == 4;
        _initializing = false;
        PushChanges();
    }

    private void BtnToggleLock_Click(object sender, RoutedEventArgs e) => RequestToggleLock?.Invoke();
    private void BtnCaptureNow_Click(object sender, RoutedEventArgs e) => RequestCaptureNow?.Invoke();
    private void BtnForceRedetectMap_Click(object sender, RoutedEventArgs e) => RequestForceRedetectMap?.Invoke();
    private void BtnLoadDemo_Click(object sender, RoutedEventArgs e) => RequestLoadDemo?.Invoke();
    private void BtnNewRound_Click(object sender, RoutedEventArgs e) => RequestNewRound?.Invoke();

    private void BtnImportImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 PUBG 大地图或 N 键小地图截图",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp|所有文件|*.*",
        };
        if (dlg.ShowDialog(this) == true)
            RequestAnalyzeImageFile?.Invoke(dlg.FileName);
    }

    private void BtnCalibMinimap_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new RegionCalibratorWindow("请框选游戏中按下 N 键放大后的右下角小地图区域（Esc 取消）", _config.MonitorIndex);
        if (dlg.ShowDialog() == true && dlg.SelectedNormalizedRect is { IsValid: true } rect)
        {
            _config.CustomMinimapRoi = rect;
            UpdateRoiLabel();
            ConfigChanged?.Invoke(_config);
        }
    }

    private void BtnCalibBigMap_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new RegionCalibratorWindow("请框选游戏中按下 M 键打开的大地图正方形区域（Esc 取消）", _config.MonitorIndex);
        if (dlg.ShowDialog() == true && dlg.SelectedNormalizedRect is { IsValid: true } rect)
        {
            _config.CustomBigMapRoi = rect;
            UpdateRoiLabel();
            ConfigChanged?.Invoke(_config);
        }
    }

    private void BtnResetRoi_Click(object sender, RoutedEventArgs e)
    {
        _config.CustomBigMapRoi = null;
        _config.CustomMinimapRoi = null;
        UpdateRoiLabel();
        ConfigChanged?.Invoke(_config);
    }

    private void BtnResetPos_Click(object sender, RoutedEventArgs e)
    {
        _config.OverlayLeft = 24;
        _config.OverlayTop = 120;
        ConfigChanged?.Invoke(_config);
    }

    private void BtnHide_Click(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Hide to system tray instead of exiting the HUD
        e.Cancel = true;
        Hide();
    }
}
