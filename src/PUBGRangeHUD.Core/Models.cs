namespace PUBGRangeHUD.Core;

public enum TriggerMode
{
    Realtime,
    Hotkey,
}

public enum RecognitionTargetMode
{
    Auto,
    BigMapOnly,
    ExpandedMinimapOnly,
}

public enum MeasureMode
{
    PointsOnly,
    LineOnly,
    PointsAndLines,
}

public enum RecognitionSourceKind
{
    None,
    BigMap,
    ExpandedMinimap,
    ExpandedMinimapFallback,
}

public enum CaptureState
{
    Idle,
    Waiting,
    MapVisible,
    Calibrating,
    MapHidden,
    Stopped,
}

public enum EntityKind
{
    Player,
    Marker,
    Ruler,
}

public sealed record MapSpec(
    string Id,
    string NameZh,
    string AssetKey,
    int ExtentMeters,
    bool HasTopo,
    double DefaultMinimapSpanMeters = 800.0);

public static class MapCatalog
{
    public static readonly IReadOnlyList<MapSpec> All =
    [
        new("Baltic_Main", "艾伦格", "erangel", 8160, true, 400),
        new("Desert_Main", "米拉玛", "miramar", 8160, true, 400),
        new("Tiger_Main", "泰戈", "taego", 8160, true, 400),
        new("Neon_Main", "荣都", "rondo", 8160, true, 400),
        new("DihorOtok_Main", "维寒迪", "vikendi", 8160, false, 400),
        new("Kiki_Main", "帝斯顿", "deston", 8160, false, 400),
        new("Savage_Main", "萨诺", "sanhok", 4080, false, 400),
        new("Chimera_Main", "帕拉莫", "paramo", 3060, false, 400),
        new("Summerland_Main", "卡拉金", "karakin", 2040, false, 400),
        new("Heaven_Main", "褐湾", "haven", 1020, false, 300),
    ];

