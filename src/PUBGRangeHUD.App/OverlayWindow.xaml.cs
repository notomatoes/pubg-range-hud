using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PUBGRangeHUD.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace PUBGRangeHUD.App;

public partial class OverlayWindow : Window
{
    private IntPtr _hwnd = IntPtr.Zero;
    private HudConfig _config = new();
    private string _lastRenderKey = "";
    private static readonly DropShadowEffect TextShadow = new()
    {
        Color = Colors.Black,
        BlurRadius = 3,
        ShadowDepth = 1,
        Opacity = 0.95,
    };

    public event Action? RequestToggleLock;
    public event Action<double, double>? PositionChanged;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ExcludeFromScreenCapture(_hwnd);
            ApplyConfig(_config);
        };
    }

    public void ApplyConfig(HudConfig config)
    {
        _config = config;
        Opacity = Math.Clamp(config.OverlayOpacity, 0.2, 1.0);
        Left = config.OverlayLeft;
        Top = config.OverlayTop;

        bool locked = config.OverlayLocked;
        DragBar.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        OuterFrame.BorderBrush = locked ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(150, 255, 188, 39));
        OuterFrame.Background = locked ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(20, 255, 188, 39));

        if (_hwnd != IntPtr.Zero)
            NativeMethods.ApplyOverlayWindowStyles(_hwnd, locked);
    }

    public void ReinforceTopMost()
    {
        if (_hwnd != IntPtr.Zero)
            NativeMethods.ReinforceTopMost(_hwnd);
    }

    public void RenderState(HudDisplayState state, HudConfig config)
    {
        _config = config;
        string renderKey = BuildRenderKey(state, config);
        if (renderKey == _lastRenderKey) return;
        _lastRenderKey = renderKey;

        byte bgAlpha = (byte)Math.Clamp((int)Math.Round(config.BackgroundOpacity * 255), 0, 235);
        var pillBg = new SolidColorBrush(Color.FromArgb(bgAlpha, 12, 15, 20));
        var pillBorder = bgAlpha > 15
            ? new SolidColorBrush(Color.FromArgb((byte)Math.Min(110, bgAlpha / 2 + 15), 255, 255, 255))
            : Brushes.Transparent;

        // Status header is completely hidden unless explicitly enabled by user AND data exists (or unlocked)
        bool showHeader = config.ShowHeader && (state.HasData || !config.OverlayLocked);
        HeaderPill.Background = pillBg;
        HeaderPill.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
        if (showHeader)
        {
            TxtHeaderMap.Text = state.MapName;
            TxtHeaderStatus.Text = $" · {state.StatusText}";
            StatusDot.Fill = state.Capture switch
            {
                CaptureState.MapVisible => new SolidColorBrush(Color.FromRgb(34, 197, 94)),
                CaptureState.Calibrating => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                _ => new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            };
        }

        MyRowsPanel.Children.Clear();
        TeammateRowsPanel.Children.Clear();

        double fontSize = Math.Clamp(config.FontSize, 11, 24);
        var lines = state.PlayerLines;
        if (lines is { Count: > 0 })
        {
            // Render strictly in 1 -> 2 -> 3 -> 4 slot order without scrambling self above slot 1!
            foreach (var pl in lines)
                MyRowsPanel.Children.Add(BuildPlayerHorizontalRow(pl, config, pillBg, pillBorder, fontSize));

            MatrixDivider.Visibility = Visibility.Collapsed;
        }
        else
        {
            foreach (var row in state.MyRows)
                MyRowsPanel.Children.Add(BuildDanmakuRow(row, config, pillBg, pillBorder, fontSize));

            foreach (var row in state.TeammateRows)
                TeammateRowsPanel.Children.Add(BuildDanmakuRow(row, config, pillBg, pillBorder, fontSize * 0.94));

            MatrixDivider.Visibility = state.MyRows.Count > 0 && state.TeammateRows.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // Zero text hints: when locked with no data yet, show only a tiny 14x14 standby crosshair dot so user knows it's locked in place;
        // hides completely the moment any distance row appears!
        LockedStandbyDot.Visibility = !state.HasData && config.OverlayLocked ? Visibility.Visible : Visibility.Collapsed;
    }

    private static UIElement BuildPlayerHorizontalRow(HudPlayerLine line, HudConfig config, Brush bg, Brush borderBrush, double fontSize)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        double iconSize = Math.Round(fontSize * 1.42);
        bool anyStale = line.Items.All(i => i.Stale);

        // Origin player circle badge (shown when teammate rows 2/3/4 are visible so Row 1 / 2 / 3 / 4 align by player!)
        if (line.ShowPlayerBadge && line.PlayerSlot.HasValue)
        {
            panel.Children.Add(CreateCircleBadge(line.PlayerSlot.Value.ToString(), line.PlayerColorHex ?? "#B8C0CE", iconSize));
            panel.Children.Add(new Border
            {
                Width = 1,
                Height = iconSize * 0.72,
                Background = new SolidColorBrush(Color.FromArgb(75, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 7, 0),
            });
        }

        for (int idx = 0; idx < line.Items.Count; idx++)
        {
            var item = line.Items[idx];
            var itemPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = idx > 0 ? new Thickness(12, 0, 0, 0) : new Thickness(0),
            };
            AppendTargetAndDistance(itemPanel, item, config, fontSize, iconSize);
            panel.Children.Add(itemPanel);
        }

        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = bg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0.6),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2.5, 9, 2.5),
            Margin = new Thickness(0, 0, 0, 3),
            Opacity = anyStale ? 0.68 : 1.0,
            Child = panel,
        };
    }

    private static UIElement BuildDanmakuRow(HudRangeRow row, HudConfig config, Brush bg, Brush borderBrush, double fontSize)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        double iconSize = Math.Round(fontSize * 1.42);

        // Origin teammate logo (only for "Teammate -> Target" rows)
        if (row.ShowFromBadge && row.FromSlot.HasValue)
        {
            panel.Children.Add(CreateCircleBadge(row.FromSlot.Value.ToString(), row.FromColorHex ?? "#B8C0CE", iconSize));
            panel.Children.Add(new TextBlock
            {
                Text = "→",
                Foreground = new SolidColorBrush(Color.FromRgb(176, 184, 196)),
                FontSize = fontSize * 0.84,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 3, 0),
                Effect = TextShadow,
            });
        }

        AppendTargetAndDistance(panel, row, config, fontSize, iconSize);

        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = bg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0.6),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2.5, 8, 2.5),
            Margin = new Thickness(0, 0, 0, 3),
            Opacity = row.Stale ? 0.68 : 1.0,
            Child = panel,
        };
    }

    private static void AppendTargetAndDistance(StackPanel panel, HudRangeRow row, HudConfig config, double fontSize, double iconSize)
    {
        // Target point Logo (Teardrop Pin for map marker, Circle for teammate position, Ruler for drawn line)
        string glyph = row.TargetSlot?.ToString() ?? "?";
        UIElement targetLogo = row.TargetKind switch
        {
            EntityKind.Ruler => CreateRulerBadge(row.TargetColorHex, iconSize),
            EntityKind.Marker => CreatePinBadge(glyph, row.TargetColorHex, iconSize, row.TargetSlot is null),
            _ => CreateCircleBadge(glyph, row.TargetColorHex, iconSize),
        };
        panel.Children.Add(targetLogo);

        // Primary distance: show elevation-adjusted mortar range first when available, with raw flat distance in parens: e.g. "361m (原359m)"
        bool hasAdjusted = config.ShowElevation &&
                           row.Mortar is { HasElev: true, Reachable: true, Adjusted: not null } sol0 &&
                           sol0.Status is "ok" or "low" &&
                           sol0.Adjusted.Value != row.FlatMeters;
        int primaryMeters = hasAdjusted ? row.Mortar!.Adjusted!.Value : row.FlatMeters;

        panel.Children.Add(new TextBlock
        {
            Text = $"{primaryMeters}m",
            Foreground = hasAdjusted ? new SolidColorBrush(Color.FromRgb(255, 214, 92)) : Brushes.White,
            FontSize = fontSize + 1,
            FontWeight = FontWeights.Bold,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Effect = TextShadow,
        });

        if (hasAdjusted)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"(原{row.FlatMeters}m)",
                Foreground = new SolidColorBrush(Color.FromRgb(186, 198, 214)),
                FontSize = fontSize * 0.84,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                Effect = TextShadow,
            });
        }

        if (config.ShowElevation && row.Mortar is { HasElev: true } sol)
        {
            if (config.ShowElevationDelta && sol.Dh.HasValue && sol.Dh.Value != 0)
            {
                string dhSign = sol.Dh.Value > 0 ? $"+{sol.Dh.Value}m" : $"−{Math.Abs(sol.Dh.Value)}m";
                Brush dhBrush = sol.Dh.Value > 0
                    ? new SolidColorBrush(Color.FromRgb(248, 178, 93))
                    : new SolidColorBrush(Color.FromRgb(106, 234, 255));
                panel.Children.Add(new TextBlock
                {
                    Text = dhSign,
                    Foreground = dhBrush,
                    FontSize = fontSize * 0.84,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 0),
                    Effect = TextShadow,
                });
            }
        }

        // Optional bearing (OFF by default)
        if (config.ShowBearing)
        {
            panel.Children.Add(new TextBlock
            {
                Text = row.BearingText,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                FontSize = fontSize * 0.84,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0),
                Effect = TextShadow,
            });
        }
    }

    private static UIElement CreateRulerBadge(string hexColor, double size)
    {
        var accent = ParseBrush(hexColor);
        var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 30)),
            BorderBrush = accent,
            BorderThickness = new Thickness(1.3),
            CornerRadius = new CornerRadius(3.5),
        });
        double pad = size * 0.24;
        var canvas = new Canvas { Width = size, Height = size };
        canvas.Children.Add(new Line
        {
            X1 = pad,
            Y1 = size - pad,
            X2 = size - pad,
            Y2 = pad,
            Stroke = accent,
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });
        double dot = Math.Max(3.4, size * 0.20);
        var d1 = new Ellipse { Width = dot, Height = dot, Fill = new SolidColorBrush(Color.FromRgb(34, 197, 94)) };
        Canvas.SetLeft(d1, pad - dot * 0.5);
        Canvas.SetTop(d1, size - pad - dot * 0.5);
        canvas.Children.Add(d1);

        var d2 = new Ellipse { Width = dot, Height = dot, Fill = accent };
        Canvas.SetLeft(d2, size - pad - dot * 0.5);
        Canvas.SetTop(d2, pad - dot * 0.5);
        canvas.Children.Add(d2);

        grid.Children.Add(canvas);
        return grid;
    }

    private static UIElement CreateCircleBadge(string text, string hexColor, double size)
    {
        var fill = ParseBrush(hexColor);
        var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(new Ellipse
        {
            Fill = fill,
            Stroke = new SolidColorBrush(Color.FromRgb(12, 14, 18)),
            StrokeThickness = 1.4,
        });
        grid.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(12, 14, 18)),
            FontSize = Math.Max(9.5, size * 0.56),
            FontWeight = FontWeights.ExtraBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return grid;
    }

    private static UIElement CreatePinBadge(string text, string hexColor, double size, bool isUnknown)
    {
        var fill = ParseBrush(hexColor);
        double w = size;
        double h = size * 1.15;
        var grid = new Grid { Width = w, Height = h, VerticalAlignment = VerticalAlignment.Center };

        string geomData = isUnknown
            ? "M 12,1 L 21,14 L 12,27 L 3,14 Z"
            : "M 12,27 C 7.5,20 3,15 3,10 A 9,9 0 1 1 21,10 C 21,15 16.5,20 12,27 Z";
        var path = new Path
        {
            Data = Geometry.Parse(geomData),
            Fill = fill,
            Stroke = new SolidColorBrush(Color.FromRgb(12, 14, 18)),
            StrokeThickness = 1.6,
            Stretch = Stretch.Uniform,
        };
        grid.Children.Add(path);
        grid.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(12, 14, 18)),
            FontSize = Math.Max(9.0, size * 0.52),
            FontWeight = FontWeights.ExtraBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, isUnknown ? 0 : size * 0.22),
        });
        return grid;
    }

    private static string BuildRenderKey(HudDisplayState s, HudConfig c)
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append(c.OverlayLocked).Append('|')
          .Append(c.BackgroundOpacity).Append('|')
          .Append(c.FontSize).Append('|')
          .Append(c.ShowHeader).Append('|')
          .Append(c.ShowElevation).Append('|')
          .Append(c.ShowElevationDelta).Append('|')
          .Append(c.ShowBearing).Append('|')
          .Append(s.HasData).Append('|');
        if (c.ShowHeader) sb.Append(s.MapName).Append('|').Append(s.StatusText).Append('|');
        if (s.PlayerLines is { Count: > 0 })
        {
            foreach (var pl in s.PlayerLines)
            {
                sb.Append('P').Append(pl.PlayerSlot).Append(pl.ShowPlayerBadge).Append(pl.IsRulerGroup).Append('[');
                foreach (var r in pl.Items)
                    sb.Append(r.TargetKind).Append(r.TargetSlot).Append(':').Append(r.FlatMeters)
                      .Append('/').Append(r.Mortar?.Adjusted).Append('/').Append(r.Mortar?.Dh).Append('/').Append(r.Bearing).Append(r.Stale).Append(',');
                sb.Append(']');
            }
            return sb.ToString();
        }
        foreach (var r in s.MyRows)
            sb.Append('M').Append(r.TargetKind).Append(r.TargetSlot).Append(':').Append(r.FlatMeters)
              .Append('/').Append(r.Mortar?.Adjusted).Append('/').Append(r.Mortar?.Dh).Append('/').Append(r.Bearing).Append(r.Stale).Append(';');
        foreach (var r in s.TeammateRows)
            sb.Append('T').Append(r.FromSlot).Append('>').Append(r.TargetKind).Append(r.TargetSlot).Append(':').Append(r.FlatMeters)
              .Append('/').Append(r.Mortar?.Adjusted).Append('/').Append(r.Mortar?.Dh).Append('/').Append(r.Bearing).Append(r.Stale).Append(';');
        return sb.ToString();
    }

    private static Brush ParseBrush(string hex)
    {
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
        catch
        {
            return Brushes.Gold;
        }
    }

    private void OuterFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.OverlayLocked) return;
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            PositionChanged?.Invoke(Left, Top);
        }
    }

    private void BtnLock_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RequestToggleLock?.Invoke();
    }
}
