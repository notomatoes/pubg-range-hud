namespace PUBGRangeHUD.Core;

public sealed class SquadTracker
{
    private readonly int _confirmFrames;
    private readonly int _removeMissFrames;
    private readonly double _matchRadiusMeters;
    private readonly double _smoothAlpha;

    private string _mapId;
    private int _selfId = 1;
    private CaptureState _capture = CaptureState.Waiting;
    private RecognitionSourceKind _sourceKind = RecognitionSourceKind.None;
    private bool _hasWorldCoords = true;
    private ViewportRect? _lastViewport;
    private ViewportRect? _stableViewport;
    private long? _lastMapSeenAt;
    private double _lastScore;
    private long _lastElapsedMs;
    private int _frameCounter;
    private int _nextMarkerSeq = 1;

    private sealed class PlayerEntry
    {
        public int Id;
        public double X, Y;
        public long LastSeenAt;
        public double Confidence;
        public int Misses;
    }

    private sealed class PendingPlayer
    {
        public double X, Y, Confidence;
        public int Hits;
    }

    private sealed class MarkerEntry
    {
        public required string Id;
        public int? OwnerId;
        public double X, Y;
        public long LastSeenAt;
        public double Confidence;
        public int Misses;
    }

    private sealed class PendingMarker
    {
        public int? OwnerId;
        public double X, Y, Confidence;
        public int Hits;
        public int LastFrame;
    }

    private readonly Dictionary<int, PlayerEntry> _players = [];
    private readonly Dictionary<int, PendingPlayer> _pendingPlayers = [];
    private readonly Dictionary<string, MarkerEntry> _markers = [];
    private readonly List<PendingMarker> _pendingMarkers = [];
    private List<TrackedLine> _lines = [];

    public SquadTracker(
        string mapId = "Baltic_Main",
        int confirmFrames = 2,
        int removeMissFrames = 3,
        double matchRadiusMeters = 120,
        double smoothAlpha = 0.45)
    {
        _mapId = mapId;
        _confirmFrames = confirmFrames;
        _removeMissFrames = removeMissFrames;
        _matchRadiusMeters = matchRadiusMeters;
        _smoothAlpha = smoothAlpha;
    }

    public void Reset(string? mapId = null)
    {
        if (!string.IsNullOrWhiteSpace(mapId)) _mapId = mapId;
        _capture = CaptureState.Waiting;
        _sourceKind = RecognitionSourceKind.None;
        _lastViewport = null;
        _stableViewport = null;
        _lastMapSeenAt = null;
        _players.Clear();
        _pendingPlayers.Clear();
        _markers.Clear();
        _pendingMarkers.Clear();
        _lines.Clear();
        _nextMarkerSeq = 1;
        _frameCounter = 0;
    }

    private static bool IsInsideViewport(double x, double y, ViewportRect? vp, double marginRatio = 0.05)
    {
        if (vp is null) return true;
        double mx = vp.SpanX * marginRatio;
        double my = vp.SpanY * marginRatio;
        return x >= vp.X0 + mx && x <= vp.X0 + vp.SpanX - mx &&
               y >= vp.Y0 + my && y <= vp.Y0 + vp.SpanY - my;
    }

    private static bool ViewportMovedFast(ViewportRect prev, ViewportRect next)
    {
        double zoomDelta = Math.Abs(next.Zoom - prev.Zoom) / Math.Max(0.5, prev.Zoom);
        double prevCx = prev.X0 + prev.SpanX * 0.5;
        double prevCy = prev.Y0 + prev.SpanY * 0.5;
        double nextCx = next.X0 + next.SpanX * 0.5;
        double nextCy = next.Y0 + next.SpanY * 0.5;
        double shift = Math.Sqrt((nextCx - prevCx) * (nextCx - prevCx) + (nextCy - prevCy) * (nextCy - prevCy));
        double refSpan = Math.Min(prev.SpanX, next.SpanX);
        return zoomDelta > 0.12 || shift > refSpan * 0.12;
    }

