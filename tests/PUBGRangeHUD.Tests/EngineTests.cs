using PUBGRangeHUD.Core;
using Xunit;

namespace PUBGRangeHUD.Tests;

public class EngineTests
{
    private static string FindAssetsRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            string cand = Path.Combine(dir, "assets");
            if (File.Exists(Path.Combine(cand, "baked", "thumbs.bin")) ||
                Directory.Exists(Path.Combine(cand, "maps")))
                return cand;
            dir = Directory.GetParent(dir)!.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate assets/baked or assets/maps");
    }

    private static (byte[] Rgba, int Width, int Height) UnpackPyramidRgb(ReferencePyramid refMap, int targetSize = 1024)
    {
        int src = refMap.HiRgbSize;
        var srcRgba = new byte[src * src * 4];
        for (int i = 0; i < src * src; i++)
        {
            ushort p = refMap.Rgb565Hi[i];
            int o = i * 4;
            srcRgba[o] = (byte)(((p >> 11) & 31) * 255 / 31);
            srcRgba[o + 1] = (byte)(((p >> 5) & 63) * 255 / 63);
            srcRgba[o + 2] = (byte)((p & 31) * 255 / 31);
            srcRgba[o + 3] = 255;
        }
        if (src == targetSize) return (srcRgba, src, src);
        return (RecognitionEngine.ResampleRgba(srcRgba, src, src, targetSize, targetSize), targetSize, targetSize);
    }

    private static void SetPx(byte[] rgba, int w, int h, double x, double y, byte r, byte g, byte b, double alpha = 1.0)
    {
        int ix = (int)Math.Round(x);
        int iy = (int)Math.Round(y);
        if (ix < 0 || iy < 0 || ix >= w || iy >= h) return;
        int o = (iy * w + ix) * 4;
        rgba[o] = (byte)Math.Round(rgba[o] * (1 - alpha) + r * alpha);
        rgba[o + 1] = (byte)Math.Round(rgba[o + 1] * (1 - alpha) + g * alpha);
        rgba[o + 2] = (byte)Math.Round(rgba[o + 2] * (1 - alpha) + b * alpha);
        rgba[o + 3] = 255;
    }

    private static void DrawPlayer(byte[] rgba, int w, int h, double cx, double cy, (byte R, byte G, byte B) rgb, double radius = 8, bool isSelf = false)
    {
        if (isSelf)
        {
            for (int dy = (int)(-radius - 6); dy <= (int)(-radius + 1); dy++)
            {
                int half = Math.Max(1, (int)Math.Round((-radius - dy + 2) / 7.0 * 4));
                for (int dx = -half; dx <= half; dx++)
                    SetPx(rgba, w, h, cx + dx, cy + dy, 248, 250, 255, 0.85);
            }
        }
        for (int dy = (int)(-radius - 2); dy <= (int)(radius + 2); dy++)
        {
            for (int dx = (int)(-radius - 2); dx <= (int)(radius + 2); dx++)
            {
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= radius + 1.5 && d > radius - 0.5)
                    SetPx(rgba, w, h, cx + dx, cy + dy, 12, 14, 18);
                else if (d <= radius - 0.5)
                {
                    if (Math.Abs(dx) <= 1.5 && Math.Abs(dy) <= 3)
                        SetPx(rgba, w, h, cx + dx, cy + dy, 250, 250, 250);
                    else
                        SetPx(rgba, w, h, cx + dx, cy + dy, rgb.R, rgb.G, rgb.B);
                }
            }
        }
    }

    private static void DrawPin(byte[] rgba, int w, int h, double tipX, double tipY, (byte R, byte G, byte B) rgb, double height = 24, double headRadius = 7.5)
    {
        double headCy = tipY - height + headRadius;
        for (int py = (int)Math.Floor(tipY - height - 2); py <= (int)Math.Ceiling(tipY + 1); py++)
        {
            for (int px = (int)Math.Floor(tipX - headRadius - 2); px <= (int)Math.Ceiling(tipX + headRadius + 2); px++)
            {
                double dyHead = py - headCy;
                double dx = px - tipX;
                bool inHead = Math.Sqrt(dx * dx + dyHead * dyHead) <= headRadius;
                bool inTail = false;
                if (py >= headCy && py <= tipY)
                {
                    double t = (tipY - py) / Math.Max(1.0, tipY - headCy);
                    if (Math.Abs(dx) <= t * headRadius * 0.92) inTail = true;
                }
                if (inHead || inTail)
                {
                    double dHead = Math.Sqrt(dx * dx + dyHead * dyHead);
                    bool nearEdge =
                        (py <= headCy && dHead > headRadius - 1.4) ||
                        (py > headCy && Math.Abs(dx) > (tipY - py) / Math.Max(1.0, tipY - headCy) * headRadius * 0.92 - 1.3);
                    if (nearEdge) SetPx(rgba, w, h, px, py, 12, 14, 18);
                    else SetPx(rgba, w, h, px, py, rgb.R, rgb.G, rgb.B);
                }
            }
        }
    }

    private static byte[] ComposeBigMapScreen(byte[] mapRgba, int mapSize, int screenW = 1280, int screenH = 720, int side = 676)
    {
        var frame = new byte[screenW * screenH * 4];
        for (int i = 0; i < frame.Length; i += 4)
        {
            frame[i] = 13; frame[i + 1] = 15; frame[i + 2] = 19; frame[i + 3] = 255;
        }
        var scaled = RecognitionEngine.ResampleRgba(mapRgba, mapSize, mapSize, side, side);
        int ox = (screenW - side) / 2;
        int oy = (screenH - side) / 2;
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int s = (y * side + x) * 4;
                int d = ((oy + y) * screenW + (ox + x)) * 4;
                frame[d] = scaled[s]; frame[d + 1] = scaled[s + 1]; frame[d + 2] = scaled[s + 2]; frame[d + 3] = 255;
            }
        // Overlay blue zone ring to verify zero false positives
        double zcx = ox + side * 0.51, zcy = oy + side * 0.49, zr = side * 0.35;
        for (int a = 0; a < 900; a++)
        {
            double th = a * Math.PI / 450.0;
            SetPx(frame, screenW, screenH, zcx + Math.Cos(th) * zr, zcy + Math.Sin(th) * zr, 45, 148, 255, 0.85);
            SetPx(frame, screenW, screenH, zcx + Math.Cos(th) * zr + 1, zcy + Math.Sin(th) * zr, 45, 148, 255, 0.85);
        }
        return frame;
    }

    [Fact]
    public void Ballistics_And_RealElevationAssets_MatchSpec()
    {
        var assets = new MapAssets(FindAssetsRoot());
        foreach (string id in new[] { "Baltic_Main", "Desert_Main", "Tiger_Main", "Neon_Main" })
        {
            var elev = assets.GetElevation(id);
            Assert.NotNull(elev);
            double? z = elev!.Sample(8160, 4080, 4080);
            Assert.True(z.HasValue && double.IsFinite(z.Value));
        }

        // Spec 4.3 exact values
        var (m1, b1) = Ballistics.Measure(3000, 4000, 3300, 3600);
        Assert.Equal(500, m1);
        Assert.Equal(37, b1);

        var (m2, b2) = Ballistics.Measure(3100, 4000, 3300, 3600);
        Assert.Equal(447, m2);
        Assert.Equal(27, b2);

        // Uphill increases dial range; downhill decreases it; impossible uphill returns unreachable
        var up = Ballistics.MortarRange(400, 10, 60);
        Assert.Equal(417, up.Adjusted);
        Assert.Equal(50, up.Dh);

        var down = Ballistics.MortarRange(400, 60, 10);
        Assert.Equal(386, down.Adjusted);

        var impossible = Ballistics.MortarRange(680, 0, 25);
        Assert.False(impossible.Reachable);
        Assert.Equal("unreachable", impossible.Status);
    }

    [Fact]
    public void BigMap_RealErangel_FullAndZoomed_RecognizesSquadAndBuildsConciseHudRows()
    {
        var assets = new MapAssets(FindAssetsRoot());
        var (baseRgba, w, h) = UnpackPyramidRgb(assets.GetPyramid("Baltic_Main"), 1024);
        int extent = 8160;

        // 1x full real Erangel map (1024x1024) with 3 squad players and 2 pins at realistic PUBG icon sizes
        var scene = (byte[])baseRgba.Clone();
        double iconScale = w / 512.0;
        DrawPlayer(scene, w, h, 3000.0 / extent * w, 4000.0 / extent * h, (247, 209, 23), 7 * iconScale, isSelf: true);
        DrawPlayer(scene, w, h, 3600.0 / extent * w, 4000.0 / extent * h, (243, 112, 33), 7 * iconScale);
        DrawPlayer(scene, w, h, 4700.0 / extent * w, 3450.0 / extent * h, (47, 164, 255), 7 * iconScale);
        DrawPin(scene, w, h, 3300.0 / extent * w, 3600.0 / extent * h, (243, 112, 33), 22 * iconScale, 7 * iconScale);
        DrawPin(scene, w, h, 5200.0 / extent * w, 3000.0 / extent * h, (47, 164, 255), 22 * iconScale, 7 * iconScale);

        var screen = ComposeBigMapScreen(scene, w);
        var engine = new RecognitionEngine();
        var cfg = new HudConfig
        {
            MapId = "Baltic_Main", AutoDetectMap = true, TargetMode = RecognitionTargetMode.Auto,
            SelfSlot = 1, ShowSlot1 = true, ShowSlot2 = true, ShowSlot3 = true, ShowSlot4 = true,
        };

        var res = engine.AnalyzeFrame(screen, 1280, 720, assets, cfg);
        Assert.Equal(CaptureState.MapVisible, res.Capture);
        Assert.Equal(RecognitionSourceKind.BigMap, res.SourceKind);
        Assert.Equal("Baltic_Main", res.MapId);
        Assert.Equal(3, res.Players.Count);
        Assert.Equal(2, res.Markers.Count);

        var p1 = res.Players.First(p => p.Id == 1);
        var m2 = res.Markers.First(m => m.OwnerId == 2);
        Assert.True(Math.Sqrt((p1.X - 3000) * (p1.X - 3000) + (p1.Y - 4000) * (p1.Y - 4000)) < 35);
        Assert.True(Math.Sqrt((m2.X - 3300) * (m2.X - 3300) + (m2.Y - 3600) * (m2.Y - 3600)) < 45);

        // Verify HudRowBuilder outputs strictly ordered 1 -> 2 -> 3 rows AND respects individual ShowSlot1..4 checkboxes!
        var tracker = new SquadTracker("Baltic_Main");
        var snap = tracker.Ingest(res, 10_000, singleShot: true);
        var elev = assets.GetElevation("Baltic_Main");
        var hud = HudRowBuilder.Build(snap, cfg, elev, 10_000);

        Assert.True(hud.HasData);
        Assert.NotNull(hud.PlayerLines);
        Assert.Equal(3, hud.PlayerLines!.Count); // Slots 1, 2, 3 in strict ascending order!
        Assert.Equal(new int?[] { 1, 2, 3 }, hud.PlayerLines.Select(l => l.PlayerSlot).ToArray());
        Assert.Equal(2, hud.PlayerLines[0].Items.Count);
        Assert.Equal(2, hud.PlayerLines[1].Items.Count);
        Assert.Equal(2, hud.PlayerLines[2].Items.Count);
        Assert.All(hud.MyRows, r => Assert.Equal(EntityKind.Marker, r.TargetKind));
        Assert.All(hud.MyRows, r => Assert.True(r.Mortar?.HasElev));
        Assert.Equal(4, hud.TeammateRows.Count); // 2 teammates * 2 pins

        // Even when SelfSlot is 3, row order MUST stay strictly 1 -> 2 -> 3 (never scrambled!)
        var snapSelf3 = snap with { SelfId = 3 };
        var hudSelf3 = HudRowBuilder.Build(snapSelf3, cfg, elev, 10_000);
        Assert.Equal(new int?[] { 1, 2, 3 }, hudSelf3.PlayerLines!.Select(l => l.PlayerSlot).ToArray());

        // Individual slot toggles: check ONLY slot 1 and slot 3 -> shows ONLY [1, 3] in order!
        cfg.ShowSlot2 = false;
        cfg.ShowSlot4 = false;
        var hud13 = HudRowBuilder.Build(snap, cfg, elev, 10_000);
        Assert.Equal(new int?[] { 1, 3 }, hud13.PlayerLines!.Select(l => l.PlayerSlot).ToArray());

        // Only slot 1 enabled -> single clean row without redundant player badge
        cfg.ShowSlot3 = false;
        var hudSelfOnly = HudRowBuilder.Build(snap, cfg, elev, 10_000);
        Assert.Single(hudSelfOnly.PlayerLines!);
        Assert.False(hudSelfOnly.PlayerLines![0].ShowPlayerBadge);
        Assert.Equal(2, hudSelfOnly.PlayerLines[0].Items.Count);
    }

    [Fact]
    public void ExpandedMinimap_NKey_RealErangel_LocatesWorldCoordsElevationAndRetainsBigMapPins()
    {
        var assets = new MapAssets(FindAssetsRoot());
        var (baseRgba, bw, bh) = UnpackPyramidRgb(assets.GetPyramid("Baltic_Main"), 1024);
        int extent = 8160;

        // Synthesize 1280x720 gameplay frame (sky+ground background) with N-expanded minimap in bottom-right corner
        int screenW = 1280, screenH = 720;
        var screen = new byte[screenW * screenH * 4];
        for (int y = 0; y < screenH; y++)
            for (int x = 0; x < screenW; x++)
            {
                int o = (y * screenW + x) * 4;
                bool sky = y < screenH / 2;
                screen[o] = (byte)(sky ? 125 : 70);
                screen[o + 1] = (byte)(sky ? 160 : 85);
                screen[o + 2] = (byte)(sky ? 205 : 58);
                screen[o + 3] = 255;
            }

        // N-expanded minimap centered on self = (3800, 4100), span = 420m x 420m (real PUBG N-map scale!)
        double selfX = 3800, selfY = 4100, span = 420;
        double cropX0 = selfX - span / 2;
        double cropY0 = selfY - span / 2;
        var cropRoi = new PixelRect(
            (int)Math.Round(cropX0 / extent * bw),
            (int)Math.Round(cropY0 / extent * bh),
            (int)Math.Round(span / extent * bw),
            (int)Math.Round(span / extent * bh),
            "crop");

        int side = (int)Math.Round(screenH * 0.424);
        var miniPatch = RecognitionEngine.ResampleRgba(baseRgba, bw, bh, side, side, cropRoi);

        // Place self at exact center, teammate 2 at (3890, 4150), and teammate 2's pin at (3940, 3970)
        DrawPlayer(miniPatch, side, side, side * 0.5, side * 0.5, (247, 209, 23), 7, isSelf: true);
        DrawPlayer(miniPatch, side, side, (3890 - cropX0) / span * side, (4150 - cropY0) / span * side, (243, 112, 33), 7);
        DrawPin(miniPatch, side, side, (3940 - cropX0) / span * side, (3970 - cropY0) / span * side, (243, 112, 33), 22, 7);

        int ox = screenW - side - (int)Math.Round(screenH * 0.0333);
        int oy = screenH - side - (int)Math.Round(screenH * 0.0278);
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int s = (y * side + x) * 4;
                int d = ((oy + y) * screenW + (ox + x)) * 4;
                screen[d] = miniPatch[s]; screen[d + 1] = miniPatch[s + 1]; screen[d + 2] = miniPatch[s + 2]; screen[d + 3] = 255;
            }

        var engine = new RecognitionEngine();
        var cfg = new HudConfig
        {
            MapId = "Baltic_Main",
            AutoDetectMap = false,
            TargetMode = RecognitionTargetMode.Auto,
            SelfSlot = 1,
        };

        // First seed a far-away marker from an earlier Big Map (M) look at (5600, 3200)
        var tracker = new SquadTracker("Baltic_Main");
        tracker.Ingest(new FrameRecognitionResult(
            CaptureState.MapVisible, RecognitionSourceKind.BigMap, "Baltic_Main",
            new ViewportRect(0, 0, 8160, 8160, 1, 0.9, true, new PixelRect(0, 0, 500, 500, "big"), "big"),
            1, true,
            [new DetectedPlayer(1, 3780, 4120, 0.99)],
            [new DetectedMarker(3, 5600, 3200, 0.95)],
            0.9, 20, "big"), 1000, singleShot: true);

        // Now recognize the N-expanded minimap frame!
        var res = engine.AnalyzeFrame(screen, screenW, screenH, assets, cfg);
        Assert.Equal(CaptureState.MapVisible, res.Capture);
        Assert.Equal(RecognitionSourceKind.ExpandedMinimap, res.SourceKind);
        Assert.True(res.HasWorldCoords);

        var p1 = res.Players.First(p => p.Id == 1);
        var p2 = res.Players.First(p => p.Id == 2);
        var pin2 = res.Markers.First(m => m.OwnerId == 2);

        double errSelf = Math.Sqrt((p1.X - selfX) * (p1.X - selfX) + (p1.Y - selfY) * (p1.Y - selfY));
        double errP2 = Math.Sqrt((p2.X - 3890) * (p2.X - 3890) + (p2.Y - 4150) * (p2.Y - 4150));
        double errPin2 = Math.Sqrt((pin2.X - 3940) * (pin2.X - 3940) + (pin2.Y - 3970) * (pin2.Y - 3970));

        Assert.True(errSelf < 35, $"N-minimap self error {errSelf:F1}m exceeded 35m");
        Assert.True(errP2 < 35, $"N-minimap player 2 error {errP2:F1}m exceeded 35m");
        Assert.True(errPin2 < 35, $"N-minimap pin 2 error {errPin2:F1}m exceeded 35m");

        // Ingesting N-minimap preserves the far-away pin from earlier Big Map while adding the new close pin!
        var snap = tracker.Ingest(res, 2000, singleShot: true);
        Assert.Equal(2, snap.Markers.Count);
        Assert.Contains(snap.Markers, m => m.OwnerId == 3 && Math.Abs(m.X - 5600) < 5);
        Assert.Contains(snap.Markers, m => m.OwnerId == 2 && Math.Abs(m.X - 3940) < 35);
    }

    [Fact]
    public void PlainGameplayFrame_WithoutBigMapOrExpandedMinimap_ReturnsMapHidden()
    {
        var assets = new MapAssets(FindAssetsRoot());
        int screenW = 1280, screenH = 720;
        var screen = new byte[screenW * screenH * 4];
        for (int y = 0; y < screenH; y++)
            for (int x = 0; x < screenW; x++)
            {
                int o = (y * screenW + x) * 4;
                bool sky = y < screenH / 2;
                screen[o] = (byte)(sky ? 130 : 65);
                screen[o + 1] = (byte)(sky ? 168 : 80);
                screen[o + 2] = (byte)(sky ? 215 : 55);
                screen[o + 3] = 255;
            }

        var engine = new RecognitionEngine();
        var cfg = new HudConfig { MapId = "Baltic_Main", AutoDetectMap = false, TargetMode = RecognitionTargetMode.Auto };
        var res = engine.AnalyzeFrame(screen, screenW, screenH, assets, cfg);
        Assert.Equal(CaptureState.MapHidden, res.Capture);
        Assert.Empty(res.Players);
        Assert.Empty(res.Markers);
    }

    [Fact]
    public void RealUserCaptures_All7Screenshots_VerifyPrecision()
    {
        string capDir = Environment.GetEnvironmentVariable("PUBG_CAPTURES_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
        if (!Directory.Exists(capDir)) return;

        var files = Directory.GetFiles(capDir, "PUBG*.png").OrderBy(f => f).ToArray();
        if (files.Length == 0) return;

        var assets = new MapAssets(FindAssetsRoot());
        var elev = assets.GetElevation("Baltic_Main");
        var cfg = new HudConfig
        {
            MapId = "Baltic_Main",
            AutoDetectMap = false,
            TargetMode = RecognitionTargetMode.Auto,
            SelfSlot = 1,
        };

        var lines = new List<string>();
        int passed = 0;
        foreach (string file in files)
        {
            var engine = new RecognitionEngine();
            var (rawRgba, rawW, rawH) = MapAssets.LoadImageAsRgba(file);
            // Match runtime capture downscale (1280x720)
            var rgba = RecognitionEngine.ResampleRgba(rawRgba, rawW, rawH, 1280, 720);
            var res = engine.AnalyzeFrame(rgba, 1280, 720, assets, cfg);
            string name = Path.GetFileName(file);
            string pStr = string.Join(", ", res.Players.Select(p => $"P{p.Id}@({p.X},{p.Y})"));
            string mStr = string.Join(", ", res.Markers.Select(m => $"M{m.OwnerId?.ToString() ?? "?"}@({m.X},{m.Y})"));
            string lStr = res.Lines is { Count: > 0 }
                ? " | Lines=[" + string.Join(", ", res.Lines.Select(l =>
                {
                    var lsol = Ballistics.MortarRange(l.FlatMeters, elev?.Sample(8160, l.StartX, l.StartY), elev?.Sample(8160, l.EndX, l.EndY));
                    return $"L{l.OwnerId}:{l.FlatMeters}m(adj={lsol.Adjusted}m,dh={lsol.Dh}m,{l.Bearing:D3}deg)";
                })) + "]"
                : "";
            string distInfo = "";
            var p1 = res.Players.FirstOrDefault(p => p.Id == 1);
            if (p1 is not null && res.Markers.Count > 0)
            {
                var m = res.Markers[0];
                var (d, b) = Ballistics.Measure(p1.X, p1.Y, m.X, m.Y);
                var sol = Ballistics.MortarRange(d, elev?.Sample(8160, p1.X, p1.Y), elev?.Sample(8160, m.X, m.Y));
                distInfo = $" | 1->M={d}m (adj={sol.Adjusted}m, dh={sol.Dh}m, {b:D3}deg)";
            }
            lines.Add($"{name} => {res.Capture}/{res.SourceKind} path={res.Path} score={res.Score:0.000} span={res.Viewport?.SpanX:0}m {res.ElapsedMs}ms | [{pStr}] | [{mStr}]{lStr}{distInfo}");
            bool isWaypointShot = name.Contains("23_18_31") || name.Contains("23_18_43") || name.Contains("23_18_51");
            bool expectMarker = !name.Contains("23_04_33") && !name.Contains("0_06_45");
            if (isWaypointShot)
            {
                // Player is in airplane (no player icon on map), has 1 drawn Alt+Right-Click yellow waypoint line + 1 normal pin M1!
                Assert.NotNull(res.Lines);
                Assert.Single(res.Lines!);
                Assert.Equal(1, res.Lines![0].OwnerId);
                Assert.Single(res.Markers);
                if (res.Capture == CaptureState.MapVisible && res.Lines.Count == 1 && res.Markers.Count == 1) passed++;
            }
            else
            {
                Assert.Empty(res.Lines ?? []);
                if (res.Capture == CaptureState.MapVisible && res.Players.Count >= 1 && (!expectMarker || res.Markers.Count >= 1)) passed++;
            }
            if (name.Contains("22_59_10"))
            {
                // Real blue-zone capture: must have P1, P3, and ONLY M1 (zero false M3 from blue zone!)
                Assert.Contains(res.Players, p => p.Id == 1);
                Assert.Contains(res.Players, p => p.Id == 3);
                Assert.DoesNotContain(res.Markers, m => m.OwnerId == 3);
                Assert.Single(res.Markers);
            }
            if (name.Contains("23_04_33"))
            {
                Assert.Contains(res.Players, p => p.Id == 1);
                Assert.Contains(res.Players, p => p.Id == 2);
                Assert.Empty(res.Markers);
            }
            if (name.Contains("23_04_47"))
            {
                Assert.Contains(res.Players, p => p.Id == 1);
                Assert.Single(res.Markers);
            }
            if (name.Contains("0_06_45"))
            {
                // 4-man squad clustered together (P4 partially occluded by P1), ZERO markers on map!
                Assert.Equal(4, res.Players.Count);
                Assert.Contains(res.Players, p => p.Id == 1);
                Assert.Contains(res.Players, p => p.Id == 2);
                Assert.Contains(res.Players, p => p.Id == 3);
                Assert.Contains(res.Players, p => p.Id == 4);
                Assert.Empty(res.Markers);
            }
            if (name.Contains("0_26_20"))
            {
                // Max-zoom BigMap (~416m span) at Military Base with 4 teammates + M1 + M2!
                var dbgVp = new RecognitionEngine().RegisterBigMap(rgba, 1280, 720, assets.GetPyramid("Baltic_Main"));
                Assert.True(res.SourceKind == RecognitionSourceKind.BigMap, $"Expected BigMap on 0_26_20, got {res.SourceKind}; RegisterBigMap: rel={dbgVp.Reliable} path={dbgVp.Path} score={dbgVp.Score:0.000} x0={dbgVp.X0:0} y0={dbgVp.Y0:0} span={dbgVp.SpanX:0}");
                Assert.Contains(res.Players, p => p.Id == 1);
                Assert.Contains(res.Players, p => p.Id == 4);
                Assert.Contains(res.Markers, m => m.OwnerId == 1);
                Assert.Contains(res.Markers, m => m.OwnerId == 2);
            }
        }

        string report = string.Join(Environment.NewLine, lines);
        Console.WriteLine(report);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "pubg_real_capture_report.txt"), report);
        Assert.True(passed == files.Length, $"Only {passed}/{files.Length} real captures passed:\n{report}");
    }

    [Fact]
    public void LineRuler_LocateAndMeasure_AccurateAcrossZoomAndElevation()
    {
        var assets = new MapAssets(FindAssetsRoot());
        var elev = assets.GetElevation("Baltic_Main");
        var cfg = new HudConfig
        {
            MapId = "Baltic_Main",
            AutoDetectMap = false,
            TriggerMode = TriggerMode.Hotkey,
            TargetMode = RecognitionTargetMode.Auto,
            ShowElevation = true,
            EnableWaypointLine = true,
        };

        // 1) Synthetic full-map test: verify LocateViewportForRuler & MeasureRulerLine math
        var (baseRgba, w, h) = UnpackPyramidRgb(assets.GetPyramid("Baltic_Main"), 1024);
        var screen = ComposeBigMapScreen(baseRgba, w, screenW: 1280, screenH: 720, side: 676);
        var engine = new RecognitionEngine();

        var ctx = engine.LocateViewportForRuler(screen, 1280, 720, assets, cfg);
        Assert.NotNull(ctx);
        Assert.Equal(RecognitionSourceKind.BigMap, ctx!.SourceKind);
        Assert.True(ctx.HasWorldCoords);

        int ox = (1280 - 676) / 2;
        int oy = (720 - 676) / 2;
        double nx1 = (ox + 3000.0 / 8160.0 * 676.0) / 1280.0;
        double ny1 = (oy + 4000.0 / 8160.0 * 676.0) / 720.0;
        double nx2 = (ox + 3300.0 / 8160.0 * 676.0) / 1280.0;
        double ny2 = (oy + 3600.0 / 8160.0 * 676.0) / 720.0;

        var m = RecognitionEngine.MeasureRulerLine(ctx, nx1, ny1, nx2, ny2, elev, 5000);
        Assert.InRange(m.FlatMeters, 494, 506);
        Assert.InRange(m.Bearing, 35, 39);
        Assert.NotNull(m.Mortar);
        Assert.True(m.Mortar!.HasElev);

        // Verify HudRowBuilder merges markers + waypoint lines together on Row 1, and EnableWaypointLine=false hides lines!
        var snapWithLine = new TrackedSnapshot(
            "Baltic_Main", CaptureState.MapVisible, RecognitionSourceKind.BigMap, 1, true, null, 0, 5000, 0.9, 50,
            [new TrackedPlayer(1, 3000, 4000, 0, 0.99, true)],
            [new TrackedMarker("pin-1", 1, 3300, 3600, 0, 0.95)],
            [new TrackedLine("line-1", 1, 3000, 4000, 3216, 4000, 216, 90, 0, 0.95)]);

        var hudBoth = HudRowBuilder.Build(snapWithLine, cfg, elev, 5000);
        Assert.Single(hudBoth.PlayerLines!);
        Assert.Equal(2, hudBoth.PlayerLines![0].Items.Count); // Marker + Line TOGETHER on Row 1!
        Assert.Equal(EntityKind.Marker, hudBoth.PlayerLines[0].Items[0].TargetKind);
        Assert.Equal(EntityKind.Ruler, hudBoth.PlayerLines[0].Items[1].TargetKind);

        cfg.EnableWaypointLine = false;
        var hudPinOnly = HudRowBuilder.Build(snapWithLine, cfg, elev, 5000);
        Assert.Single(hudPinOnly.PlayerLines!);
        Assert.Single(hudPinOnly.PlayerLines![0].Items); // Line hidden when toggle is OFF!
        Assert.Equal(EntityKind.Marker, hudPinOnly.PlayerLines[0].Items[0].TargetKind);

        // 2) Real user screenshot test (if present): verify ruler locates zoomed BigMap & N-minimap cleanly
        string capDir = Environment.GetEnvironmentVariable("PUBG_CAPTURES_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
        string? bigShot = Directory.Exists(capDir)
            ? Directory.GetFiles(capDir, "*22_43_48*.png").FirstOrDefault()
            : null;
        if (bigShot is not null)
        {
            var (rawRgba, rawW, rawH) = MapAssets.LoadImageAsRgba(bigShot);
            var scaled = RecognitionEngine.ResampleRgba(rawRgba, rawW, rawH, 1280, 720);
            var realCtx = new RecognitionEngine().LocateViewportForRuler(scaled, 1280, 720, assets, cfg);
            Assert.NotNull(realCtx);
            Assert.Equal(RecognitionSourceKind.BigMap, realCtx!.SourceKind);
            // Draw a horizontal half-screen line (640px across a 590px-ROI spanning 831m => ~901m)
            var halfSpan = RecognitionEngine.MeasureRulerLine(realCtx, 0.25, 0.50, 0.75, 0.50, elev, 6000);
            Assert.InRange(halfSpan.FlatMeters, 885, 920);
            Assert.Equal(90, halfSpan.Bearing);

            // 3) Force Map Re-detect (Ctrl+F8) test: start stuck on WRONG map (Miramar) with a zoomed-in Erangel capture -> must auto-switch to Baltic_Main!
            var wrongCfg = new HudConfig
            {
                MapId = "Desert_Main",
                AutoDetectMap = true,
                TargetMode = RecognitionTargetMode.BigMapOnly,
                SelfSlot = 1,
            };
            var redetected = new RecognitionEngine().AnalyzeFrame(scaled, 1280, 720, assets, wrongCfg, isManualTrigger: true, forceRedetectMap: true);
            Assert.Equal(CaptureState.MapVisible, redetected.Capture);
            Assert.Equal("Baltic_Main", redetected.MapId);
            Assert.Contains(redetected.Players, p => p.Id == 1);
            Assert.Single(redetected.Markers);
        }
    }
}
