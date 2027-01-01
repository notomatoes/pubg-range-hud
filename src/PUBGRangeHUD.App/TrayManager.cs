using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using PUBGRangeHUD.Core;

namespace PUBGRangeHUD.App;

internal sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _itemLock;
    private readonly ToolStripMenuItem _itemSlot1;
    private readonly ToolStripMenuItem _itemSlot2;
    private readonly ToolStripMenuItem _itemSlot3;
    private readonly ToolStripMenuItem _itemSlot4;
    private readonly ToolStripMenuItem _itemEnableLine;
    private readonly ToolStripMenuItem _itemAutoOnMap;
    private readonly ToolStripMenuItem _itemManualHotkey;
    private readonly ToolStripMenuItem _itemRealtime;
    private readonly ToolStripMenuItem _itemHotkey;
    private readonly ToolStripMenuItem _itemTargetAuto;
    private readonly ToolStripMenuItem _itemTargetBig;
    private readonly ToolStripMenuItem _itemTargetMini;
    private readonly Icon _icon;

    public event Action? ToggleLockRequested;
    public event Action<int>? ToggleSlotRequested;
    public event Action? ToggleWaypointLineRequested;
    public event Action? ToggleAutoOnMapRequested;
    public event Action? ToggleManualRefreshRequested;
    public event Action<TriggerMode>? TriggerModeChanged;
    public event Action<RecognitionTargetMode>? TargetModeChanged;
    public event Action? CaptureNowRequested;
    public event Action? ForceRedetectMapRequested;
    public event Action? NewRoundRequested;
    public event Action? LoadDemoRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;

    public TrayManager()
    {
        _icon = CreateCrosshairIcon();

        var menu = new ContextMenuStrip();

        _itemLock = new ToolStripMenuItem("锁定悬浮窗（鼠标穿透）", null, (_, _) => ToggleLockRequested?.Invoke());
        var slotsMenu = new ToolStripMenuItem("显示队员行 (1→2→3→4)");
        _itemSlot1 = new ToolStripMenuItem("显示 1 号位", null, (_, _) => ToggleSlotRequested?.Invoke(1));
        _itemSlot2 = new ToolStripMenuItem("显示 2 号位", null, (_, _) => ToggleSlotRequested?.Invoke(2));
        _itemSlot3 = new ToolStripMenuItem("显示 3 号位", null, (_, _) => ToggleSlotRequested?.Invoke(3));
        _itemSlot4 = new ToolStripMenuItem("显示 4 号位", null, (_, _) => ToggleSlotRequested?.Invoke(4));
        slotsMenu.DropDownItems.AddRange([_itemSlot1, _itemSlot2, _itemSlot3, _itemSlot4]);

        _itemEnableLine = new ToolStripMenuItem("识别画线长度 (Alt+右键)", null, (_, _) => ToggleWaypointLineRequested?.Invoke());
        _itemAutoOnMap = new ToolStripMenuItem("开地图自动识别 (M/N)", null, (_, _) => ToggleAutoOnMapRequested?.Invoke());
        _itemManualHotkey = new ToolStripMenuItem("手动刷新热键 (F8)", null, (_, _) => ToggleManualRefreshRequested?.Invoke());

        _itemRealtime = new ToolStripMenuItem("实时识别模式", null, (_, _) => TriggerModeChanged?.Invoke(TriggerMode.Realtime));
        _itemHotkey = new ToolStripMenuItem("按键触发模式", null, (_, _) => TriggerModeChanged?.Invoke(TriggerMode.Hotkey));

        var targetMenu = new ToolStripMenuItem("识别目标");
        _itemTargetAuto = new ToolStripMenuItem("自动（M大图 + N小图）", null, (_, _) => TargetModeChanged?.Invoke(RecognitionTargetMode.Auto));
        _itemTargetBig = new ToolStripMenuItem("仅大地图 (M)", null, (_, _) => TargetModeChanged?.Invoke(RecognitionTargetMode.BigMapOnly));
        _itemTargetMini = new ToolStripMenuItem("仅 N 键小地图", null, (_, _) => TargetModeChanged?.Invoke(RecognitionTargetMode.ExpandedMinimapOnly));
        targetMenu.DropDownItems.AddRange([_itemTargetAuto, _itemTargetBig, _itemTargetMini]);

        menu.Items.Add(_itemLock);
        menu.Items.Add(slotsMenu);
        menu.Items.Add(_itemEnableLine);
        menu.Items.Add(_itemAutoOnMap);
        menu.Items.Add(_itemManualHotkey);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_itemRealtime);
        menu.Items.Add(_itemHotkey);
        menu.Items.Add(targetMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("立即刷新一次", null, (_, _) => CaptureNowRequested?.Invoke()));
        menu.Items.Add(new ToolStripMenuItem("强制重识地图 (Ctrl+F8)", null, (_, _) => ForceRedetectMapRequested?.Invoke()));
        menu.Items.Add(new ToolStripMenuItem("新一局（清空数据）", null, (_, _) => NewRoundRequested?.Invoke()));
        menu.Items.Add(new ToolStripMenuItem("载入演示数据", null, (_, _) => LoadDemoRequested?.Invoke()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("打开配置页面...", null, (_, _) => OpenSettingsRequested?.Invoke()));
        menu.Items.Add(new ToolStripMenuItem("退出", null, (_, _) => ExitRequested?.Invoke()));

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "PUBG 战术测距悬浮窗（右键菜单 / 双击配置）",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void SyncConfig(HudConfig cfg)
    {
        _itemLock.Checked = cfg.OverlayLocked;
        _itemLock.Text = cfg.OverlayLocked ? "已锁定（点击解锁拖动）" : "锁定悬浮窗（鼠标穿透）";
        _itemSlot1.Checked = cfg.ShowSlot1;
        _itemSlot2.Checked = cfg.ShowSlot2;
        _itemSlot3.Checked = cfg.ShowSlot3;
        _itemSlot4.Checked = cfg.ShowSlot4;
        _itemEnableLine.Checked = cfg.EnableWaypointLine;
        _itemAutoOnMap.Checked = cfg.AutoTriggerOnMapKeys;
        _itemManualHotkey.Checked = cfg.EnableManualRefreshHotkey;
        _itemManualHotkey.Text = $"手动刷新热键 ({cfg.TriggerHotkey})";
        _itemRealtime.Checked = cfg.TriggerMode == TriggerMode.Realtime;
        _itemHotkey.Checked = cfg.TriggerMode == TriggerMode.Hotkey;
        _itemTargetAuto.Checked = cfg.TargetMode == RecognitionTargetMode.Auto;
        _itemTargetBig.Checked = cfg.TargetMode == RecognitionTargetMode.BigMapOnly;
        _itemTargetMini.Checked = cfg.TargetMode == RecognitionTargetMode.ExpandedMinimapOnly;
    }

    private static Icon CreateCrosshairIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(240, 18, 21, 28));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var pen = new Pen(Color.FromArgb(255, 255, 188, 39), 2.4f);
            g.DrawEllipse(pen, 5, 5, 22, 22);
            g.DrawLine(pen, 16, 2, 16, 9);
            g.DrawLine(pen, 16, 23, 16, 30);
            g.DrawLine(pen, 2, 16, 9, 16);
            g.DrawLine(pen, 23, 16, 30, 16);
            using var dot = new SolidBrush(Color.FromArgb(255, 255, 188, 39));
            g.FillEllipse(dot, 13.5f, 13.5f, 5, 5);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