    public static MapSpec Resolve(string? mapId) =>
        All.FirstOrDefault(m => string.Equals(m.Id, mapId, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

public sealed record NormalizedRect(double X, double Y, double W, double H)
{
    public bool IsValid => W > 0.05 && H > 0.05 && X >= 0 && Y >= 0 && X + W <= 1.01 && Y + H <= 1.01;
}

public sealed class HudConfig
{
    public string MapId { get; set; } = "Baltic_Main";
    public bool AutoDetectMap { get; set; } = true;
    public int SelfSlot { get; set; } = 1;
    public string Palette { get; set; } = "default";

    public TriggerMode TriggerMode { get; set; } = TriggerMode.Hotkey;
    public RecognitionTargetMode TargetMode { get; set; } = RecognitionTargetMode.BigMapOnly;
    public int Fps { get; set; } = 3;
    public string TriggerHotkey { get; set; } = "F8";
    public string RedetectMapHotkey { get; set; } = "Ctrl+F8";
    public string LockHotkey { get; set; } = "Ctrl+Shift+L";
    public bool AutoTriggerOnMapKeys { get; set; } = true;
    public bool EnableManualRefreshHotkey { get; set; } = true;
    public bool EnableWaypointLine { get; set; } = true;

    public bool OverlayLocked { get; set; } = false;
    public double OverlayLeft { get; set; } = 24;
    public double OverlayTop { get; set; } = 120;
    public double OverlayOpacity { get; set; } = 0.88;
    public double BackgroundOpacity { get; set; } = 0.56;
    public double FontSize { get; set; } = 14;
    public bool ShowHeader { get; set; } = false;
    public bool ShowBearing { get; set; } = false;
    public bool ShowElevation { get; set; } = true;
    public bool ShowElevationDelta { get; set; } = false;
    public bool ShowSlot1 { get; set; } = true;
    public bool ShowSlot2 { get; set; } = false;
    public bool ShowSlot3 { get; set; } = false;
    public bool ShowSlot4 { get; set; } = false;
    public bool ShowTeammateMatrix { get; set; } = false;
    public bool ShowDistanceToTeammates { get; set; } = false;
    public int MaxTeammateRows { get; set; } = 6;

    public bool IsSlotVisible(int slot) => slot switch
    {
        1 => ShowSlot1,
        2 => ShowSlot2,
        3 => ShowSlot3,
        4 => ShowSlot4,
        _ => true,
    };

    public void SetSlotVisible(int slot, bool visible)
    {
        switch (slot)
        {
            case 1: ShowSlot1 = visible; break;
            case 2: ShowSlot2 = visible; break;
            case 3: ShowSlot3 = visible; break;
            case 4: ShowSlot4 = visible; break;
        }
        ShowTeammateMatrix = (ShowSlot1 ? 1 : 0) + (ShowSlot2 ? 1 : 0) + (ShowSlot3 ? 1 : 0) + (ShowSlot4 ? 1 : 0) > 1;
    }

    public int VisibleSlotCount => (ShowSlot1 ? 1 : 0) + (ShowSlot2 ? 1 : 0) + (ShowSlot3 ? 1 : 0) + (ShowSlot4 ? 1 : 0);

    public int MonitorIndex { get; set; } = 0;
    public NormalizedRect? CustomBigMapRoi { get; set; }
    public NormalizedRect? CustomMinimapRoi { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public NormalizedRect? OverlayExcludeRect { get; set; }
    public double MinimapFallbackMeters { get; set; } = 400;
    public bool AllowMinimapScaleFallback { get; set; } = true;
}

public sealed record PixelRect(int X, int Y, int W, int H, string Source);

public sealed record ViewportRect(
    double X0,
    double Y0,
    double SpanX,
    double SpanY,
    double Zoom,
    double Score,
    bool Reliable,
    PixelRect Roi,
    string Path);

public sealed record DetectedPlayer(int Id, double X, double Y, double Confidence, bool IsSelfHint = false);

public sealed record DetectedMarker(int? OwnerId, double X, double Y, double Confidence);

public sealed record DetectedLine(
    int OwnerId,
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    int FlatMeters,
    int Bearing,
    double Confidence);

public sealed record FrameRecognitionResult(
    CaptureState Capture,
    RecognitionSourceKind SourceKind,
    string MapId,
    ViewportRect? Viewport,
    int SelfId,
    bool HasWorldCoords,
    IReadOnlyList<DetectedPlayer> Players,
    IReadOnlyList<DetectedMarker> Markers,
    double Score,
    long ElapsedMs,
    string Path,
    IReadOnlyList<DetectedLine>? Lines = null);

public sealed record TrackedPlayer(int Id, double X, double Y, long AgeMs, double Confidence, bool IsSelf);

public sealed record TrackedMarker(string Id, int? OwnerId, double X, double Y, long AgeMs, double Confidence);

public sealed record TrackedLine(
    string Id,
    int OwnerId,
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    int FlatMeters,
    int Bearing,
    long AgeMs,
    double Confidence);

public sealed record TrackedSnapshot(
    string MapId,
    CaptureState Capture,
    RecognitionSourceKind SourceKind,
    int SelfId,
    bool HasWorldCoords,
    ViewportRect? Viewport,
    long? LastMapAgeMs,
    long ReceivedAtMs,
    double LastScore,
    long LastElapsedMs,
    IReadOnlyList<TrackedPlayer> Players,
    IReadOnlyList<TrackedMarker> Markers,
    IReadOnlyList<TrackedLine>? Lines = null);

public sealed record MortarSolution(
    int? Dh,
    int? Adjusted,
    int? Delta,
    bool Reachable,
    bool HasElev,
    string Status);

public sealed record HudRangeRow(
    int? FromSlot,
    EntityKind TargetKind,
    int? TargetSlot,
    string TargetColorHex,
    string? FromColorHex,
    int FlatMeters,
    int Bearing,
    string BearingText,
    MortarSolution? Mortar,
    long OldestAgeMs,
    bool Stale,
    bool ShowFromBadge);

public sealed record RulerViewportContext(
    string MapId,
    RecognitionSourceKind SourceKind,
    ViewportRect Viewport,
    int FrameWidth,
    int FrameHeight,
    bool HasWorldCoords,
    double Score,
    long ElapsedMs,
    string Path);

public sealed record RulerMeasurement(
    string MapId,
    RecognitionSourceKind SourceKind,
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    int FlatMeters,
    int Bearing,
    MortarSolution? Mortar,
    bool HasWorldCoords,
    long MeasuredAtMs);

public sealed record HudPlayerLine(
    int? PlayerSlot,
    string? PlayerColorHex,
    bool IsSelf,
    bool IsRulerGroup,
    bool ShowPlayerBadge,
    IReadOnlyList<HudRangeRow> Items);

public sealed record HudDisplayState(
    string MapName,
    CaptureState Capture,
    RecognitionSourceKind SourceKind,
    string StatusText,
    string DetailText,
    bool HasData,
    bool IsStale,
    IReadOnlyList<HudRangeRow> MyRows,
    IReadOnlyList<HudRangeRow> TeammateRows,
    IReadOnlyList<HudPlayerLine>? PlayerLines = null);