    public TrackedSnapshot Ingest(FrameRecognitionResult frame, long nowMs, bool singleShot = false)
    {
        _frameCounter++;
        _lastScore = frame.Score;
        _lastElapsedMs = frame.ElapsedMs;

        if (!string.Equals(frame.MapId, _mapId, StringComparison.OrdinalIgnoreCase))
            Reset(frame.MapId);

        // Switching between relative-scale fallback and world-coordinate mode clears mismatched coordinates
        if (frame.Capture == CaptureState.MapVisible && frame.HasWorldCoords != _hasWorldCoords)
        {
            _players.Clear();
            _markers.Clear();
            _pendingPlayers.Clear();
            _pendingMarkers.Clear();
            _lines.Clear();
            _hasWorldCoords = frame.HasWorldCoords;
        }

        if (frame.Capture != CaptureState.MapVisible || frame.Viewport is null)
        {
            _capture = _lastMapSeenAt.HasValue ? CaptureState.MapHidden : CaptureState.Waiting;
            _lastViewport = null;
            _pendingPlayers.Clear();
            _pendingMarkers.Clear();
            return BuildSnapshot(nowMs);
        }

        // Freeze updates only during rapid big-map zoom/pan (minimap naturally moves as the player runs)
        if (!singleShot &&
            frame.SourceKind == RecognitionSourceKind.BigMap &&
            _sourceKind == RecognitionSourceKind.BigMap &&
            _lastViewport is not null &&
            ViewportMovedFast(_lastViewport, frame.Viewport))
        {
            _lastViewport = frame.Viewport;
            _capture = CaptureState.Calibrating;
            return BuildSnapshot(nowMs);
        }

        // Auto-detect new match/round on same map: if self teleports > 1400m or last map was > 3 min ago, clear stale squad state!
        var detSelf = frame.Players.FirstOrDefault(p => p.Id == frame.SelfId);
        if (detSelf is not null && _players.TryGetValue(_selfId, out var prevSelf))
        {
            double jump = MathCompat.hypot(detSelf.X - prevSelf.X, detSelf.Y - prevSelf.Y);
            if (jump > 1400 || (nowMs - prevSelf.LastSeenAt) > 180_000)
            {
                _players.Clear();
                _pendingPlayers.Clear();
                _markers.Clear();
                _pendingMarkers.Clear();
                _lines.Clear();
            }
        }

        _lastViewport = frame.Viewport;
        _stableViewport = frame.Viewport;
        _lastMapSeenAt = nowMs;
        _capture = CaptureState.MapVisible;
        _sourceKind = frame.SourceKind;
        _hasWorldCoords = frame.HasWorldCoords;
        _selfId = frame.SelfId;

        int requiredHits = singleShot ? 1 : _confirmFrames;
        double alpha = singleShot ? 1.0 : _smoothAlpha;

        // 1. Players
        var seenPlayers = new HashSet<int>();
        foreach (var det in frame.Players)
        {
            seenPlayers.Add(det.Id);
            if (_players.TryGetValue(det.Id, out var existing))
            {
                double dist = MathCompat.hypot(det.X - existing.X, det.Y - existing.Y);
                double blend = dist > 180 ? 1.0 : alpha;
                existing.X = Math.Round(existing.X * (1 - blend) + det.X * blend);
                existing.Y = Math.Round(existing.Y * (1 - blend) + det.Y * blend);
                existing.LastSeenAt = nowMs;
                existing.Confidence = det.Confidence;
                existing.Misses = 0;
                _pendingPlayers.Remove(det.Id);
            }
            else
            {
                if (_pendingPlayers.TryGetValue(det.Id, out var pend) &&
                    MathCompat.hypot(det.X - pend.X, det.Y - pend.Y) <= _matchRadiusMeters * 2)
                {
                    pend.Hits++;
                    pend.X = Math.Round((pend.X + det.X) * 0.5);
                    pend.Y = Math.Round((pend.Y + det.Y) * 0.5);
                    pend.Confidence = Math.Max(pend.Confidence, det.Confidence);
                }
                else
                {
                    pend = new PendingPlayer { X = det.X, Y = det.Y, Hits = 1, Confidence = det.Confidence };
                    _pendingPlayers[det.Id] = pend;
                }
                if (pend.Hits >= requiredHits)
                {
                    _players[det.Id] = new PlayerEntry
                    {
                        Id = det.Id,
                        X = pend.X,
                        Y = pend.Y,
                        LastSeenAt = nowMs,
                        Confidence = pend.Confidence,
                        Misses = 0,
                    };
                    _pendingPlayers.Remove(det.Id);
                }
            }
        }
        foreach (int id in _pendingPlayers.Keys.Where(k => !seenPlayers.Contains(k)).ToList())
            _pendingPlayers.Remove(id);

        // Remove disappeared/stale non-self players (prevents phantom teammates from lingering across solo matches!)
        int playerMissLimit = singleShot ? 1 : _removeMissFrames;
        foreach (int pid in _players.Keys.ToList())
        {
            if (seenPlayers.Contains(pid) || pid == _selfId) continue;
            var pe = _players[pid];
            if (nowMs - pe.LastSeenAt > 120_000)
            {
                _players.Remove(pid);
                continue;
            }
            if (IsInsideViewport(pe.X, pe.Y, frame.Viewport))
            {
                pe.Misses++;
                if (pe.Misses >= playerMissLimit) _players.Remove(pid);
            }
        }

        // In PUBG each player only has ONE active map pin at a time:
        // when a new pin for the same owner is detected, replace that owner's previous pin so old pins never stack up!
        foreach (var det in frame.Markers)
        {
            if (det.OwnerId.HasValue)
            {
                foreach (var oldKey in _markers.Where(kv => kv.Value.OwnerId == det.OwnerId).Select(kv => kv.Key).ToList())
                {
                    var old = _markers[oldKey];
                    if (MathCompat.hypot(det.X - old.X, det.Y - old.Y) > _matchRadiusMeters)
                        _markers.Remove(oldKey);
                }
            }
        }

        // 2. Markers
        var matchedMarkerIds = new HashSet<string>();
        var unmatched = new List<DetectedMarker>();
        foreach (var det in frame.Markers)
        {
            string? bestId = null;
            double bestDist = _matchRadiusMeters;
            foreach (var (mid, m) in _markers)
            {
                if (matchedMarkerIds.Contains(mid) || m.OwnerId != det.OwnerId) continue;
                double d = MathCompat.hypot(det.X - m.X, det.Y - m.Y);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestId = mid;
                }
            }
            if (bestId is not null)
            {
                matchedMarkerIds.Add(bestId);
                var m = _markers[bestId];
                m.X = Math.Round(m.X * (1 - alpha) + det.X * alpha);
                m.Y = Math.Round(m.Y * (1 - alpha) + det.Y * alpha);
                m.LastSeenAt = nowMs;
                m.Confidence = det.Confidence;
                m.Misses = 0;
            }
            else
            {
                unmatched.Add(det);
            }
        }

