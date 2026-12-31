namespace PUBGRangeHUD.Core;

public static class HudRowBuilder
{
    public static string FormatShortAge(long? ageMs)
    {
        if (ageMs is null || ageMs < 0) return "";
        long sec = ageMs.Value / 1000;
        if (sec < 3) return "刚刚";
        if (sec < 60) return $"{sec}s前";
        long min = sec / 60;
        return $"{min}m{sec % 60}s前";
    }

    public static HudDisplayState Build(
        TrackedSnapshot? snapshot,
        HudConfig config,
        ElevationGrid? elevGrid,
        long nowMs,
        RulerMeasurement? latestRuler = null)
    {
        var spec = MapCatalog.Resolve(snapshot?.MapId ?? config.MapId);
        if (snapshot is null)
        {
            string waitText = config.TriggerMode == TriggerMode.Hotkey
                ? $"按键触发 ({config.TriggerHotkey})"
                : "等待大地图(M) / 小地图(N)";
            return new HudDisplayState(
                spec.NameZh, CaptureState.Waiting, RecognitionSourceKind.None,
                waitText, "", false, false, [], [], []);
        }

        long elapsed = Math.Max(0, nowMs - snapshot.ReceivedAtMs);
        long? mapAge = snapshot.LastMapAgeMs.HasValue ? snapshot.LastMapAgeMs.Value + elapsed : null;
        bool isStale = snapshot.Capture != CaptureState.MapVisible || (mapAge ?? 0) >= 3500;

        string sourceTag = snapshot.SourceKind switch
        {
            RecognitionSourceKind.BigMap => "M大图",
            RecognitionSourceKind.ExpandedMinimap => "N小图",
            RecognitionSourceKind.ExpandedMinimapFallback => "N小图(比例)",
            _ => "",
        };

        string statusText = snapshot.Capture switch
        {
            CaptureState.MapVisible => $"{sourceTag} · 实时",
            CaptureState.Calibrating => "校准中",
            CaptureState.MapHidden => mapAge.HasValue ? $"上次 · {FormatShortAge(mapAge)}" : "已收图",
            _ => config.TriggerMode == TriggerMode.Hotkey ? $"按 {config.TriggerHotkey} 测距" : "等待画面",
        };

        string detailText = snapshot.LastScore > 0
            ? $"NCC {snapshot.LastScore:0.00} · {snapshot.LastElapsedMs}ms"
            : "";

        var players = snapshot.Players
            .Select(p => p with { AgeMs = p.AgeMs + elapsed })
            .ToList();
        var markers = snapshot.Markers
            .Select(m => m with { AgeMs = m.AgeMs + elapsed })
            .ToList();

        var self = players.FirstOrDefault(p => p.Id == snapshot.SelfId) ?? players.FirstOrDefault();
        bool useElev = config.ShowElevation && snapshot.HasWorldCoords && elevGrid is not null;

        HudRangeRow MakeRow(
            TrackedPlayer from,
            EntityKind targetKind,
            int? targetSlot,
            double tx,
            double ty,
            long targetAgeMs,
            bool showFromBadge)
        {
            var (meters, bearing) = Ballistics.Measure(from.X, from.Y, tx, ty);
            double? elevA = useElev ? elevGrid!.Sample(spec.ExtentMeters, from.X, from.Y) : null;
            double? elevB = useElev ? elevGrid!.Sample(spec.ExtentMeters, tx, ty) : null;
            var mortar = useElev ? Ballistics.MortarRange(meters, elevA, elevB) : null;
            long oldest = Math.Max(from.AgeMs, targetAgeMs);
            bool staleRow = snapshot.Capture != CaptureState.MapVisible || oldest >= 3500;

            return new HudRangeRow(
                FromSlot: from.Id,
                TargetKind: targetKind,
                TargetSlot: targetSlot,
                TargetColorHex: SquadPalettes.GetHex(targetSlot, config.Palette),
                FromColorHex: SquadPalettes.GetHex(from.Id, config.Palette),
                FlatMeters: meters,
                Bearing: bearing,
                BearingText: Ballistics.FormatBearing(meters, bearing),
                Mortar: mortar,
                OldestAgeMs: oldest,
                Stale: staleRow,
                ShowFromBadge: showFromBadge);
        }

        // Build strictly ordered 1 -> 2 -> 3 -> 4 player rows!
        // Each player slot (1, 2, 3, 4) gets its own horizontal row if enabled via ShowSlot1..4:
        // - Contains that player's distance to each active map marker (ordered 1 -> 2 -> 3 -> 4)
        // - Plus optional Me -> Teammate distances on self's row if ShowDistanceToTeammates is ON
        // - Plus that slot's in-game Alt+Right-Click drawn waypoint line(s) right on the same row!
        var myRows = new List<HudRangeRow>();
        var mateRows = new List<HudRangeRow>();
        var playerLines = new List<HudPlayerLine>();

        var activeMarkers = markers
            .Where(m => m.OwnerId.HasValue)
            .GroupBy(m => m.OwnerId!.Value)
            .OrderBy(g => g.Key)
            .Select(g => g.OrderBy(m => m.AgeMs).First())
            .Concat(markers.Where(m => m.OwnerId is null))
            .ToList();

        var playerBySlot = players.ToDictionary(p => p.Id);
        var linesBySlot = (config.EnableWaypointLine && snapshot.Lines is { Count: > 0 })
            ? snapshot.Lines
                .OrderBy(l => l.OwnerId)
                .ThenBy(l => l.FlatMeters)
                .GroupBy(l => l.OwnerId)
                .ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<int, List<TrackedLine>>();

        // First collect rows strictly in slot order 1 -> 2 -> 3 -> 4
        var rawLines = new List<(int Slot, bool IsSelf, List<HudRangeRow> Items)>();
        for (int slot = 1; slot <= 4; slot++)
        {
            if (!config.IsSlotVisible(slot)) continue;

            bool isSelfRow = self is not null && slot == self.Id;
            var items = new List<HudRangeRow>();

            if (playerBySlot.TryGetValue(slot, out var player))
            {
                foreach (var m in activeMarkers)
                {
                    var r = MakeRow(player, EntityKind.Marker, m.OwnerId, m.X, m.Y, m.AgeMs, showFromBadge: !isSelfRow);
                    items.Add(r);
                    if (isSelfRow) myRows.Add(r);
                    else mateRows.Add(r);
                }

                if (isSelfRow && config.ShowDistanceToTeammates)
                {
                    foreach (var other in players.Where(p => p.Id != slot).OrderBy(p => p.Id))
                    {
                        var r = MakeRow(player, EntityKind.Player, other.Id, other.X, other.Y, other.AgeMs, showFromBadge: false);
                        items.Add(r);
                        myRows.Add(r);
                    }
                }
            }

            if (linesBySlot.TryGetValue(slot, out var slotLines))
            {
                foreach (var ln in slotLines)
                {
                    double? elevA = useElev ? elevGrid!.Sample(spec.ExtentMeters, ln.StartX, ln.StartY) : null;
                    double? elevB = useElev ? elevGrid!.Sample(spec.ExtentMeters, ln.EndX, ln.EndY) : null;
                    var mortar = useElev ? Ballistics.MortarRange(ln.FlatMeters, elevA, elevB) : null;
                    bool staleRow = snapshot.Capture != CaptureState.MapVisible || (ln.AgeMs + elapsed) >= 3500;
                    var r = new HudRangeRow(
                        FromSlot: slot,
                        TargetKind: EntityKind.Ruler,
                        TargetSlot: ln.OwnerId,
                        TargetColorHex: SquadPalettes.GetHex(ln.OwnerId, config.Palette),
                        FromColorHex: SquadPalettes.GetHex(slot, config.Palette),
                        FlatMeters: ln.FlatMeters,
                        Bearing: ln.Bearing,
                        BearingText: Ballistics.FormatBearing(ln.FlatMeters, ln.Bearing),
                        Mortar: mortar,
                        OldestAgeMs: ln.AgeMs + elapsed,
                        Stale: staleRow,
                        ShowFromBadge: false);
                    items.Add(r);
                    if (isSelfRow || self is null) myRows.Add(r);
                    else mateRows.Add(r);
                }
            }

            if (items.Count > 0)
            {
                rawLines.Add((slot, isSelfRow, items));
            }
        }

        // Show leading [●1]/[●2]/[●3]/[●4] badge whenever multiple player slots are shown (or enabled) so order 1->2->3->4 is unmistakable
        bool showBadges = rawLines.Count > 1 || config.VisibleSlotCount > 1;
        foreach (var (slot, isSelfRow, items) in rawLines)
        {
            playerLines.Add(new HudPlayerLine(
                PlayerSlot: slot,
                PlayerColorHex: SquadPalettes.GetHex(slot, config.Palette),
                IsSelf: isSelfRow,
                IsRulerGroup: false,
                ShowPlayerBadge: showBadges,
                Items: items));
        }

        return new HudDisplayState(
            spec.NameZh, snapshot.Capture, snapshot.SourceKind, statusText, detailText,
            playerLines.Count > 0, isStale, myRows, mateRows, playerLines);
    }
}
