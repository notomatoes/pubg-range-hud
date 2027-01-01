using System.Threading;
using System.Windows;
using System.Windows.Threading;
using PUBGRangeHUD.Core;
using Application = System.Windows.Application;

namespace PUBGRangeHUD.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private HudConfig _config = new();
    private MapAssets _assets = null!;
    private RecognitionEngine _engine = null!;
    private SquadTracker _tracker = null!;
    private TrackedSnapshot? _latestSnapshot;

    private OverlayWindow _overlay = null!;
    private SettingsWindow _settings = null!;
    private TrayManager _tray = null!;
    private GlobalKeyboardListener _keyboard = null!;
    private GlobalMouseListener _mouse = null!;

    private DispatcherTimer _uiTimer = null!;
    private CancellationTokenSource _cts = new();
    private int _processingFlag;
    private long _lastMapKeyTriggerMs;
    private volatile bool _bigMapOpen;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) WriteCrashLog(ex);
        };

        _singleInstanceMutex = new Mutex(true, "PUBGRangeHUD_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show("PUBG 战术测距悬浮窗已在运行，请查看桌面右下角系统托盘图标。", "PUBG 测距悬浮窗");
            Shutdown();
            return;
        }

        _config = ConfigStore.Load();
        _assets = new MapAssets();
        _engine = new RecognitionEngine();
        _tracker = new SquadTracker(_config.MapId);

        _overlay = new OverlayWindow();
        _overlay.ApplyConfig(_config);
        _overlay.RequestToggleLock += ToggleLock;
        _overlay.PositionChanged += (left, top) =>
        {
            _config.OverlayLeft = Math.Round(left);
            _config.OverlayTop = Math.Round(top);
            ConfigStore.Save(_config);
        };
        _overlay.Show();

        _settings = new SettingsWindow(_config);
        _settings.ConfigChanged += OnConfigChanged;
        _settings.RequestToggleLock += ToggleLock;
        _settings.RequestCaptureNow += () => TriggerSingleCapture(isManual: true);
        _settings.RequestForceRedetectMap += TriggerForceRedetectMap;
        _settings.RequestAnalyzeImageFile += AnalyzeImageFile;
        _settings.RequestLoadDemo += LoadDemoData;
        _settings.RequestNewRound += ResetRound;

        _tray = new TrayManager();
        _tray.SyncConfig(_config);
        _tray.ToggleLockRequested += () => Dispatcher.Invoke(ToggleLock);
        _tray.ToggleSlotRequested += slot => Dispatcher.Invoke(() =>
        {
            _config.SetSlotVisible(slot, !_config.IsSlotVisible(slot));
            OnConfigChanged(_config);
        });
        _tray.ToggleWaypointLineRequested += () => Dispatcher.Invoke(() =>
        {
            _config.EnableWaypointLine = !_config.EnableWaypointLine;
            OnConfigChanged(_config);
        });
        _tray.ToggleAutoOnMapRequested += () => Dispatcher.Invoke(() =>
        {
            _config.AutoTriggerOnMapKeys = !_config.AutoTriggerOnMapKeys;
            OnConfigChanged(_config);
        });
        _tray.ToggleManualRefreshRequested += () => Dispatcher.Invoke(() =>
        {
            _config.EnableManualRefreshHotkey = !_config.EnableManualRefreshHotkey;
            OnConfigChanged(_config);
        });
        _tray.TriggerModeChanged += mode => Dispatcher.Invoke(() =>
        {
            _config.TriggerMode = mode;
            OnConfigChanged(_config);
        });
        _tray.TargetModeChanged += target => Dispatcher.Invoke(() =>
        {
            _config.TargetMode = target;
            OnConfigChanged(_config);
        });
        _tray.CaptureNowRequested += () => TriggerSingleCapture(isManual: true);
        _tray.ForceRedetectMapRequested += TriggerForceRedetectMap;
        _tray.NewRoundRequested += () => Dispatcher.Invoke(ResetRound);
        _tray.LoadDemoRequested += () => Dispatcher.Invoke(LoadDemoData);
        _tray.OpenSettingsRequested += () => Dispatcher.Invoke(ShowSettings);
        _tray.ExitRequested += () => Dispatcher.Invoke(ExitApp);

        _keyboard = new GlobalKeyboardListener();
        _keyboard.KeyPressed += OnGlobalKeyPressed;
        _keyboard.Start();

        _mouse = new GlobalMouseListener();
        _mouse.RightButtonUp += OnGlobalRightClickUp;
        _mouse.Start();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _uiTimer.Tick += (_, _) => _overlay.ReinforceTopMost();
        _uiTimer.Start();

        RenderHud();

        // Warm up active map pyramid & elevation grid in background so first M/N press is instant
        _ = Task.Run(() =>
        {
            try
            {
                _assets.GetPyramid(_config.MapId);
                _assets.GetElevation(_config.MapId);
            }
            catch { }
        });

        _ = Task.Run(() => RealtimeCaptureLoopAsync(_cts.Token));
    }

    private void OnGlobalKeyPressed(int vk, bool ctrl, bool shift, bool alt)
    {
        if (_exiting) return;

        // Lock / unlock overlay hotkey (default Ctrl+Shift+L)
        if (HotkeyParser.Matches(_config.LockHotkey, 0x4C, vk, ctrl, shift, alt))
        {
            Dispatcher.BeginInvoke(ToggleLock);
            return;
        }

        // Force re-detect map + clear old round state (default Ctrl+F8) - always active!
        if (HotkeyParser.Matches(_config.RedetectMapHotkey, 0x77, vk, ctrl, shift, alt))
        {
            TriggerForceRedetectMap();
            return;
        }

        // Manual refresh hotkey (default F8) - gated by EnableManualRefreshHotkey switch!
        if (_config.EnableManualRefreshHotkey &&
            HotkeyParser.Matches(_config.TriggerHotkey, 0x77, vk, ctrl, shift, alt))
        {
            TriggerSingleCapture(isManual: true);
            return;
        }

        // Esc or Tab closes PUBG's Big Map immediately -> clear _bigMapOpen so normal ADS right-click never triggers
        if (vk is 0x1B or 0x09)
        {
            _bigMapOpen = false;
        }

        // In Hotkey mode: ONLY auto-capture on M/N when AutoTriggerOnMapKeys is ON!
        // When OFF, pressing M/N never auto-captures (only manual F8 refresh triggers).
        bool allowM = _config.TargetMode is RecognitionTargetMode.BigMapOnly or RecognitionTargetMode.Auto;
        bool allowN = _config.TargetMode is RecognitionTargetMode.ExpandedMinimapOnly or RecognitionTargetMode.Auto;
        bool keyMatched = (allowM && vk == 0x4D) || (allowN && vk == 0x4E);
        if (_config.TriggerMode == TriggerMode.Hotkey &&
            _config.AutoTriggerOnMapKeys &&
            !ctrl && !alt &&
            keyMatched &&
            NativeMethods.IsPubgForeground())
        {
            if (vk == 0x4D && _bigMapOpen)
            {
                _bigMapOpen = false;
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now - _lastMapKeyTriggerMs < 300) return;
            _lastMapKeyTriggerMs = now;

            _ = Task.Run(async () =>
            {
                await Task.Delay(230);
                if (!_exiting) TriggerSingleCapture(isManual: true);
            });
        }
    }

    private void OnGlobalRightClickUp(bool altHeld)
    {
        if (_exiting) return;
        // Strictly obey AutoTriggerOnMapKeys: when OFF, right-clicking / Alt+Right-Clicking NEVER auto-triggers!
        if (_config.TriggerMode != TriggerMode.Hotkey || !_config.AutoTriggerOnMapKeys) return;
        if (!NativeMethods.IsPubgForeground()) return;

        bool isWaypointDraw = altHeld && _config.EnableWaypointLine;
        bool isPinOnOpenMap = !altHeld && _bigMapOpen;
        if (!isWaypointDraw && !isPinOnOpenMap) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - _lastMapKeyTriggerMs < 260) return;
        _lastMapKeyTriggerMs = now;

        _ = Task.Run(async () =>
        {
            await Task.Delay(170);
            if (!_exiting) TriggerSingleCapture(isManual: true);
        });
    }

    private async Task RealtimeCaptureLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_config.TriggerMode == TriggerMode.Realtime)
                {
                    await CaptureAndProcessOnceAsync(singleShot: false, isManual: false);
                    int delayMs = Math.Clamp(1000 / Math.Max(1, _config.Fps), 180, 1200);
                    await Task.Delay(delayMs, ct);
                }
                else
                {
                    await Task.Delay(300, ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(600, ct);
            }
        }
    }

    private void TriggerSingleCapture(bool isManual)
    {
        _ = Task.Run(() => CaptureAndProcessOnceAsync(singleShot: true, isManual: isManual, forceRedetectMap: false));
    }

    private void TriggerForceRedetectMap()
    {
        _ = Task.Run(() => CaptureAndProcessOnceAsync(singleShot: true, isManual: true, forceRedetectMap: true));
    }

    private Task CaptureAndProcessOnceAsync(bool singleShot, bool isManual, bool forceRedetectMap = false)
    {
        if (Interlocked.CompareExchange(ref _processingFlag, 1, 0) != 0)
            return Task.CompletedTask;

        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            // Also pass our overlay window bounds as a secondary exclusion mask (on top of WDA_EXCLUDEFROMCAPTURE)
            var screen = ScreenCapture.GetScreen(_config.MonitorIndex);
            var bounds = screen.Bounds;
            _config.OverlayExcludeRect = Dispatcher.Invoke(() =>
            {
                if (!_overlay.IsVisible || bounds.Width <= 0 || bounds.Height <= 0) return null;
                var src = System.Windows.PresentationSource.FromVisual(_overlay);
                double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                double px = _overlay.Left * dpiX - bounds.Left;
                double py = _overlay.Top * dpiY - bounds.Top;
                double pw = Math.Max(40, _overlay.ActualWidth * dpiX);
                double ph = Math.Max(30, _overlay.ActualHeight * dpiY);
                return new NormalizedRect(
                    Math.Clamp((px - 8) / bounds.Width, 0, 1),
                    Math.Clamp((py - 8) / bounds.Height, 0, 1),
                    Math.Clamp((pw + 16) / bounds.Width, 0.01, 1),
                    Math.Clamp((ph + 16) / bounds.Height, 0.01, 1));
            });

            var (rgba, w, h) = ScreenCapture.CaptureMonitorRgba(_config.MonitorIndex, maxDim: 1280);
            ProcessFrame(rgba, w, h, singleShot, isManual, sourceNote: forceRedetectMap ? "强制重识地图" : "实时截屏", forceRedetectMap: forceRedetectMap);
        }
        catch (Exception ex)
        {
            Dispatcher.BeginInvoke(() =>
                _settings.UpdateDiagnostics("截屏异常", $"错误：{ex.Message}"));
        }
        finally
        {
            Thread.CurrentThread.Priority = ThreadPriority.Normal;
            Interlocked.Exchange(ref _processingFlag, 0);
        }
        return Task.CompletedTask;
    }

    private void AnalyzeImageFile(string filePath)
    {
        _ = Task.Run(() =>
        {
            if (Interlocked.CompareExchange(ref _processingFlag, 1, 0) != 0) return;
            try
            {
                var (rgba, w, h) = MapAssets.LoadImageAsRgba(filePath);
                ProcessFrame(rgba, w, h, singleShot: true, isManual: true, sourceNote: System.IO.Path.GetFileName(filePath));
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() =>
                    _settings.UpdateDiagnostics("截图解析失败", ex.Message));
            }
            finally
            {
                Interlocked.Exchange(ref _processingFlag, 0);
            }
        });
    }

    private void ProcessFrame(byte[] rgba, int w, int h, bool singleShot, bool isManual, string sourceNote, bool forceRedetectMap = false)
    {
        if (forceRedetectMap)
        {
            _engine.ResetTracking();
            _tracker.Reset(_config.MapId);
            _latestSnapshot = null;
            _bigMapOpen = false;
            Dispatcher.BeginInvoke(() => _settings.UpdateDiagnostics("强制重识地图中...", "正在扫描全图并重新匹配当前地图..."));
        }

        var result = _engine.AnalyzeFrame(rgba, w, h, _assets, _config, isManualTrigger: isManual, forceRedetectMap: forceRedetectMap);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var snapshot = _tracker.Ingest(result, nowMs, singleShot: singleShot);

        // Only update HUD when a map is actually detected, or when transitioning into hidden state with existing data
        bool hasVisible = result.Capture == CaptureState.MapVisible;
        _bigMapOpen = hasVisible && result.SourceKind == RecognitionSourceKind.BigMap;
        bool mapSwitched = false;
        if (hasVisible)
        {
            _latestSnapshot = snapshot;
            if (!string.Equals(_config.MapId, result.MapId, StringComparison.OrdinalIgnoreCase))
            {
                _config.MapId = result.MapId;
                ConfigStore.Save(_config);
                mapSwitched = true;
            }
        }
        else if (_latestSnapshot is not null && !singleShot)
        {
            _latestSnapshot = snapshot;
        }

        string srcLabel = result.SourceKind switch
        {
            RecognitionSourceKind.BigMap => "M大地图",
            RecognitionSourceKind.ExpandedMinimap => "N键小地图",
            RecognitionSourceKind.ExpandedMinimapFallback => "N键小地图(比例尺)",
            _ => "未见地图",
        };
        int lineCount = snapshot.Lines?.Count ?? 0;
        string lineInfo = lineCount > 0 ? $" / 画线 {lineCount} ({string.Join(", ", snapshot.Lines!.Select(l => $"{l.FlatMeters}m"))})" : "";
        string diagLine = $"[{sourceNote}] {result.Path} · NCC {result.Score:0.000} · {result.ElapsedMs}ms · 队员 {snapshot.Players.Count} / 标点 {snapshot.Markers.Count}{lineInfo}";
        WriteLastDiag($"{DateTime.Now:HH:mm:ss} | {MapCatalog.Resolve(snapshot.MapId).NameZh} · {srcLabel} | {diagLine}");

        Dispatcher.BeginInvoke(() =>
        {
            if (mapSwitched) _settings.SyncFromConfig(_config);
            if (hasVisible || _latestSnapshot is not null || forceRedetectMap) RenderHud();
            _settings.UpdateDiagnostics(
                $"{MapCatalog.Resolve(snapshot.MapId).NameZh} · {srcLabel}",
                diagLine);
        });
    }

    private void LoadDemoData()
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _config.MapId = "Baltic_Main";
        var demoPlayers = new List<TrackedPlayer>
        {
            new(1, 3000, 4000, 0, 0.99, true),
            new(2, 3100, 4000, 0, 0.97, false),
            new(3, 3050, 4150, 0, 0.96, false),
            new(4, 2900, 3920, 0, 0.95, false),
        };
        var demoMarkers = new List<TrackedMarker>
        {
            new("demo-pin-1", 1, 3180, 3820, 0, 0.97),
            new("demo-pin-2", 2, 3300, 3600, 0, 0.96),
            new("demo-pin-3", 3, 3420, 3950, 0, 0.95),
            new("demo-pin-4", 4, 2750, 3650, 0, 0.95),
        };
        _latestSnapshot = new TrackedSnapshot(
            "Baltic_Main", CaptureState.MapVisible, RecognitionSourceKind.BigMap,
            1, true, null, 0, nowMs, 0.99, 12, demoPlayers, demoMarkers);
        RenderHud();
        _settings.SyncFromConfig(_config);
        _settings.UpdateDiagnostics("演示数据 · 艾伦格（4排×4标点）", "第1行：我→1/2/3/4号标点；勾选「显示队友→点位行」后第2/3/4行显示各队友到4个标点的距离");
    }

    private void ResetRound()
    {
        _engine.ResetTracking();
        _tracker.Reset(_config.MapId);
        _latestSnapshot = null;
        RenderHud();
        _settings.UpdateDiagnostics("已清空本局数据", "新一局就绪，等待大地图(M) / 小地图(N) 画面。");
    }

    private void ToggleLock()
    {
        _config.OverlayLocked = !_config.OverlayLocked;
        OnConfigChanged(_config);
    }

    private void OnConfigChanged(HudConfig updated)
    {
        _config = updated;
        ConfigStore.Save(_config);
        _overlay.ApplyConfig(_config);
        _tray.SyncConfig(_config);
        _settings.SyncFromConfig(_config);
        RenderHud();
    }

    private void ShowSettings()
    {
        _settings.SyncFromConfig(_config);
        if (!_settings.IsVisible) _settings.Show();
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
    }

    private void RenderHud()
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string mapId = _latestSnapshot?.MapId ?? _config.MapId;
        var elev = _assets.GetElevation(mapId);
        var state = HudRowBuilder.Build(_latestSnapshot, _config, elev, nowMs);
        _overlay.RenderState(state, _config);
    }

    private static void WriteLastDiag(string line)
    {
        try
        {
            string p = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PUBGRangeHUD", "last_diag.txt");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, line);
        }
        catch { }
    }

    private static void WriteCrashLog(Exception ex)
    {
        try
        {
            string logPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PUBGRangeHUD", "crash.log");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(logPath)!);
            System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _cts.Cancel();
        _uiTimer.Stop();
        _keyboard.Dispose();
        _mouse.Dispose();
        _tray.Dispose();
        _overlay.Close();
        _settings.Hide();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