        foreach (var det in unmatched)
        {
            var pend = _pendingMarkers.FirstOrDefault(p =>
                p.OwnerId == det.OwnerId &&
                _frameCounter - p.LastFrame <= 2 &&
                MathCompat.hypot(det.X - p.X, det.Y - p.Y) <= _matchRadiusMeters);
            if (pend is not null)
            {
                pend.Hits++;
                pend.X = Math.Round((pend.X + det.X) * 0.5);
                pend.Y = Math.Round((pend.Y + det.Y) * 0.5);
                pend.Confidence = Math.Max(pend.Confidence, det.Confidence);
                pend.LastFrame = _frameCounter;
            }
            else
            {
                pend = new PendingMarker
                {
                    OwnerId = det.OwnerId,
                    X = det.X,
                    Y = det.Y,
                    Hits = 1,
                    Confidence = det.Confidence,
                    LastFrame = _frameCounter,
                };
                _pendingMarkers.Add(pend);
            }

            if (pend.Hits >= requiredHits)
            {
                string tag = pend.OwnerId?.ToString() ?? "u";
                string id = $"pin-{tag}-{_nextMarkerSeq++}";
                _markers[id] = new MarkerEntry
                {
                    Id = id,
                    OwnerId = pend.OwnerId,
                    X = pend.X,
                    Y = pend.Y,
                    LastSeenAt = nowMs,
                    Confidence = pend.Confidence,
                    Misses = 0,
                };
                matchedMarkerIds.Add(id);
                _pendingMarkers.Remove(pend);
            }
        }

        _pendingMarkers.RemoveAll(p => _frameCounter - p.LastFrame > 2);

        // Keep markers outside the current viewport (e.g. when switching from Big Map M to N-Minimap!),
        // only remove markers clearly inside the visible viewport that disappear for consecutive frames.
        int missLimit = singleShot ? 1 : _removeMissFrames;
        foreach (var mid in _markers.Keys.ToList())
        {
            if (matchedMarkerIds.Contains(mid)) continue;
            var m = _markers[mid];
            if (IsInsideViewport(m.X, m.Y, frame.Viewport))
            {
                m.Misses++;
                if (m.Misses >= missLimit) _markers.Remove(mid);
            }
            else
            {
                m.Misses = 0;
            }
        }

        // 3. In-game Waypoint Route Lines (replace cleanly with latest visible frame's lines)
        if (frame.Lines is not null)
        {
            if (frame.Lines.Count > 0 || frame.SourceKind == RecognitionSourceKind.BigMap)
            {
                _lines = frame.Lines
                    .Select((ln, idx) => new TrackedLine(
                        $"line-{ln.OwnerId}-{idx + 1}", ln.OwnerId,
                        ln.StartX, ln.StartY, ln.EndX, ln.EndY,
                        ln.FlatMeters, ln.Bearing, 0, ln.Confidence))
                    .ToList();
            }
        }

        return BuildSnapshot(nowMs);
    }

    public TrackedSnapshot BuildSnapshot(long nowMs)
    {
        var players = _players.Values
            .OrderBy(p => p.Id)
            .Select(p => new TrackedPlayer(p.Id, p.X, p.Y, Math.Max(0, nowMs - p.LastSeenAt), p.Confidence, p.Id == _selfId))
            .ToList();

        var markers = _markers.Values
            .Select(m => new TrackedMarker(m.Id, m.OwnerId, m.X, m.Y, Math.Max(0, nowMs - m.LastSeenAt), m.Confidence))
            .ToList();

        long? lastMapAge = _lastMapSeenAt.HasValue ? Math.Max(0, nowMs - _lastMapSeenAt.Value) : null;
        return new TrackedSnapshot(
            _mapId, _capture, _sourceKind, _selfId, _hasWorldCoords, _stableViewport,
            lastMapAge, nowMs, _lastScore, _lastElapsedMs, players, markers, _lines);
    }
}
