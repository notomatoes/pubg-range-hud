using System.Diagnostics;

namespace PUBGRangeHUD.Core;

public sealed record TeamColorSpec(int Slot, string Label, string Hex, double Hue, double HueMin, double HueMax, double MinSat, double MinVal);

public static class SquadPalettes
{
    public static readonly IReadOnlyDictionary<string, (string Name, TeamColorSpec[] Slots)> All =
        new Dictionary<string, (string, TeamColorSpec[])>(StringComparer.OrdinalIgnoreCase)
        {
            ["default"] = ("默认配色", [
                new(1, "1号", "#F7D117", 58, 42, 72, 0.46, 0.52),
                new(2, "2号", "#F37021", 24, 14, 39, 0.48, 0.50),
                // Real PUBG slot-3 cyan-blue is H=192..205°; blue-zone tint is indigo H=219..232° -> cap at 213° to eliminate ALL blue-zone false positives!
                new(3, "3号", "#2FA4FF", 200, 184, 213, 0.44, 0.48),
                new(4, "4号", "#36D65B", 134, 94, 164, 0.44, 0.46),
            ]),
            ["deuteranopia"] = ("红绿色盲", [
                new(1, "1号", "#FFD93D", 50, 36, 70, 0.46, 0.52),
                new(2, "2号", "#FF8A3D", 24, 8, 35, 0.48, 0.50),
                new(3, "3号", "#38C8FF", 196, 175, 225, 0.44, 0.48),
                new(4, "4号", "#C084FC", 270, 245, 310, 0.36, 0.46),
            ]),
            ["protanopia"] = ("绿色盲", [
                new(1, "1号", "#FFE047", 52, 38, 72, 0.46, 0.52),
                new(2, "2号", "#45D9D9", 180, 160, 200, 0.40, 0.46),
                new(3, "3号", "#4A9EFF", 212, 201, 240, 0.44, 0.48),
                new(4, "4号", "#F472B6", 330, 300, 352, 0.38, 0.48),
            ]),
            ["tritanopia"] = ("蓝黄色盲", [
                new(1, "1号", "#FF4D6D", 349, 332, 14, 0.48, 0.48),
                new(2, "2号", "#2EE6D6", 175, 155, 205, 0.42, 0.48),
                new(3, "3号", "#FF9A3C", 28, 15, 44, 0.48, 0.50),
                new(4, "4号", "#D975FF", 284, 255, 320, 0.38, 0.48),
            ]),
        };

    public static TeamColorSpec[] GetSlots(string? palette) =>
        All.TryGetValue(palette ?? "default", out var p) ? p.Slots : All["default"].Slots;

    public static string GetHex(int? slot, string? palette)
    {
        if (slot is null) return "#B8C0CE";
        var slots = GetSlots(palette);
        var match = slots.FirstOrDefault(s => s.Slot == slot.Value);
        return match?.Hex ?? "#B8C0CE";
    }
}

public sealed class IntegralImage
{
    public int Size { get; }
    public int Stride => Size + 1;
    public double[] Sum { get; }
    public double[] Sq { get; }

    public IntegralImage(float[] data, int size)
    {
        Size = size;
        int stride = size + 1;
        Sum = new double[stride * stride];
        Sq = new double[stride * stride];
        for (int y = 0; y < size; y++)
        {
            double rowSum = 0, rowSq = 0;
            int srcOff = y * size;
            int dstOff = (y + 1) * stride;
            int prevOff = y * stride;
            for (int x = 0; x < size; x++)
            {
                double v = data[srcOff + x];
                rowSum += v;
                rowSq += v * v;
                Sum[dstOff + x + 1] = Sum[prevOff + x + 1] + rowSum;
                Sq[dstOff + x + 1] = Sq[prevOff + x + 1] + rowSq;
            }
        }
    }

    public (double Sum, double Sq) Box(int x0, int y0, int w, int h)
    {
        int s = Stride;
        int x1 = x0 + w;
        int y1 = y0 + h;
        int i11 = y1 * s + x1;
        int i01 = y1 * s + x0;
        int i10 = y0 * s + x1;
        int i00 = y0 * s + x0;
        return (
            Sum[i11] - Sum[i01] - Sum[i10] + Sum[i00],
            Sq[i11] - Sq[i01] - Sq[i10] + Sq[i00]);
    }
}

public sealed class ReferencePyramid
{
    public required string MapId { get; init; }
    public required int ExtentMeters { get; init; }
    public required float[] Vec128 { get; init; }
    public required float[] Feat256 { get; init; }
    public required IntegralImage Int256 { get; init; }
    public required double[] Fft256Re { get; init; }
    public required double[] Fft256Im { get; init; }
    public required float[] Feat512 { get; init; }
    public required IntegralImage Int512 { get; init; }
    public required double[] Fft512Re { get; init; }
    public required double[] Fft512Im { get; init; }
    public required int HiFeatSize { get; init; }
    public required byte[] FeatHi { get; init; }
    public required int HiRgbSize { get; init; }
    public required ushort[] Rgb565Hi { get; init; }
}

public sealed class RecognitionEngine
{
    private static readonly ParallelOptions LowImpactParallel = new() { MaxDegreeOfParallelism = 2 };
    private ViewportRect? _prevBigMapViewport;
    private ViewportRect? _prevMinimapViewport;
    private (double X, double Y)? _lastSelfWorldPos;
    private string? _lastMapId;

    public void ResetTracking()
    {
        _prevBigMapViewport = null;
        _prevMinimapViewport = null;
        _lastSelfWorldPos = null;
    }

    // --- 1D / 2D Radix-2 FFT ---

    public static void Fft1D(double[] re, double[] im, bool inverse)
    {
        int n = re.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        double dir = inverse ? 1.0 : -1.0;
        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1;
            double angle = dir * 2.0 * Math.PI / len;
            double wCos = Math.Cos(angle);
            double wSin = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double curRe = 1.0, curIm = 0.0;
                for (int k = 0; k < half; k++)
                {
                    int u = i + k;
                    int v = u + half;
                    double uRe = re[u], uIm = im[u];
                    double vRe = re[v] * curRe - im[v] * curIm;
                    double vIm = re[v] * curIm + im[v] * curRe;
                    re[u] = uRe + vRe;
                    im[u] = uIm + vIm;
                    re[v] = uRe - vRe;
                    im[v] = uIm - vIm;
                    double nextRe = curRe * wCos - curIm * wSin;
                    curIm = curRe * wSin + curIm * wCos;
                    curRe = nextRe;
                }
            }
        }
        if (inverse)
        {
            double inv = 1.0 / n;
            for (int i = 0; i < n; i++)
            {
                re[i] *= inv;
                im[i] *= inv;
            }
        }
    }

    public static void Fft2D(double[] re, double[] im, int size, bool inverse)
    {
        Parallel.For(0, size, LowImpactParallel, y =>
        {
            var rowRe = new double[size];
            var rowIm = new double[size];
            int off = y * size;
            Array.Copy(re, off, rowRe, 0, size);
            Array.Copy(im, off, rowIm, 0, size);
            Fft1D(rowRe, rowIm, inverse);
            Array.Copy(rowRe, 0, re, off, size);
            Array.Copy(rowIm, 0, im, off, size);
        });
        Parallel.For(0, size, LowImpactParallel, x =>
        {
            var colRe = new double[size];
            var colIm = new double[size];
            for (int y = 0; y < size; y++)
            {
                int idx = y * size + x;
                colRe[y] = re[idx];
                colIm[y] = im[idx];
            }
            Fft1D(colRe, colIm, inverse);
            for (int y = 0; y < size; y++)
            {
                int idx = y * size + x;
                re[idx] = colRe[y];
                im[idx] = colIm[y];
            }
        });
    }

    // --- Resampling & Feature Extraction ---

    public static byte[] ResampleRgba(byte[] src, int srcW, int srcH, int dstW, int dstH, PixelRect? roi = null)
    {
        int rx = roi?.X ?? 0;
        int ry = roi?.Y ?? 0;
        int rw = roi?.W ?? srcW;
        int rh = roi?.H ?? srcH;
        var dst = new byte[dstW * dstH * 4];
        double scaleX = (double)rw / dstW;
        double scaleY = (double)rh / dstH;

        for (int y = 0; y < dstH; y++)
        {
            double sy = Math.Clamp(ry + (y + 0.5) * scaleY - 0.5, 0, srcH - 1);
            int y0 = (int)Math.Floor(sy);
            int y1 = Math.Min(srcH - 1, y0 + 1);
            double fy = sy - y0;
            double wy0 = 1.0 - fy;
            int row0 = y0 * srcW;
            int row1 = y1 * srcW;
            int dstRow = y * dstW;

            for (int x = 0; x < dstW; x++)
            {
                double sx = Math.Clamp(rx + (x + 0.5) * scaleX - 0.5, 0, srcW - 1);
                int x0 = (int)Math.Floor(sx);
                int x1 = Math.Min(srcW - 1, x0 + 1);
                double fx = sx - x0;
                double wx0 = 1.0 - fx;

                int i00 = (row0 + x0) * 4;
                int i10 = (row0 + x1) * 4;
                int i01 = (row1 + x0) * 4;
                int i11 = (row1 + x1) * 4;
                int o = (dstRow + x) * 4;

                double a00 = wx0 * wy0;
                double a10 = fx * wy0;
                double a01 = wx0 * fy;
                double a11 = fx * fy;

                dst[o] = (byte)Math.Clamp((int)Math.Round(src[i00] * a00 + src[i10] * a10 + src[i01] * a01 + src[i11] * a11), 0, 255);
                dst[o + 1] = (byte)Math.Clamp((int)Math.Round(src[i00 + 1] * a00 + src[i10 + 1] * a10 + src[i01 + 1] * a01 + src[i11 + 1] * a11), 0, 255);
                dst[o + 2] = (byte)Math.Clamp((int)Math.Round(src[i00 + 2] * a00 + src[i10 + 2] * a10 + src[i01 + 2] * a01 + src[i11 + 2] * a11), 0, 255);
                dst[o + 3] = 255;
            }
        }
        return dst;
    }

    // Green+Blue biased luminance resists PUBG red bombing zone tint while preserving roads, buildings, and coastline!
    public static float[] ExtractFeatureMap(byte[] rgba, int w, int h)
    {
        int n = w * h;
        var gray = new float[n];
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            byte r = rgba[o], g = rgba[o + 1], b = rgba[o + 2];
            // If pixel is strongly tinted by PUBG red bombing zone, dampen red contribution
            bool redZone = r > 95 && r - g > 42 && r - b > 42;
            gray[i] = redZone
                ? (0.10f * r + 0.65f * g + 0.25f * b) / 255f
                : (0.299f * r + 0.587f * g + 0.114f * b) / 255f;
        }
        var feat = new float[n];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int idx = row + x;
                float gVal = 0f;
                if (x > 0 && x < w - 1 && y > 0 && y < h - 1)
                {
                    float gx = -gray[idx - w - 1] + gray[idx - w + 1]
                               - 2f * gray[idx - 1] + 2f * gray[idx + 1]
                               - gray[idx + w - 1] + gray[idx + w + 1];
                    float gy = -gray[idx - w - 1] - 2f * gray[idx - w] - gray[idx - w + 1]
                               + gray[idx + w - 1] + 2f * gray[idx + w] + gray[idx + w + 1];
                    gVal = MathF.Min(1f, MathF.Sqrt(gx * gx + gy * gy) * 0.5f);
                }
                feat[idx] = gray[idx] * 0.45f + gVal * 0.55f;
            }
        }
        return feat;
    }

    private static (float[] Vec, double Norm) NormalizeVector(float[] arr)
    {
        int n = arr.Length;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += arr[i];
        double mean = sum / n;
        var vec = new float[n];
        double energy = 0;
        for (int i = 0; i < n; i++)
        {
            double v = arr[i] - mean;
            vec[i] = (float)v;
            energy += v * v;
        }
        double norm = Math.Sqrt(energy);
        if (norm > 1e-8)
        {
            float inv = (float)(1.0 / norm);
            for (int i = 0; i < n; i++) vec[i] *= inv;
        }
        return (vec, norm);
    }

    private static double Dot(float[] a, float[] b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    public static float[] BuildThumbnail128(byte[] rgba, int width, int height)
    {
        var rgba128 = width == 128 && height == 128 ? rgba : ResampleRgba(rgba, width, height, 128, 128);
        var (vec128, _) = NormalizeVector(ExtractFeatureMap(rgba128, 128, 128));
        return vec128;
    }

    public static ReferencePyramid BuildPyramidFromBaked(
        string mapId,
        int extentMeters,
        float[] vec128,
        byte[] feat256Bytes,
        byte[] feat512Bytes,
        byte[] featHi,
        int hiFeatSize,
        ushort[] rgb565Hi,
        int hiRgbSize)
    {
        var feat256 = new float[256 * 256];
        var fft256Re = new double[256 * 256];
        var fft256Im = new double[256 * 256];
        for (int i = 0; i < feat256.Length; i++)
        {
            float v = feat256Bytes[i] / 255f;
            feat256[i] = v;
            fft256Re[i] = v;
        }
        var int256 = new IntegralImage(feat256, 256);
        Fft2D(fft256Re, fft256Im, 256, false);

        var feat512 = new float[512 * 512];
        var fft512Re = new double[512 * 512];
        var fft512Im = new double[512 * 512];
        for (int i = 0; i < feat512.Length; i++)
        {
            float v = feat512Bytes[i] / 255f;
            feat512[i] = v;
            fft512Re[i] = v;
        }
        var int512 = new IntegralImage(feat512, 512);
        Fft2D(fft512Re, fft512Im, 512, false);

        return new ReferencePyramid
        {
            MapId = mapId,
            ExtentMeters = extentMeters,
            Vec128 = vec128,
            Feat256 = feat256,
            Int256 = int256,
            Fft256Re = fft256Re,
            Fft256Im = fft256Im,
            Feat512 = feat512,
            Int512 = int512,
            Fft512Re = fft512Re,
            Fft512Im = fft512Im,
            HiFeatSize = hiFeatSize,
            FeatHi = featHi,
            HiRgbSize = hiRgbSize,
            Rgb565Hi = rgb565Hi,
        };
    }

    public static ReferencePyramid BuildReferencePyramid(byte[] rgba, int width, int height, string mapId, int extentMeters)
    {
        int hiSize = Math.Clamp(Math.Min(width, height), 512, 2048);
        var rgbaHi = width == hiSize && height == hiSize ? rgba : ResampleRgba(rgba, width, height, hiSize, hiSize);
        var featHiFloat = ExtractFeatureMap(rgbaHi, hiSize, hiSize);
        var featHi = new byte[hiSize * hiSize];
        for (int i = 0; i < featHi.Length; i++)
            featHi[i] = (byte)Math.Clamp((int)Math.Round(featHiFloat[i] * 255f), 0, 255);

        var rgb565Hi = new ushort[hiSize * hiSize];
        for (int i = 0; i < rgb565Hi.Length; i++)
        {
            int o = i * 4;
            rgb565Hi[i] = (ushort)(((rgbaHi[o] >> 3) << 11) | ((rgbaHi[o + 1] >> 2) << 5) | (rgbaHi[o + 2] >> 3));
        }

        var rgba128 = ResampleRgba(rgbaHi, hiSize, hiSize, 128, 128);
        var (vec128, _) = NormalizeVector(ExtractFeatureMap(rgba128, 128, 128));

        var rgba256 = ResampleRgba(rgbaHi, hiSize, hiSize, 256, 256);
        var feat256Float = ExtractFeatureMap(rgba256, 256, 256);
        var feat256Bytes = new byte[256 * 256];
        for (int i = 0; i < feat256Bytes.Length; i++)
            feat256Bytes[i] = (byte)Math.Clamp((int)Math.Round(feat256Float[i] * 255f), 0, 255);

        var rgba512 = ResampleRgba(rgbaHi, hiSize, hiSize, 512, 512);
        var feat512Float = ExtractFeatureMap(rgba512, 512, 512);
        var feat512Bytes = new byte[512 * 512];
        for (int i = 0; i < feat512Bytes.Length; i++)
            feat512Bytes[i] = (byte)Math.Clamp((int)Math.Round(feat512Float[i] * 255f), 0, 255);

        return BuildPyramidFromBaked(mapId, extentMeters, vec128, feat256Bytes, feat512Bytes, featHi, hiSize, rgb565Hi, hiSize);
    }

    // --- ROI Detection: Big Map (M) & Expanded Minimap (N) ---

    public static List<PixelRect> DetectBigMapBounds(byte[] rgba, int width, int height, NormalizedRect? customRoi = null)
    {
        var candidates = new List<PixelRect>();
        if (customRoi is { IsValid: true })
        {
            int x = Math.Clamp((int)Math.Round(customRoi.X * width), 0, width - 32);
            int y = Math.Clamp((int)Math.Round(customRoi.Y * height), 0, height - 32);
            int w = Math.Clamp((int)Math.Round(customRoi.W * width), 32, width - x);
            int h = Math.Clamp((int)Math.Round(customRoi.H * height), 32, height - y);
            int s = Math.Min(w, h);
            candidates.Add(new PixelRect(x, y, s, s, "custom"));
            return candidates;
        }

        double aspect = (double)width / Math.Max(1, height);
        if (aspect >= 0.92 && aspect <= 1.08)
        {
            int side = Math.Min(width, height);
            candidates.Add(new PixelRect((width - side) / 2, (height - side) / 2, side, side, "square"));
            return candidates;
        }

        // Real PUBG zoomed M-map fills the entire 16:9 viewport; using a centered clean square
        // (y: 8%..90%, side: 82% H) avoids top nav tabs, bottom action bar, and side HUD clutter!
        int cleanSide = (int)Math.Round(height * 0.82);
        int cleanX = (width - cleanSide) / 2;
        int cleanY = (int)Math.Round(height * 0.08);

        // Also detect dark side margins for 1x unzoomed full map
        var colLuma = new float[width];
        int stepY = Math.Max(1, height / 96);
        for (int x = 0; x < width; x++)
        {
            float sum = 0;
            int cnt = 0;
            for (int y = (int)(height * 0.08); y < (int)(height * 0.90); y += stepY)
            {
                int o = (y * width + x) * 4;
                sum += 0.299f * rgba[o] + 0.587f * rgba[o + 1] + 0.114f * rgba[o + 2];
                cnt++;
            }
            colLuma[x] = sum / Math.Max(1, cnt);
        }

        float edgeBg = (colLuma[Math.Min(width - 1, 8)] + colLuma[Math.Max(0, width - 9)]) * 0.5f;
        float darkCut = MathF.Max(24f, edgeBg + 10f);
        int trimL = 0;
        while (trimL < width * 0.4 && colLuma[trimL] <= darkCut) trimL++;
        int trimR = width - 1;
        while (trimR > width * 0.6 && colLuma[trimR] <= darkCut) trimR--;
        int trimW = trimR - trimL + 1;

        void Add(int side, string src, double centerX, int? explicitY = null)
        {
            int s = Math.Clamp(side, 64, Math.Min(width, height));
            int x = Math.Clamp((int)Math.Round(centerX - s * 0.5), 0, width - s);
            int y = Math.Clamp(explicitY ?? (height - s) / 2, 0, height - s);
            if (!candidates.Any(c => Math.Abs(c.W - s) <= 8 && Math.Abs(c.X - x) <= 8 && Math.Abs(c.Y - y) <= 8))
                candidates.Add(new PixelRect(x, y, s, s, src));
        }

        if (trimW >= height * 0.72 && trimW <= height * 1.04)
            Add(Math.Min(height, trimW), "margin-trimmed", (trimL + trimR + 1) * 0.5);

        Add(cleanSide, "center-clean", width * 0.5, cleanY);
        Add((int)Math.Round(height * 0.94), "pubg-94", width * 0.5);
        Add(height, "full-height", width * 0.5);
        return candidates;
    }

    // Calibrated directly from real 2560x1440 PUBG N-expanded minimap captures:
    // side = 0.424 * H (611px @ 1440p), rightMargin = 0.0333 * H (48px), bottomMargin = 0.0278 * H (40px).
    public static List<PixelRect> DetectExpandedMinimapBounds(byte[] rgba, int width, int height, NormalizedRect? customRoi = null)
    {
        var list = new List<PixelRect>();
        if (customRoi is { IsValid: true })
        {
            int x = Math.Clamp((int)Math.Round(customRoi.X * width), 0, width - 32);
            int y = Math.Clamp((int)Math.Round(customRoi.Y * height), 0, height - 32);
            int w = Math.Clamp((int)Math.Round(customRoi.W * width), 32, width - x);
            int h = Math.Clamp((int)Math.Round(customRoi.H * height), 32, height - y);
            int s = Math.Min(w, h);
            list.Add(new PixelRect(x, y, s, s, "custom-minimap"));
            return list;
        }

        double aspect = (double)width / Math.Max(1, height);
        if (aspect >= 0.92 && aspect <= 1.08)
        {
            int s = Math.Min(width, height);
            list.Add(new PixelRect((width - s) / 2, (height - s) / 2, s, s, "square-minimap"));
            return list;
        }

        (double sideRatio, double rightRatioH, double botRatioH, string tag)[] presets =
        [
            (0.424, 0.0333, 0.0278, "n-map-exact"),
            (0.445, 0.0350, 0.0360, "n-map-445"),
        ];
        foreach (var (sr, rr, br, tag) in presets)
        {
            int side = Math.Clamp((int)Math.Round(height * sr), 120, Math.Min(width, height) - 8);
            int x = Math.Clamp(width - side - (int)Math.Round(height * rr), 0, width - side);
            int y = Math.Clamp(height - side - (int)Math.Round(height * br), 0, height - side);
            list.Add(new PixelRect(x, y, side, side, tag));
        }
        return list;
    }

    // Check if pixel lies in known PUBG full-screen HUD clutter zones (chat log, vehicle widget, top/bottom bars)
    private static bool IsBigMapHudClutter(double normX, double normY)
    {
        if (normY < 0.068 || normY > 0.905) return true;                          // top tabs / bottom progress & buttons
        if (normX < 0.205 && normY >= 0.42 && normY <= 0.68) return true;         // left yellow chat / mark alerts
        if (normX < 0.20 && normY > 0.77) return true;                            // bottom-left vehicle seats & squad HP bars
        if (normX > 0.80 && normY > 0.73) return true;                            // bottom-right recall plane & airdrop info
        return false;
    }

    // --- Core NCC, Red-Zone-Tolerant Color Verification & Multi-scale 2D FFT ---

    private static bool HasMapTexture(byte[] rgba, int w, int h)
    {
        double gxSum = 0, gySum = 0;
        int cnt = 0;
        for (int y = 2; y < h - 2; y += 2)
        {
            int row = y * w;
            for (int x = 2; x < w - 2; x += 2)
            {
                int il = (row + x - 1) * 4;
                int ir = (row + x + 1) * 4;
                int it = ((y - 1) * w + x) * 4;
                int ib = ((y + 1) * w + x) * 4;
                double l = 0.299 * rgba[il] + 0.587 * rgba[il + 1] + 0.114 * rgba[il + 2];
                double r = 0.299 * rgba[ir] + 0.587 * rgba[ir + 1] + 0.114 * rgba[ir + 2];
                double t = 0.299 * rgba[it] + 0.587 * rgba[it + 1] + 0.114 * rgba[it + 2];
                double b = 0.299 * rgba[ib] + 0.587 * rgba[ib + 1] + 0.114 * rgba[ib + 2];
                gxSum += Math.Abs(r - l);
                gySum += Math.Abs(b - t);
                cnt++;
            }
        }
        return (gxSum / Math.Max(1, cnt)) >= 1.2 && (gySum / Math.Max(1, cnt)) >= 1.2;
    }

    private static double NccAtRefRectBytes(byte[] refFeat, int refSize, float[] queryFeat, int qSize, double rx0, double ry0, double rSpan)
    {
        double sumQ = 0, sumR = 0, sumQQ = 0, sumRR = 0, sumQR = 0;
        int n = qSize * qSize;
        double step = rSpan / qSize;
        const double inv255 = 1.0 / 255.0;

        for (int y = 0; y < qSize; y++)
        {
            double ry = ry0 + (y + 0.5) * step - 0.5;
            int y0 = Math.Clamp((int)Math.Floor(ry), 0, refSize - 1);
            int y1 = Math.Min(refSize - 1, y0 + 1);
            double fy = ry - y0;
            int row0 = y0 * refSize;
            int row1 = y1 * refSize;
            int qRow = y * qSize;

            for (int x = 0; x < qSize; x++)
            {
                double rx = rx0 + (x + 0.5) * step - 0.5;
                int x0 = Math.Clamp((int)Math.Floor(rx), 0, refSize - 1);
                int x1 = Math.Min(refSize - 1, x0 + 1);
                double fx = rx - x0;

                double r00 = refFeat[row0 + x0];
                double r10 = refFeat[row0 + x1];
                double r01 = refFeat[row1 + x0];
                double r11 = refFeat[row1 + x1];
                double rv = ((r00 * (1 - fx) + r10 * fx) * (1 - fy) + (r01 * (1 - fx) + r11 * fx) * fy) * inv255;
                double qv = queryFeat[qRow + x];
                sumQ += qv;
                sumR += rv;
                sumQQ += qv * qv;
                sumRR += rv * rv;
                sumQR += qv * rv;
            }
        }
        double num = sumQR - (sumQ * sumR) / n;
        double varQ = sumQQ - (sumQ * sumQ) / n;
        double varR = sumRR - (sumR * sumR) / n;
        if (varQ <= 1e-8 || varR <= 1e-8) return -1;
        return num / Math.Sqrt(varQ * varR);
    }

    private static (double R, double G, double B) UnpackRgb565(ushort p)
    {
        int r = (p >> 11) & 31;
        int g = (p >> 5) & 63;
        int b = p & 31;
        return ((r << 3) | (r >> 2), (g << 2) | (g >> 4), (b << 3) | (b >> 2));
    }

    // Green/Blue channel correlation on ultra-HD RGB565 grid (ignores red bombing-zone overlay pixels)
    private static double ColorCorrelationHi(ReferencePyramid refMap, byte[] queryRgba, int qSize, double x0, double y0, double span)
    {
        int refSize = refMap.HiRgbSize;
        var refRgb = refMap.Rgb565Hi;
        double scaleToRef = (double)refSize / refMap.ExtentMeters;
        double rx0 = x0 * scaleToRef;
        double ry0 = y0 * scaleToRef;
        double rSpan = Math.Clamp(span * scaleToRef, 24, refSize);
        double step = rSpan / qSize;

        double total = 0;
        int validChannels = 0;
        for (int ch = 0; ch < 3; ch++)
        {
            double sQ = 0, sR = 0, sQQ = 0, sRR = 0, sQR = 0;
            int n = 0;
            for (int y = 0; y < qSize; y += 2)
            {
                int ry = Math.Clamp((int)Math.Round(ry0 + (y + 0.5) * step - 0.5), 0, refSize - 1);
                int rRow = ry * refSize;
                int qRow = y * qSize;
                for (int x = 0; x < qSize; x += 2)
                {
                    int qi = (qRow + x) * 4;
                    if (ch == 0 && queryRgba[qi] > 95 && queryRgba[qi] - queryRgba[qi + 1] > 42) continue;
                    int rx = Math.Clamp((int)Math.Round(rx0 + (x + 0.5) * step - 0.5), 0, refSize - 1);
                    double qv = queryRgba[qi + ch];
                    var (rr, rg, rb) = UnpackRgb565(refRgb[rRow + rx]);
                    double rv = ch == 0 ? rr : ch == 1 ? rg : rb;
                    sQ += qv;
                    sR += rv;
                    sQQ += qv * qv;
                    sRR += rv * rv;
                    sQR += qv * rv;
                    n++;
                }
            }
            if (n < 64) continue;
            double varQ = sQQ - (sQ * sQ) / n;
            double varR = sRR - (sR * sR) / n;
            if (varQ > 12 && varR > 12)
            {
                total += (sQR - (sQ * sR) / n) / Math.Sqrt(varQ * varR);
                validChannels++;
            }
        }
        return validChannels > 0 ? total / validChannels : 0;
    }

    private static (double X0, double Y0, double Span, double Score)? FftSearchGrid(
        double[] refFftRe, double[] refFftIm, IntegralImage refInt, int gridSize, int extent,
        byte[] roiRgba, int roiSize, int tileSize)
    {
        if (tileSize < 20 || tileSize > gridSize) return null;
        var smallRgba = ResampleRgba(roiRgba, roiSize, roiSize, tileSize, tileSize);
        var feat = ExtractFeatureMap(smallRgba, tileSize, tileSize);
        var (vec, norm) = NormalizeVector(feat);
        if (norm < 1e-4) return null;

        int total = gridSize * gridSize;
        var qRe = new double[total];
        var qIm = new double[total];
        for (int y = 0; y < tileSize; y++)
        {
            int srcOff = y * tileSize;
            int dstOff = y * gridSize;
            for (int x = 0; x < tileSize; x++)
                qRe[dstOff + x] = vec[srcOff + x];
        }
        Fft2D(qRe, qIm, gridSize, false);

        var prodRe = new double[total];
        var prodIm = new double[total];
        for (int i = 0; i < total; i++)
        {
            prodRe[i] = refFftRe[i] * qRe[i] + refFftIm[i] * qIm[i];
            prodIm[i] = refFftIm[i] * qRe[i] - refFftRe[i] * qIm[i];
        }
        Fft2D(prodRe, prodIm, gridSize, true);

        int maxOff = gridSize - tileSize;
        double area = (double)tileSize * tileSize;
        double bestScore = -1;
        int bestX = 0, bestY = 0;
        for (int y = 0; y <= maxOff; y++)
        {
            int row = y * gridSize;
            for (int x = 0; x <= maxOff; x++)
            {
                var (s, s2) = refInt.Box(x, y, tileSize, tileSize);
                double varR = s2 - (s * s) / area;
                if (varR <= 1e-6) continue;
                double sc = prodRe[row + x] / Math.Sqrt(varR);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestX = x;
                    bestY = y;
                }
            }
        }
        return (
            (double)bestX / gridSize * extent,
            (double)bestY / gridSize * extent,
            (double)tileSize / gridSize * extent,
            bestScore);
    }

    // Ultra-HD sub-pixel refinement on pre-baked 4096x4096 (2.0 m/px) / 2048x2048 feature grid!
    private static (double X0, double Y0, double Span, double Score) RefineViewportHi(
        ReferencePyramid refMap, float[] queryFeat, int qSize, double initX0, double initY0, double initSpan, double minSpanMeters = 240)
    {
        int refSize = refMap.HiFeatSize;
        double scaleToRef = (double)refSize / refMap.ExtentMeters;
        double minRefSpan = Math.Max(32, minSpanMeters * scaleToRef);
        double rx0 = initX0 * scaleToRef;
        double ry0 = initY0 * scaleToRef;
        double rSpan = Math.Clamp(initSpan * scaleToRef, minRefSpan, refSize);
        double best = NccAtRefRectBytes(refMap.FeatHi, refSize, queryFeat, qSize, rx0, ry0, rSpan);

        double[] steps = [Math.Max(16.0, rSpan * 0.07), Math.Max(6.0, rSpan * 0.025), Math.Max(2.0, rSpan * 0.008), 0.75];
        foreach (double step in steps)
        {
            bool improved = true;
            int iter = 0;
            while (improved && iter < 6)
            {
                improved = false;
                iter++;
                double sStep = step * 1.25;
                (double tx, double ty, double ts)[] trials =
                [
                    (rx0 - step, ry0, rSpan),
                    (rx0 + step, ry0, rSpan),
                    (rx0, ry0 - step, rSpan),
                    (rx0, ry0 + step, rSpan),
                    (rx0 - sStep * 0.5, ry0 - sStep * 0.5, rSpan + sStep),
                    (rx0 + sStep * 0.5, ry0 + sStep * 0.5, rSpan - sStep),
                ];
                foreach (var (tx, ty, ts) in trials)
                {
                    double cs = Math.Clamp(ts, minRefSpan, refSize);
                    double cx = Math.Clamp(tx, 0, refSize - cs);
                    double cy = Math.Clamp(ty, 0, refSize - cs);
                    double sc = NccAtRefRectBytes(refMap.FeatHi, refSize, queryFeat, qSize, cx, cy, cs);
                    if (sc > best + 1e-4)
                    {
                        best = sc;
                        rx0 = cx;
                        ry0 = cy;
                        rSpan = cs;
                        improved = true;
                    }
                }
            }
        }
        return (
            rx0 / refSize * refMap.ExtentMeters,
            ry0 / refSize * refMap.ExtentMeters,
            rSpan / refSize * refMap.ExtentMeters,
            best);
    }

    public static (string MapId, double Score, double Margin)? IdentifyBestMap(
        byte[] rgba, int width, int height, IReadOnlyDictionary<string, float[]> thumbs128, NormalizedRect? customBigMapRoi = null)
    {
        var rois = DetectBigMapBounds(rgba, width, height, customBigMapRoi);
        var bestByMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // Evaluate ALL candidate ROIs (including pubg-94 and full-height!) so 1x full-map switches reliably on 16:9 screens
        foreach (var roi in rois)
        {
            var patch128 = ResampleRgba(rgba, width, height, 128, 128, roi);
            var (vec, norm) = NormalizeVector(ExtractFeatureMap(patch128, 128, 128));
            if (norm <= 1e-4) continue;
            foreach (var (id, refVec) in thumbs128)
            {
                double sc = Dot(vec, refVec);
                if (!bestByMap.TryGetValue(id, out double prev) || sc > prev)
                    bestByMap[id] = sc;
            }
        }
        if (bestByMap.Count == 0) return null;
        var ranked = bestByMap.OrderByDescending(kv => kv.Value).ToList();
        double top1 = ranked[0].Value;
        double top2 = ranked.Count > 1 ? ranked[1].Value : 0;
        return (ranked[0].Key, top1, top1 - top2);
    }

    // --- Big Map (M) Registration: supports 1x full map AND 1.1x..14x fullscreen zoomed views ---

    public ViewportRect RegisterBigMap(byte[] rgba, int width, int height, ReferencePyramid refMap, NormalizedRect? customRoi = null)
    {
        const double fullThreshold = 0.42;
        const double minReliableScore = 0.35;
        var rois = DetectBigMapBounds(rgba, width, height, customRoi);

        PixelRect bestFullRoi = rois[0];
        double bestFullScore = -1;

        for (int i = 0; i < rois.Count; i++)
        {
            var roi = rois[i];
            var patch128 = ResampleRgba(rgba, width, height, 128, 128, roi);
            var (vec, norm) = NormalizeVector(ExtractFeatureMap(patch128, 128, 128));
            double sc = norm > 1e-4 ? Dot(vec, refMap.Vec128) : -1;
            if (sc > bestFullScore)
            {
                bestFullScore = sc;
                bestFullRoi = roi;
            }
        }

        // Pass 1: 1x full-map fast path
        if (bestFullScore >= fullThreshold)
        {
            var patch80 = ResampleRgba(rgba, width, height, 80, 80, bestFullRoi);
            var feat80 = ExtractFeatureMap(patch80, 80, 80);
            var refined = RefineViewportHi(refMap, feat80, 80, 0, 0, refMap.ExtentMeters);
            double colorScore = ColorCorrelationHi(refMap, patch80, 80, refined.X0, refined.Y0, refined.Span);
            double finalScore = Math.Max(bestFullScore, refined.Score);
            return new ViewportRect(
                refined.X0, refined.Y0, refined.Span, refined.Span,
                refMap.ExtentMeters / refined.Span, finalScore,
                finalScore >= minReliableScore && colorScore >= 0.25,
                bestFullRoi, "big-full");
        }

        // Prefer center-clean ROI for zoomed fullscreen maps (avoids top tabs & bottom bar)
        var zoomRoi = rois.FirstOrDefault(r => r.Source == "center-clean") ?? rois[0];
        var zoomPatch80 = ResampleRgba(rgba, width, height, 80, 80, zoomRoi);
        if (!HasMapTexture(zoomPatch80, 80, 80))
            return new ViewportRect(0, 0, refMap.ExtentMeters, refMap.ExtentMeters, 1, Math.Max(0, bestFullScore), false, zoomRoi, "low-texture");

        var zoomFeat80 = ExtractFeatureMap(zoomPatch80, 80, 80);

        // Pass 2: Fast tracked neighborhood search when zooming/panning smoothly
        if (_prevBigMapViewport is { Reliable: true } prev)
        {
            var refined = RefineViewportHi(refMap, zoomFeat80, 80, prev.X0, prev.Y0, prev.SpanX);
            double colorScore = ColorCorrelationHi(refMap, zoomPatch80, 80, refined.X0, refined.Y0, refined.Span);
            double zoom = refMap.ExtentMeters / refined.Span;
            if (refined.Score >= 0.44 && colorScore >= 0.28)
            {
                return new ViewportRect(refined.X0, refined.Y0, refined.Span, refined.Span, zoom, refined.Score, true, zoomRoi, "big-tracked");
            }
        }

        // Pass 3: Dual-pyramid multi-scale FFT covering 1.1x..19x zoom, refined on 4096px ultra-HD grid!
        var patch256 = ResampleRgba(rgba, width, height, 256, 256, zoomRoi);

        int[] tiles256 = [228, 196, 168, 144, 122, 104, 88, 74];
        var res256 = new (double X0, double Y0, double Span, double Score)?[tiles256.Length];
        Parallel.For(0, tiles256.Length, LowImpactParallel, i =>
        {
            res256[i] = FftSearchGrid(refMap.Fft256Re, refMap.Fft256Im, refMap.Int256, 256, refMap.ExtentMeters, patch256, 256, tiles256[i]);
        });

        // Covers 1.1x..28x zoom (including exact PUBG 10x=52, 20x=26 max-zoom city/military base closeups!)
        int[] tiles512 = [132, 114, 98, 84, 72, 62, 52, 44, 36, 31, 26, 22, 18];
        var res512 = new (double X0, double Y0, double Span, double Score)?[tiles512.Length];
        Parallel.For(0, tiles512.Length, LowImpactParallel, i =>
        {
            res512[i] = FftSearchGrid(refMap.Fft512Re, refMap.Fft512Im, refMap.Int512, 512, refMap.ExtentMeters, patch256, 256, tiles512[i]);
        });

        var topCandidates = res256.Concat(res512)
            .Where(r => r.HasValue && r.Value.Score >= 0.24)
            .Select(r => r!.Value)
            .OrderByDescending(r => r.Score)
            .Take(6)
            .ToList();

        ViewportRect bestZoomed = new(0, 0, refMap.ExtentMeters, refMap.ExtentMeters, 1, Math.Max(0, bestFullScore), false, zoomRoi, "big-rejected");
        foreach (var cand in topCandidates)
        {
            var refined = RefineViewportHi(refMap, zoomFeat80, 80, cand.X0, cand.Y0, cand.Span, minSpanMeters: 160);
            double colorScore = ColorCorrelationHi(refMap, zoomPatch80, 80, refined.X0, refined.Y0, refined.Span);
            double zoom = refMap.ExtentMeters / refined.Span;
            double finalScore = Math.Max(cand.Score * 0.92, refined.Score);
            double reqScore = minReliableScore + 0.03 * Math.Max(0, Math.Log2(zoom));
            bool ok = finalScore >= reqScore && colorScore >= 0.26;
            if (finalScore > bestZoomed.Score)
            {
                bestZoomed = new ViewportRect(
                    refined.X0, refined.Y0, refined.Span, refined.Span, zoom, finalScore, ok, zoomRoi, "big-fft-4k");
            }
        }
        return bestZoomed;
    }

    // --- N-Expanded Minimap Registration (400m..850m high-precision 512 FFT + 1024 refine) ---

    public ViewportRect RegisterExpandedMinimap(byte[] rgba, int width, int height, ReferencePyramid refMap, NormalizedRect? customRoi = null)
    {
        var spec = MapCatalog.Resolve(refMap.MapId);
        var rois = DetectExpandedMinimapBounds(rgba, width, height, customRoi);
        var primaryRoi = rois[0];

        var patch80 = ResampleRgba(rgba, width, height, 80, 80, primaryRoi);
        if (!HasMapTexture(patch80, 80, 80))
            return new ViewportRect(0, 0, spec.DefaultMinimapSpanMeters, spec.DefaultMinimapSpanMeters, refMap.ExtentMeters / spec.DefaultMinimapSpanMeters, 0, false, primaryRoi, "n-low-texture");

        var feat80 = ExtractFeatureMap(patch80, 80, 80);

        // Fast local path when previous position is known
        if (_prevMinimapViewport is { Reliable: true } || _lastSelfWorldPos.HasValue)
        {
            double baseSpan = _prevMinimapViewport?.SpanX ?? spec.DefaultMinimapSpanMeters;
            double initCx = _lastSelfWorldPos?.X ?? (_prevMinimapViewport!.X0 + _prevMinimapViewport.SpanX * 0.5);
            double initCy = _lastSelfWorldPos?.Y ?? (_prevMinimapViewport!.Y0 + _prevMinimapViewport.SpanY * 0.5);
            double[] spanMults = [1.0, 0.85, 1.18, 1.45];

            (double X0, double Y0, double Span, double Score) bestLocal = (0, 0, baseSpan, -1);
            foreach (double mult in spanMults)
            {
                double s = Math.Clamp(baseSpan * mult, 280, refMap.ExtentMeters * 0.45);
                double x0 = Math.Clamp(initCx - s * 0.5, 0, refMap.ExtentMeters - s);
                double y0 = Math.Clamp(initCy - s * 0.5, 0, refMap.ExtentMeters - s);
                var cand = RefineViewportHi(refMap, feat80, 80, x0, y0, s, minSpanMeters: 240);
                if (cand.Score > bestLocal.Score) bestLocal = cand;
            }
            if (bestLocal.Score >= 0.40)
            {
                double colorScore = ColorCorrelationHi(refMap, patch80, 80, bestLocal.X0, bestLocal.Y0, bestLocal.Span);
                if (colorScore >= 0.25)
                {
                    return new ViewportRect(
                        bestLocal.X0, bestLocal.Y0, bestLocal.Span, bestLocal.Span,
                        refMap.ExtentMeters / bestLocal.Span, bestLocal.Score, true, primaryRoi, "n-tracked-4k");
                }
            }
        }

        // Global 512-grid parallel FFT covering 340m..1050m, refined on 4096px ultra-HD feature grid!
        double[] spanMeters = [360, 400, 450, 520, 600, 700, 820, 960];
        var tileSizes = spanMeters
            .Select(m => (int)Math.Round(m / refMap.ExtentMeters * 512.0))
            .Where(t => t >= 22 && t <= 220)
            .Distinct()
            .ToArray();

        ViewportRect bestOverall = new(0, 0, spec.DefaultMinimapSpanMeters, spec.DefaultMinimapSpanMeters, 1, 0, false, primaryRoi, "n-rejected");

        foreach (var roi in rois.Take(customRoi is { IsValid: true } ? 1 : 2))
        {
            var roiPatch = ResampleRgba(rgba, width, height, 256, 256, roi);
            var hits = new (double X0, double Y0, double Span, double Score)?[tileSizes.Length];
            Parallel.For(0, tileSizes.Length, LowImpactParallel, i =>
            {
                hits[i] = FftSearchGrid(refMap.Fft512Re, refMap.Fft512Im, refMap.Int512, 512, refMap.ExtentMeters, roiPatch, 256, tileSizes[i]);
            });

            var topHits = hits.Where(h => h.HasValue && h.Value.Score >= 0.28)
                .Select(h => h!.Value)
                .OrderByDescending(h => h.Score)
                .Take(3)
                .ToList();

            var roi80 = roi == primaryRoi ? patch80 : ResampleRgba(rgba, width, height, 80, 80, roi);
            var f80 = roi == primaryRoi ? feat80 : ExtractFeatureMap(roi80, 80, 80);

            foreach (var hit in topHits)
            {
                var refined = RefineViewportHi(refMap, f80, 80, hit.X0, hit.Y0, hit.Span, minSpanMeters: 240);
                double colorScore = ColorCorrelationHi(refMap, roi80, 80, refined.X0, refined.Y0, refined.Span);
                double finalScore = Math.Max(hit.Score * 0.94, refined.Score);
                bool reliable = finalScore >= 0.39 && colorScore >= 0.24;

                if (finalScore > bestOverall.Score)
                {
                    bestOverall = new ViewportRect(
                        refined.X0, refined.Y0, refined.Span, refined.Span,
                        refMap.ExtentMeters / refined.Span, finalScore, reliable, roi, "n-fft-4k");
                }
            }
            if (bestOverall.Reliable) break;
        }
        return bestOverall;
    }

    // --- Color Classification & Real PUBG Icon Morphology Detection ---

    public static (double H, double S, double V) RgbToHsv(byte r, byte g, byte b)
    {
        double rn = r / 255.0, gn = g / 255.0, bn = b / 255.0;
        double max = Math.Max(rn, Math.Max(gn, bn));
        double min = Math.Min(rn, Math.Min(gn, bn));
        double delta = max - min;
        double h = 0;
        if (delta > 1e-6)
        {
            if (max == rn) h = 60.0 * (((gn - bn) / delta) % 6.0);
            else if (max == gn) h = 60.0 * ((bn - rn) / delta + 2.0);
            else h = 60.0 * ((rn - gn) / delta + 4.0);
            if (h < 0) h += 360.0;
        }
        double s = max > 1e-6 ? delta / max : 0;
        return (h, s, max);
    }

    private static bool HueInRange(double h, double min, double max) =>
        min <= max ? (h >= min && h <= max) : (h >= min || h <= max);

    private static double HueDist(double a, double b)
    {
        double d = Math.Abs(a - b);
        return d > 180 ? 360 - d : d;
    }

    public static int ClassifyTeamColor(byte r, byte g, byte b, TeamColorSpec[] slots)
    {
        var (h, s, v) = RgbToHsv(r, g, b);
        int bestSlot = 0;
        double bestDist = double.PositiveInfinity;
        for (int i = 0; i < slots.Length; i++)
        {
            var spec = slots[i];
            if (s < spec.MinSat || v < spec.MinVal) continue;
            if (!HueInRange(h, spec.HueMin, spec.HueMax)) continue;
            double d = HueDist(h, spec.Hue);
            if (d < bestDist)
            {
                bestDist = d;
                bestSlot = spec.Slot;
            }
        }
        return bestSlot;
    }

    private static (double R, double G, double B) SampleRefRgbHi(ReferencePyramid refMap, double u, double v)
    {
        int size = refMap.HiRgbSize;
        var rgb565 = refMap.Rgb565Hi;
        double rx = Math.Clamp(u * (size - 1), 0, size - 1);
        double ry = Math.Clamp(v * (size - 1), 0, size - 1);
        int x0 = (int)Math.Floor(rx);
        int y0 = (int)Math.Floor(ry);
        int x1 = Math.Min(size - 1, x0 + 1);
        int y1 = Math.Min(size - 1, y0 + 1);
        double fx = rx - x0, fy = ry - y0;
        var (r00, g00, b00) = UnpackRgb565(rgb565[y0 * size + x0]);
        var (r10, g10, b10) = UnpackRgb565(rgb565[y0 * size + x1]);
        var (r01, g01, b01) = UnpackRgb565(rgb565[y1 * size + x0]);
        var (r11, g11, b11) = UnpackRgb565(rgb565[y1 * size + x1]);
        double a00 = (1 - fx) * (1 - fy);
        double a10 = fx * (1 - fy);
        double a01 = (1 - fx) * fy;
        double a11 = fx * fy;
        return (
            r00 * a00 + r10 * a10 + r01 * a01 + r11 * a11,
            g00 * a00 + g10 * a10 + g01 * a01 + g11 * a11,
            b00 * a00 + b10 * a10 + b01 * a01 + b11 * a11);
    }

    private sealed class Blob
    {
        public int Slot;
        public int Area;
        public int MinX, MaxX, MinY, MaxY;
        public double Cx, Cy;
        public List<int> Pixels = [];
        public int W => MaxX - MinX + 1;
        public int H => MaxY - MinY + 1;
    }

    private sealed record ClassifiedShape(
        int Slot,
        EntityKind Kind,
        double PinScore,
        double PlayerScore,
        double Confidence,
        bool IsSelfHint,
        double AnchorX,
        double AnchorY);

    private static List<Blob> ExtractComponentsRect(byte[] labels, int w, int h, int targetSlot, int minArea, int maxSpan)
    {
        var visited = new byte[w * h];
        var queue = new int[w * h];
        var comps = new List<Blob>();

        for (int y = 2; y < h - 2; y++)
        {
            int row = y * w;
            for (int x = 2; x < w - 2; x++)
            {
                int start = row + x;
                if (visited[start] != 0 || labels[start] != targetSlot) continue;

                int head = 0, tail = 0;
                queue[tail++] = start;
                visited[start] = 1;

                int area = 0, minX = x, maxX = x, minY = y, maxY = y;
                double sumX = 0, sumY = 0;
                var pixels = new List<int>(64);

                while (head < tail)
                {
                    int idx = queue[head++];
                    int px = idx % w;
                    int py = idx / w;
                    area++;
                    sumX += px;
                    sumY += py;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                    if (pixels.Count < 4000) pixels.Add(idx);

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = py + dy;
                        if (ny < 1 || ny >= h - 1) continue;
                        int nRow = ny * w;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = px + dx;
                            if (nx < 1 || nx >= w - 1) continue;
                            int nIdx = nRow + nx;
                            if (visited[nIdx] == 0 && labels[nIdx] == targetSlot)
                            {
                                visited[nIdx] = 1;
                                queue[tail++] = nIdx;
                            }
                        }
                    }
                }

                int bw = maxX - minX + 1;
                int bh = maxY - minY + 1;
                if (area < minArea || bw > maxSpan || bh > maxSpan) continue;
                comps.Add(new Blob
                {
                    Slot = targetSlot,
                    Area = area,
                    MinX = minX,
                    MaxX = maxX,
                    MinY = minY,
                    MaxY = maxY,
                    Cx = sumX / area,
                    Cy = sumY / area,
                    Pixels = pixels,
                });
            }
        }
        return comps;
    }

    private static List<Blob> MergeComponents(List<Blob> comps, int maxGap, int maxSpan)
    {
        var list = comps.ToList();
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                var a = list[i];
                if (a is null) continue;
                for (int j = i + 1; j < list.Count; j++)
                {
                    var b = list[j];
                    if (b is null) continue;
                    int gapX = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
                    int gapY = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
                    if (gapX > maxGap || gapY > maxGap) continue;
                    int minX = Math.Min(a.MinX, b.MinX);
                    int maxX = Math.Max(a.MaxX, b.MaxX);
                    int minY = Math.Min(a.MinY, b.MinY);
                    int maxY = Math.Max(a.MaxY, b.MaxY);
                    if (maxX - minX + 1 > maxSpan || maxY - minY + 1 > maxSpan) continue;
                    int total = a.Area + b.Area;
                    a.Cx = (a.Cx * a.Area + b.Cx * b.Area) / total;
                    a.Cy = (a.Cy * a.Area + b.Cy * b.Area) / total;
                    a.Area = total;
                    a.MinX = minX;
                    a.MaxX = maxX;
                    a.MinY = minY;
                    a.MaxY = maxY;
                    a.Pixels.AddRange(b.Pixels);
                    list[j] = null!;
                    changed = true;
                }
            }
        }
        return list.Where(x => x is not null).ToList();
    }

    // Calibrated on 15 real 2560x1440 PUBG captures:
    // - Player/teammate circle: aspect ~0.82-1.10, solid colored core (inCol >= 0.36, inDark ~0), white inner digit, WHITE directional facing arrow on rim!
    // - Map marker pin: FIXED vertical downward-pointing teardrop (aspect >= 1.14, taperRatio <= 0.58, centered bottom tip tipOff <= 0.18, hollow core inCol <= 0.34, NO white arrow!)
    private static ClassifiedShape? ClassifyShape(Blob comp, byte[] workRgba, byte[] labels, int workW, int workH, double scaleRef)
    {
        int w = comp.W, h = comp.H;
        double aspect = (double)h / Math.Max(1, w);
        double fillRatio = (double)comp.Area / Math.Max(1, w * h);
        double avgRowWidth = (double)comp.Area / Math.Max(1, h);
        int minIconPx = Math.Max(5, (int)Math.Round(scaleRef * 7.0));

        // Filter thin diagonal blue-zone lines & tiny noise while keeping hollow PUBG pins (fill ~0.32, avgRowWidth ~3.5+)
        if (fillRatio < 0.24 || avgRowWidth < 3.1) return null;
        if (aspect < 0.55 || aspect > 2.2) return null;
        if (w < minIconPx || h < minIconPx) return null;

        // Real PUBG icons always sit on a dark contrast outline (except on bright roofs/snow)
        int borderSamples = 0, borderDark = 0;
        for (int px = Math.Max(0, comp.MinX - 2); px <= Math.Min(workW - 1, comp.MaxX + 2); px += 2)
        {
            foreach (int py in new[] { Math.Max(0, comp.MinY - 2), Math.Min(workH - 1, comp.MaxY + 2) })
            {
                int o = (py * workW + px) * 4;
                double luma = 0.299 * workRgba[o] + 0.587 * workRgba[o + 1] + 0.114 * workRgba[o + 2];
                borderSamples++;
                if (luma < 72) borderDark++;
            }
        }
        for (int py = Math.Max(0, comp.MinY - 1); py <= Math.Min(workH - 1, comp.MaxY + 1); py += 2)
        {
            foreach (int px in new[] { Math.Max(0, comp.MinX - 2), Math.Min(workW - 1, comp.MaxX + 2) })
            {
                int o = (py * workW + px) * 4;
                double luma = 0.299 * workRgba[o] + 0.587 * workRgba[o + 1] + 0.114 * workRgba[o + 2];
                borderSamples++;
                if (luma < 72) borderDark++;
            }
        }
        double borderDarkRatio = (double)borderDark / Math.Max(1, borderSamples);

        // Inspect core interior (25%..75% X, 22%..68% Y):
        // - Player circles are SOLID colored (inCol >= 0.36, inDark ~0) with a bright WHITE inner digit (inWht >= 0.10)
        // - Map pins are HOLLOW (inCol <= 0.33) with a dark translucent interior (inDark >= 0.15 on normal terrain)
        int ix0 = (int)(comp.MinX + w * 0.25), ix1 = (int)Math.Ceiling(comp.MaxX - w * 0.25);
        int iy0 = (int)(comp.MinY + h * 0.22), iy1 = (int)Math.Ceiling(comp.MaxY - h * 0.32);
        int darkInner = 0, colorInner = 0, whiteInner = 0, totalInner = 0;
        for (int py = iy0; py <= iy1; py++)
        {
            for (int px = ix0; px <= ix1; px++)
            {
                if (px < 0 || py < 0 || px >= workW || py >= workH) continue;
                totalInner++;
                int idx = py * workW + px;
                if (labels[idx] == comp.Slot) colorInner++;
                int o = idx * 4;
                int r = workRgba[o], g = workRgba[o + 1], b = workRgba[o + 2];
                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                double luma = 0.299 * r + 0.587 * g + 0.114 * b;
                if (luma < 72) darkInner++;
                if (maxC >= 195 && maxC - minC <= 42) whiteInner++;
            }
        }
        double innerDarkRatio = (double)darkInner / Math.Max(1, totalInner);
        double innerColorRatio = (double)colorInner / Math.Max(1, totalInner);
        double innerWhiteRatio = (double)whiteInner / Math.Max(1, totalInner);

        // Real PUBG icons on dark terrain have a dark outline or dark interior;
        // on bright white roofs/snow the translucent interior brightens, so also allow clean tapered teardrops (checked below).
        if (comp.Slot == 3 && fillRatio < 0.30 && borderDarkRatio < 0.22 && innerDarkRatio < 0.18) return null;

        var rowMin = new int[h];
        var rowMax = new int[h];
        var rowCount = new int[h];
        var rowSumX = new double[h];
        Array.Fill(rowMin, workW);
        Array.Fill(rowMax, -1);

        foreach (int idx in comp.Pixels)
        {
            int px = idx % workW;
            int py = idx / workW;
            int ry = py - comp.MinY;
            if (ry < 0 || ry >= h) continue;
            if (px < rowMin[ry]) rowMin[ry] = px;
            if (px > rowMax[ry]) rowMax[ry] = px;
            rowCount[ry]++;
            rowSumX[ry] += px;
        }

        int topMaxSpan = 1;
        int topEnd = Math.Max(1, (int)(h * 0.58));
        for (int r = 0; r < topEnd; r++)
        {
            if (rowMax[r] >= rowMin[r])
                topMaxSpan = Math.Max(topMaxSpan, rowMax[r] - rowMin[r] + 1);
        }

        int botStart = Math.Min(h - 1, (int)(h * 0.72));
        int tipStart = Math.Max(0, h - Math.Max(2, (int)Math.Ceiling(h * 0.18)));
        double botSpanSum = 0, tipSumX = 0;
        int botRows = 0, tipCount = 0;
        for (int r = botStart; r < h; r++)
        {
            if (rowMax[r] >= rowMin[r])
            {
                botSpanSum += rowMax[r] - rowMin[r] + 1;
                botRows++;
            }
            if (r >= tipStart && rowCount[r] > 0)
            {
                tipSumX += rowSumX[r];
                tipCount += rowCount[r];
            }
        }
        double taperRatio = (botRows > 0 ? botSpanSum / botRows : topMaxSpan) / topMaxSpan;
        double midX = (comp.MinX + comp.MaxX) * 0.5;
        double tipX = tipCount > 0 ? tipSumX / tipCount : midX;
        double tipOffsetRatio = Math.Abs(tipX - midX) / Math.Max(1.0, w);

        // In top-right killfeed zone, reject small square/low-aspect killfeed team-number badges while keeping real teardrop map pins!
        double normCenterX = midX / workW;
        double normCenterY = (comp.MinY + comp.MaxY) * 0.5 / workH;
        if (normCenterX > 0.78 && normCenterY < 0.22 && (aspect < 1.14 || h < Math.Round(scaleRef * 11.5)))
            return null;

        // Filter rectangular killfeed squad-number badges (near-100% rectangular fill, no taper)
        if (fillRatio >= 0.86 && taperRatio >= 0.88) return null;

        // Fixed vertical downward-pointing teardrop check (real PUBG pins NEVER rotate and are ALWAYS taller than wide with centered bottom tip!)
        double cyOffset = (comp.Cy - comp.MinY) / Math.Max(1, h);
        bool isVerticalTeardrop = aspect >= 1.14 && taperRatio <= 0.62 && tipOffsetRatio <= 0.22;

        // Reject faint non-tapered background fragments with neither dark outline nor dark interior (keeps clean teardrops on bright roofs/snow!)
        if (!isVerticalTeardrop && borderDarkRatio < 0.16 && innerDarkRatio < 0.15 && fillRatio < 0.55 && innerColorRatio < 0.36) return null;

        // Detect PUBG Player's WHITE directional facing arrow attached to the rim of the circle!
        // Real players (self + all teammates) have a bright white triangular arrow pointing in their facing direction (0..360 deg);
        // map marker pins NEVER have a white directional arrow on their rim.
        double cxMid = midX;
        double cyMid = (comp.MinY + comp.MaxY) * 0.5;
        double rOuter = Math.Max(w, h) * 0.5;
        double arrowMinR = rOuter * 0.85;
        double arrowMaxR = rOuter + Math.Max(4.5, 5.5 * scaleRef);
        int aPad = (int)Math.Ceiling(arrowMaxR);
        var arrowSectors = new int[12];
        int totalArrowWhite = 0;
        for (int py = Math.Max(0, (int)Math.Floor(cyMid - aPad)); py <= Math.Min(workH - 1, (int)Math.Ceiling(cyMid + aPad)); py++)
        {
            for (int px = Math.Max(0, (int)Math.Floor(cxMid - aPad)); px <= Math.Min(workW - 1, (int)Math.Ceiling(cxMid + aPad)); px++)
            {
                double dist = MathCompat.hypot(px - cxMid, py - cyMid);
                if (dist < arrowMinR || dist > arrowMaxR) continue;
                int idx = py * workW + px;
                if (labels[idx] == comp.Slot) continue;
                int o = idx * 4;
                int r = workRgba[o], g = workRgba[o + 1], b = workRgba[o + 2];
                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                if (maxC >= 200 && maxC - minC <= 38)
                {
                    totalArrowWhite++;
                    double ang = Math.Atan2(py - cyMid, px - cxMid);
                    if (ang < 0) ang += Math.PI * 2.0;
                    int sec = (int)(ang / (Math.PI / 6.0)) % 12;
                    arrowSectors[sec]++;
                }
            }
        }
        int arrowPeak2 = 0;
        for (int i = 0; i < 12; i++)
            arrowPeak2 = Math.Max(arrowPeak2, arrowSectors[i] + arrowSectors[(i + 1) % 12]);
        double arrowFocus = totalArrowWhite > 0 ? (double)arrowPeak2 / totalArrowWhite : 0;
        int minArrowPx = Math.Max(2, (int)Math.Round(3.0 * scaleRef * scaleRef));
        bool hasWhiteArrow = arrowPeak2 >= minArrowPx && arrowFocus >= 0.34;
        bool hasStrongWhiteCone = arrowPeak2 >= Math.Max(5, (int)Math.Round(6.0 * scaleRef * scaleRef)) && arrowFocus >= 0.50;

        // Score Pin vs Player using BOTH fixed vertical orientation AND white facing-arrow + hollow-vs-solid core!
        double pinScore = 0;
        if (isVerticalTeardrop)
        {
            pinScore += Math.Clamp((aspect - 1.06) * 1.7, 0, 0.65);
            pinScore += Math.Clamp((0.66 - taperRatio) * 1.4, 0, 0.60);
            if (tipOffsetRatio <= 0.12) pinScore += 0.22;
            if (fillRatio <= 0.52) pinScore += Math.Clamp((0.58 - fillRatio) * 1.4, 0, 0.40);
            if (innerColorRatio <= 0.34) pinScore += 0.35;
            if (innerDarkRatio >= 0.12) pinScore += 0.25;
            if (cyOffset <= 0.46) pinScore += Math.Clamp((0.48 - cyOffset) * 1.8, 0, 0.25);
            // A real pin NEVER has a white directional facing arrow on its rim!
            if (hasWhiteArrow) pinScore -= 0.55;
        }
        else
        {
            pinScore = 0.05;
        }

        double playerScore = 0;
        if (aspect >= 0.72 && aspect <= 1.14) playerScore += 0.50;
        else if (!isVerticalTeardrop && aspect > 1.14 && aspect <= 1.50) playerScore += 0.20;
        if (innerColorRatio >= 0.36) playerScore += Math.Clamp((innerColorRatio - 0.30) * 1.1, 0, 0.45);
        if (fillRatio >= 0.46) playerScore += Math.Clamp((fillRatio - 0.42) * 1.4, 0, 0.42);
        if (taperRatio >= 0.54) playerScore += Math.Clamp((taperRatio - 0.48) * 0.9, 0, 0.30);
        if (Math.Abs(cyOffset - 0.5) <= 0.10) playerScore += 0.20;
        if (innerWhiteRatio >= 0.09 && innerColorRatio >= 0.36 && innerDarkRatio <= 0.08) playerScore += 0.22;
        if (hasWhiteArrow) playerScore += 0.45;
        if (hasStrongWhiteCone) playerScore += 0.15;

        var kind = pinScore > playerScore ? EntityKind.Marker : EntityKind.Player;
        double confidence = Math.Clamp(0.64 + Math.Abs(pinScore - playerScore) * 0.40 + Math.Min(0.15, fillRatio * 0.20), 0.58, 0.99);

        // Real PUBG hollow pin tip extends cleanly down to maxY (plus ~1px dark rim)
        double tipY = kind == EntityKind.Marker ? Math.Min(workH - 1, comp.MaxY + (fillRatio > 0.50 ? Math.Clamp(h * 0.14, 1.0, 2.8) : 1.0)) : comp.Cy;
        double anchorX = kind == EntityKind.Marker ? tipX : comp.Cx * 0.55 + midX * 0.45;
        double anchorY = kind == EntityKind.Marker ? tipY : comp.Cy * 0.55 + cyMid * 0.45;

        return new ClassifiedShape(comp.Slot, kind, pinScore, playerScore, confidence, hasStrongWhiteCone, anchorX, anchorY);
    }

    private static int ClassifyTeamColorRelaxed(byte r, byte g, byte b, TeamColorSpec[] slots)
    {
        var (h, s, v) = RgbToHsv(r, g, b);
        if (s < 0.28 || v < 0.34) return 0;
        int bestSlot = 0;
        double bestDist = double.PositiveInfinity;
        foreach (var spec in slots)
        {
            if (s < spec.MinSat * 0.68 || v < spec.MinVal * 0.74) continue;
            if (!HueInRange(h, spec.HueMin, spec.HueMax)) continue;
            double d = HueDist(h, spec.Hue);
            if (d < bestDist) { bestDist = d; bestSlot = spec.Slot; }
        }
        return bestSlot;
    }

    private sealed record RingCandidate(int Slot, double Cx, double Cy, double Score);

    private static bool HasMaskNear(byte[] mask, int w, int h, int x, int y, byte slot, int rad = 1)
    {
        int x0 = Math.Max(0, x - rad);
        int x1 = Math.Min(w - 1, x + rad);
        int y0 = Math.Max(0, y - rad);
        int y1 = Math.Min(h - 1, y + rad);
        for (int yy = y0; yy <= y1; yy++)
        {
            int row = yy * w;
            for (int xx = x0; xx <= x1; xx++)
                if (mask[row + xx] == slot) return true;
        }
        return false;
    }

    // Detects PUBG's in-game Alt+Right-Click Waypoint Route lines:
    // two (or more) hollow team-colored ring nodes connected by a thin straight same-color line.
    private static (List<DetectedLine> Lines, List<(double X, double Y)> VerifiedNodes) DetectWaypointLines(
        byte[] workRgba, byte[] strictLabels, byte[] lineLabels, int workW, int workH,
        PixelRect scanRoi, PixelRect roi, ViewportRect viewport, ReferencePyramid? refMap,
        double scaleRef, List<DetectedPlayer> players, int selfId)
    {
        var lines = new List<DetectedLine>();
        var verifiedNodes = new List<(double X, double Y)>();

        double rRing = Math.Clamp(4.25 * scaleRef, 3.2, 10.0);
        int rCard = Math.Max(3, (int)Math.Round(rRing));
        int margin = rCard + 3;
        if (workW <= margin * 2 || workH <= margin * 2) return (lines, verifiedNodes);

        double srcXPerWorkPx = (double)scanRoi.W / workW;
        double srcYPerWorkPx = (double)scanRoi.H / workH;
        double metersPerSrcPxX = viewport.SpanX / roi.W;
        double metersPerSrcPxY = viewport.SpanY / roi.H;
        int extent = refMap?.ExtentMeters ?? (int)Math.Round(viewport.SpanX);

        // Precompute 16 unit-circle directions for ring sampling
        const int AngleSamples = 16;
        var cosA = new double[AngleSamples];
        var sinA = new double[AngleSamples];
        for (int a = 0; a < AngleSamples; a++)
        {
            double th = a * (2.0 * Math.PI / AngleSamples);
            cosA[a] = Math.Cos(th) * rRing;
            sinA[a] = Math.Sin(th) * rRing;
        }

        // Count per-slot pixels to skip absent slots instantly
        var slotCounts = new int[5];
        var slotMinX = new int[5]; Array.Fill(slotMinX, workW);
        var slotMaxX = new int[5]; Array.Fill(slotMaxX, -1);
        var slotMinY = new int[5]; Array.Fill(slotMinY, workH);
        var slotMaxY = new int[5]; Array.Fill(slotMaxY, -1);

        for (int y = margin; y < workH - margin; y++)
        {
            int row = y * workW;
            for (int x = margin; x < workW - margin; x++)
            {
                byte sl = lineLabels[row + x];
                if (sl is >= 1 and <= 4)
                {
                    slotCounts[sl]++;
                    if (x < slotMinX[sl]) slotMinX[sl] = x;
                    if (x > slotMaxX[sl]) slotMaxX[sl] = x;
                    if (y < slotMinY[sl]) slotMinY[sl] = y;
                    if (y > slotMaxY[sl]) slotMaxY[sl] = y;
                }
            }
        }

        var selfPlayer = players.FirstOrDefault(p => p.Id == selfId) ?? players.FirstOrDefault();

        for (int slot = 1; slot <= 4; slot++)
        {
            if (slotCounts[slot] < 45) continue;
            byte sl = (byte)slot;

            int yStart = Math.Max(margin, slotMinY[slot]);
            int yEnd = Math.Min(workH - margin - 1, slotMaxY[slot]);
            int xStart = Math.Max(margin, slotMinX[slot]);
            int xEnd = Math.Min(workW - margin - 1, slotMaxX[slot]);

            var rawNodes = new List<RingCandidate>();
            int innerR = Math.Max(2, (int)Math.Floor(rRing * 0.58));
            double innerR2 = (rRing * 0.58) * (rRing * 0.58);

            for (int y = yStart; y <= yEnd; y++)
            {
                for (int x = xStart; x <= xEnd; x++)
                {
                    // Fast O(1) 4-cardinal ring prefilter
                    int cardHits = 0;
                    if (HasMaskNear(lineLabels, workW, workH, x - rCard, y, sl, 1)) cardHits++;
                    if (HasMaskNear(lineLabels, workW, workH, x + rCard, y, sl, 1)) cardHits++;
                    if (HasMaskNear(lineLabels, workW, workH, x, y - rCard, sl, 1)) cardHits++;
                    if (HasMaskNear(lineLabels, workW, workH, x, y + rCard, sl, 1)) cardHits++;
                    if (cardHits < 3) continue;

                    // Full 16-angle ring perimeter test
                    int ringHits = 0;
                    for (int a = 0; a < AngleSamples; a++)
                    {
                        int rx = (int)Math.Round(x + cosA[a]);
                        int ry = (int)Math.Round(y + sinA[a]);
                        if (HasMaskNear(lineLabels, workW, workH, rx, ry, sl, 1)) ringHits++;
                    }
                    if (ringHits < 12) continue;

                    // Interior check: PUBG waypoint rings have a dark hollow circular center (unlike solid player dots)
                    int innerTotal = 0, innerStrictColor = 0, innerDark = 0;
                    for (int dy = -innerR; dy <= innerR; dy++)
                    {
                        for (int dx = -innerR; dx <= innerR; dx++)
                        {
                            if (dx * dx + dy * dy > innerR2) continue;
                            int idx = (y + dy) * workW + (x + dx);
                            innerTotal++;
                            if (strictLabels[idx] == sl) innerStrictColor++;
                            int o = idx * 4;
                            double v = Math.Max(workRgba[o], Math.Max(workRgba[o + 1], workRgba[o + 2])) / 255.0;
                            if (v < 0.45) innerDark++;
                        }
                    }
                    if (innerTotal == 0) continue;
                    double innerColorRatio = (double)innerStrictColor / innerTotal;
                    double innerDarkRatio = (double)innerDark / innerTotal;
                    if (innerColorRatio > 0.42 || innerDarkRatio < 0.35) continue;

                    double score = ringHits / (double)AngleSamples + (1.0 - innerColorRatio) * 0.45 + innerDarkRatio * 0.35;
                    rawNodes.Add(new RingCandidate(slot, x, y, score));
                }
            }

            if (rawNodes.Count < 2) continue;

            // Non-maximum suppression (keep best center per ring)
            rawNodes.Sort((a, b) => b.Score.CompareTo(a.Score));
            var nodes = new List<RingCandidate>();
            double nmsRad = Math.Max(8.0, rRing * 2.3);
            foreach (var cand in rawNodes)
            {
                if (nodes.Any(n => MathCompat.hypot(n.Cx - cand.Cx, n.Cy - cand.Cy) < nmsRad)) continue;
                // Sub-pixel refine centroid over the ring pixels within [0.65*R, 1.35*R]
                double sx = 0, sy = 0; int sc = 0;
                int boxR = (int)Math.Ceiling(rRing * 1.35);
                for (int dy = -boxR; dy <= boxR; dy++)
                {
                    int yy = (int)cand.Cy + dy;
                    if (yy < 0 || yy >= workH) continue;
                    for (int dx = -boxR; dx <= boxR; dx++)
                    {
                        int xx = (int)cand.Cx + dx;
                        if (xx < 0 || xx >= workW) continue;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < rRing * 0.65 || d > rRing * 1.35) continue;
                        if (lineLabels[yy * workW + xx] == sl) { sx += xx; sy += yy; sc++; }
                    }
                }
                double rcx = sc >= 8 ? sx / sc : cand.Cx;
                double rcy = sc >= 8 ? sy / sc : cand.Cy;
                nodes.Add(cand with { Cx = rcx, Cy = rcy });
                if (nodes.Count >= 16) break;
            }

            if (nodes.Count < 2) continue;

            // Verify straight thin same-color connecting line between pairs of rings
            var rawPairs = new List<(int I, int J, double Len, double Cov)>();
            double minSegPx = Math.Max(14.0, rRing * 3.4);
            double perpCheckDist = Math.Max(3.2, rRing * 0.85);

            for (int i = 0; i < nodes.Count; i++)
            {
                for (int j = i + 1; j < nodes.Count; j++)
                {
                    double dx = nodes[j].Cx - nodes[i].Cx;
                    double dy = nodes[j].Cy - nodes[i].Cy;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < minSegPx) continue;

                    double ux = dx / len, uy = dy / len;
                    double px = -uy, py = ux; // perpendicular unit vector
                    double tStart = rRing + 1.8;
                    double tEnd = len - rRing - 1.8;
                    if (tEnd <= tStart + 3.0) continue;

                    int totalSteps = 0, onLineHits = 0, offLineClean = 0, offLineTotal = 0;
                    for (double t = tStart; t <= tEnd; t += 1.0)
                    {
                        double mx = nodes[i].Cx + ux * t;
                        double my = nodes[i].Cy + uy * t;
                        int imx = (int)Math.Round(mx);
                        int imy = (int)Math.Round(my);
                        totalSteps++;
                        if (HasMaskNear(lineLabels, workW, workH, imx, imy, sl, 1))
                            onLineHits++;

                        // Verify line is thin (not a wide yellow blob/HUD banner)
                        int ox1 = (int)Math.Round(mx + px * perpCheckDist);
                        int oy1 = (int)Math.Round(my + py * perpCheckDist);
                        int ox2 = (int)Math.Round(mx - px * perpCheckDist);
                        int oy2 = (int)Math.Round(my - py * perpCheckDist);
                        if (ox1 >= 0 && ox1 < workW && oy1 >= 0 && oy1 < workH)
                        {
                            offLineTotal++;
                            if (lineLabels[oy1 * workW + ox1] != sl) offLineClean++;
                        }
                        if (ox2 >= 0 && ox2 < workW && oy2 >= 0 && oy2 < workH)
                        {
                            offLineTotal++;
                            if (lineLabels[oy2 * workW + ox2] != sl) offLineClean++;
                        }
                    }

                    if (totalSteps < 5) continue;
                    double cov = (double)onLineHits / totalSteps;
                    double thinRatio = offLineTotal > 0 ? (double)offLineClean / offLineTotal : 1.0;
                    if (cov >= 0.65 && thinRatio >= 0.72)
                    {
                        rawPairs.Add((i, j, len, cov));
                    }
                }
            }

            // Drop long collinear chords A-C when an intermediate node B sits on A-C
            var keptPairs = new List<(int I, int J, double Len, double Cov)>();
            foreach (var seg in rawPairs)
            {
                var a = nodes[seg.I];
                var b = nodes[seg.J];
                double dx = b.Cx - a.Cx, dy = b.Cy - a.Cy;
                double len2 = dx * dx + dy * dy;
                bool hasMid = false;
                for (int k = 0; k < nodes.Count; k++)
                {
                    if (k == seg.I || k == seg.J) continue;
                    var c = nodes[k];
                    double t = ((c.Cx - a.Cx) * dx + (c.Cy - a.Cy) * dy) / len2;
                    if (t <= 0.05 || t >= 0.95) continue;
                    double projX = a.Cx + t * dx, projY = a.Cy + t * dy;
                    if (MathCompat.hypot(c.Cx - projX, c.Cy - projY) <= rRing * 1.8)
                    {
                        hasMid = true;
                        break;
                    }
                }
                if (!hasMid) keptPairs.Add(seg);
            }

            foreach (var seg in keptPairs)
            {
                var nA = nodes[seg.I];
                var nB = nodes[seg.J];
                verifiedNodes.Add((nA.Cx, nA.Cy));
                verifiedNodes.Add((nB.Cx, nB.Cy));

                double ax = viewport.X0 + (scanRoi.X + nA.Cx * srcXPerWorkPx - roi.X) * metersPerSrcPxX;
                double ay = viewport.Y0 + (scanRoi.Y + nA.Cy * srcYPerWorkPx - roi.Y) * metersPerSrcPxY;
                double bx = viewport.X0 + (scanRoi.X + nB.Cx * srcXPerWorkPx - roi.X) * metersPerSrcPxX;
                double by = viewport.Y0 + (scanRoi.Y + nB.Cy * srcYPerWorkPx - roi.Y) * metersPerSrcPxY;

                if (refMap is not null)
                {
                    ax = Math.Clamp(ax, 0, extent);
                    ay = Math.Clamp(ay, 0, extent);
                    bx = Math.Clamp(bx, 0, extent);
                    by = Math.Clamp(by, 0, extent);
                }

                // Orient Start -> End from the endpoint closer to self (when self is known) for accurate uphill/downhill mortar sign
                if (selfPlayer is not null)
                {
                    double dA = MathCompat.hypot(ax - selfPlayer.X, ay - selfPlayer.Y);
                    double dB = MathCompat.hypot(bx - selfPlayer.X, by - selfPlayer.Y);
                    if (dB < dA)
                    {
                        (ax, bx) = (bx, ax);
                        (ay, by) = (by, ay);
                    }
                }

                var (meters, bearing) = Ballistics.Measure(ax, ay, bx, by);
                if (meters < 5) continue;
                double conf = Math.Clamp(0.65 + seg.Cov * 0.34, 0.65, 0.99);
                lines.Add(new DetectedLine(
                    slot, Math.Round(ax), Math.Round(ay), Math.Round(bx), Math.Round(by),
                    meters, bearing, Math.Round(conf, 2)));
            }
        }

        return (lines, verifiedNodes);
    }

    // Full-frame entity detection supporting both widescreen zoomed BigMap and square N-Minimap.
    public static (int SelfId, List<DetectedPlayer> Players, List<DetectedMarker> Markers, List<DetectedLine> Lines) DetectEntities(
        byte[] rgba, int width, int height, ReferencePyramid? refMap, ViewportRect viewport,
        string paletteMode = "default", int preferredSelfId = 1, bool anchorSelfAtCenter = false,
        bool fullScreenBigMap = false, NormalizedRect? excludeRect = null, bool detectLines = true)
    {
        var roi = viewport.Roi;
        double metersPerSrcPxX = viewport.SpanX / roi.W;
        double metersPerSrcPxY = viewport.SpanY / roi.H;

        PixelRect scanRoi;
        int workW, workH;
        if (fullScreenBigMap && !anchorSelfAtCenter)
        {
            // Scan the entire widescreen BigMap (clamped to <=1280px wide) and mask PUBG HUD edges
            scanRoi = new PixelRect(0, 0, width, height, "fullscreen");
            double sc = Math.Min(1.0, 1280.0 / Math.Max(width, height));
            workW = Math.Max(256, (int)Math.Round(width * sc));
            workH = Math.Max(144, (int)Math.Round(height * sc));
        }
        else
        {
            scanRoi = roi;
            int targetSize = Math.Clamp(Math.Max(roi.W, roi.H), 256, 640);
            workW = targetSize;
            workH = targetSize;
        }

        var workRgba = (scanRoi.X == 0 && scanRoi.Y == 0 && scanRoi.W == width && scanRoi.H == height && workW == width && workH == height)
            ? rgba
            : ResampleRgba(rgba, width, height, workW, workH, scanRoi);

        double srcXPerWorkPx = (double)scanRoi.W / workW;
        double srcYPerWorkPx = (double)scanRoi.H / workH;
        int extent = refMap?.ExtentMeters ?? (int)Math.Round(viewport.SpanX);
        double invExtent = refMap is not null ? 1.0 / extent : 0;

        var slots = SquadPalettes.GetSlots(paletteMode);
        var labels = new byte[workW * workH];
        var lineLabels = detectLines ? new byte[workW * workH] : null;

        for (int y = 0; y < workH; y++)
        {
            double srcY = scanRoi.Y + (y + 0.5) * srcYPerWorkPx;
            double normY = srcY / height;
            double mapY = viewport.Y0 + (srcY - roi.Y) * metersPerSrcPxY;
            double v = mapY * invExtent;
            int row = y * workW;

            for (int x = 0; x < workW; x++)
            {
                double srcX = scanRoi.X + (x + 0.5) * srcXPerWorkPx;
                double normX = srcX / width;
                if (fullScreenBigMap && IsBigMapHudClutter(normX, normY)) continue;
                if (excludeRect is { IsValid: true } ex &&
                    normX >= ex.X && normX <= ex.X + ex.W &&
                    normY >= ex.Y && normY <= ex.Y + ex.H)
                {
                    continue;
                }

                double mapX = viewport.X0 + (srcX - roi.X) * metersPerSrcPxX;
                if (refMap is not null && (mapX < 0 || mapX > extent || mapY < 0 || mapY > extent)) continue;

                int o = (row + x) * 4;
                byte r = workRgba[o], g = workRgba[o + 1], b = workRgba[o + 2];
                int slot = ClassifyTeamColor(r, g, b, slots);
                int lineSlot = slot > 0 ? slot : (detectLines ? ClassifyTeamColorRelaxed(r, g, b, slots) : 0);
                if (slot == 0 && lineSlot == 0) continue;

                if (refMap is not null)
                {
                    var (br, bg, bb) = SampleRefRgbHi(refMap, mapX * invExtent, v);
                    double bgDiff = Math.Max(Math.Abs(r - br), Math.Max(Math.Abs(g - bg), Math.Abs(b - bb)));
                    // High-saturation pure squad colors (S>=0.72, V>=0.65) never occur on map roofs/terrain:
                    // use a gentler bgDiff so yellow pins on yellow/cream house roofs stay 100% intact!
                    var (_, ps, pv) = RgbToHsv(r, g, b);
                    double minBgDiff = (ps >= 0.72 && pv >= 0.65) ? 18 : 38;
                    if (slot > 0 && bgDiff >= minBgDiff) labels[row + x] = (byte)slot;
                    if (lineLabels is not null && lineSlot > 0 && bgDiff >= Math.Min(26, minBgDiff)) lineLabels[row + x] = (byte)lineSlot;
                }
                else
                {
                    if (slot > 0) labels[row + x] = (byte)slot;
                    if (lineLabels is not null && lineSlot > 0) lineLabels[row + x] = (byte)lineSlot;
                }
            }
        }

        // Scale icon size limits relative to screen height (~720p work height = 1.0)
        double scaleRef = (fullScreenBigMap ? workH / 720.0 : workH / 640.0);
        int minArea = Math.Max(10, (int)Math.Round(18 * scaleRef * scaleRef));
        int maxSpan = Math.Max(26, (int)Math.Round((anchorSelfAtCenter ? 54 : 42) * scaleRef));
        int maxGap = Math.Max(2, (int)Math.Round(4 * scaleRef));

        var players = new List<DetectedPlayer>();
        var markers = new List<DetectedMarker>();
        int? detectedSelf = null;

        double centerWorldX = viewport.X0 + viewport.SpanX * 0.5;
        double centerWorldY = viewport.Y0 + viewport.SpanY * 0.5;

        // Detect PUBG in-game waypoint lines first so verified ring nodes never leak into normal pins
        var detectedLines = new List<DetectedLine>();
        var verifiedLineNodes = new List<(double X, double Y)>();
        if (detectLines && lineLabels is not null)
        {
            (detectedLines, verifiedLineNodes) = DetectWaypointLines(
                workRgba, labels, lineLabels, workW, workH, scanRoi, roi, viewport, refMap, scaleRef, players, preferredSelfId);
        }

        double nodeExcludeRad = Math.Max(9.0, 9.0 * scaleRef);

        for (int slot = 1; slot <= 4; slot++)
        {
            // Keep small fragments (>=6px) prior to merging so split hollow-pin top caps re-attach cleanly before minArea filtering!
            int rawMinArea = Math.Max(4, minArea / 3);
            var raw = ExtractComponentsRect(labels, workW, workH, slot, rawMinArea, maxSpan);
            var merged = MergeComponents(raw, maxGap, maxSpan)
                .Where(c => c.Area >= minArea)
                .ToList();
            var shapes = merged
                .Where(c => !verifiedLineNodes.Any(n => MathCompat.hypot(c.Cx - n.X, c.Cy - n.Y) <= nodeExcludeRad))
                .Select(c => ClassifyShape(c, workRgba, labels, workW, workH, scaleRef))
                .Where(s => s is not null)
                .Select(s => s!)
                .ToList();
            if (shapes.Count == 0) continue;

            var playerCands = shapes
                .Where(s => s.Kind == EntityKind.Player && s.PlayerScore >= 0.58)
                .OrderByDescending(s => s.PlayerScore - s.PinScore)
                .ToList();

            ClassifiedShape? chosenPlayer = null;
            if (playerCands.Count > 0)
            {
                chosenPlayer = playerCands[0];
                if (chosenPlayer.IsSelfHint && detectedSelf is null) detectedSelf = slot;
                double srcAx = scanRoi.X + chosenPlayer.AnchorX * srcXPerWorkPx;
                double srcAy = scanRoi.Y + chosenPlayer.AnchorY * srcYPerWorkPx;
                double wx = viewport.X0 + (srcAx - roi.X) * metersPerSrcPxX;
                double wy = viewport.Y0 + (srcAy - roi.Y) * metersPerSrcPxY;
                if (refMap is not null)
                {
                    wx = Math.Clamp(wx, 0, extent);
                    wy = Math.Clamp(wy, 0, extent);
                }
                bool isCenterSelf = anchorSelfAtCenter && slot == preferredSelfId && MathCompat.hypot(wx - centerWorldX, wy - centerWorldY) < viewport.SpanX * 0.10;
                if (!isCenterSelf)
                {
                    players.Add(new DetectedPlayer(slot, Math.Round(wx), Math.Round(wy), Math.Round(chosenPlayer.Confidence, 2), chosenPlayer.IsSelfHint));
                }
            }

            foreach (var s in shapes)
            {
                if (ReferenceEquals(s, chosenPlayer)) continue;
                // Strict morphology gate: only genuine tapered teardrop pins may become map markers
                // (prevents non-pin map blobs / roofs / UI fragments from spawning phantom teammate markers!)
                if (s.Kind != EntityKind.Marker || s.PinScore < 0.48) continue;
                double srcAx = scanRoi.X + s.AnchorX * srcXPerWorkPx;
                double srcAy = scanRoi.Y + s.AnchorY * srcYPerWorkPx;
                double mx = viewport.X0 + (srcAx - roi.X) * metersPerSrcPxX;
                double my = viewport.Y0 + (srcAy - roi.Y) * metersPerSrcPxY;
                if (refMap is not null)
                {
                    mx = Math.Clamp(mx, 0, extent);
                    my = Math.Clamp(my, 0, extent);
                }
                int? owner = s.Confidence >= 0.62 ? slot : null;
                markers.Add(new DetectedMarker(owner, Math.Round(mx), Math.Round(my), Math.Round(s.Confidence, 2)));
            }
        }

        int selfId = anchorSelfAtCenter
            ? preferredSelfId
            : detectedSelf ?? (players.Any(p => p.Id == preferredSelfId) ? preferredSelfId : players.FirstOrDefault()?.Id ?? preferredSelfId);

        if (anchorSelfAtCenter)
        {
            players.RemoveAll(p => p.Id == selfId);
            players.Add(new DetectedPlayer(selfId, Math.Round(centerWorldX), Math.Round(centerWorldY), 0.99, true));
        }

        // Re-orient detected lines relative to self now that players are finalized
        var selfFinal = players.FirstOrDefault(p => p.Id == selfId);
        if (selfFinal is not null && detectedLines.Count > 0)
        {
            for (int i = 0; i < detectedLines.Count; i++)
            {
                var ln = detectedLines[i];
                double dStart = MathCompat.hypot(ln.StartX - selfFinal.X, ln.StartY - selfFinal.Y);
                double dEnd = MathCompat.hypot(ln.EndX - selfFinal.X, ln.EndY - selfFinal.Y);
                if (dEnd < dStart)
                {
                    var (m, brg) = Ballistics.Measure(ln.EndX, ln.EndY, ln.StartX, ln.StartY);
                    detectedLines[i] = ln with { StartX = ln.EndX, StartY = ln.EndY, EndX = ln.StartX, EndY = ln.StartY, FlatMeters = m, Bearing = brg };
                }
            }
        }

        players.Sort((a, b) => a.Id.CompareTo(b.Id));
        return (selfId, players, markers, detectedLines);
    }

    // --- Unified Entry Point (Big Map M + N-Expanded Minimap) ---

    public FrameRecognitionResult AnalyzeFrame(
        byte[] rgba, int width, int height, MapAssets assets, HudConfig config,
        bool isManualTrigger = false, bool forceRedetectMap = false)
    {
        var sw = Stopwatch.StartNew();
        string targetMapId = config.MapId;
        bool wantLines = config.EnableWaypointLine;

        if (forceRedetectMap)
        {
            ResetTracking();
        }

        if ((config.AutoDetectMap || forceRedetectMap) &&
            (forceRedetectMap || config.TargetMode != RecognitionTargetMode.ExpandedMinimapOnly))
        {
            var thumbs = assets.GetAllThumbnails128();
            var bestMap = IdentifyBestMap(rgba, width, height, thumbs, config.CustomBigMapRoi);
            if (bestMap is not null &&
                (bestMap.Value.Score >= 0.42 ||
                 (bestMap.Value.Score >= 0.34 && bestMap.Value.Margin >= 0.08)))
            {
                targetMapId = bestMap.Value.MapId;
            }
        }

        if (_lastMapId != targetMapId)
        {
            ResetTracking();
            _lastMapId = targetMapId;
        }

        var refMap = assets.GetPyramid(targetMapId);

        // 1. Try Big Map (M) on active/detected map
        if (forceRedetectMap || config.TargetMode is RecognitionTargetMode.Auto or RecognitionTargetMode.BigMapOnly)
        {
            var bigVp = RegisterBigMap(rgba, width, height, refMap, config.CustomBigMapRoi);
            if (bigVp.Reliable)
            {
                return BuildBigMapResult(rgba, width, height, refMap, bigVp, config, wantLines, sw);
            }
            _prevBigMapViewport = null;

            // Force Map Re-detect (Ctrl+F8): if current map failed (e.g. player switched maps AND is already zoomed in!),
            // probe all other official maps one-by-one (strictly 1 map in memory at a time!) until we lock reliably!
            if (forceRedetectMap)
            {
                foreach (var spec in MapCatalog.All)
                {
                    if (string.Equals(spec.Id, targetMapId, StringComparison.OrdinalIgnoreCase)) continue;
                    var candMap = assets.GetPyramid(spec.Id);
                    var candVp = RegisterBigMap(rgba, width, height, candMap, config.CustomBigMapRoi);
                    if (candVp.Reliable)
                    {
                        _lastMapId = candMap.MapId;
                        return BuildBigMapResult(rgba, width, height, candMap, candVp, config, wantLines, sw);
                    }
                }
                // Restore original active map if no BigMap was visible on screen
                refMap = assets.GetPyramid(targetMapId);
            }
        }

        // 2. Try N-Expanded Minimap
        if (config.TargetMode is RecognitionTargetMode.Auto or RecognitionTargetMode.ExpandedMinimapOnly)
        {
            var miniVp = RegisterExpandedMinimap(rgba, width, height, refMap, config.CustomMinimapRoi);
            if (miniVp.Reliable)
            {
                _prevMinimapViewport = miniVp;
                var (selfId, players, markers, lines) = DetectEntities(
                    rgba, width, height, refMap, miniVp, config.Palette, config.SelfSlot,
                    anchorSelfAtCenter: true, fullScreenBigMap: false,
                    excludeRect: config.OverlayExcludeRect, detectLines: wantLines);
                var selfP = players.FirstOrDefault(p => p.Id == selfId);
                if (selfP is not null) _lastSelfWorldPos = (selfP.X, selfP.Y);

                sw.Stop();
                return new FrameRecognitionResult(
                    CaptureState.MapVisible, RecognitionSourceKind.ExpandedMinimap, refMap.MapId, miniVp,
                    selfId, true, players, markers, Math.Round(miniVp.Score, 3), sw.ElapsedMilliseconds, miniVp.Path, lines);
            }
            _prevMinimapViewport = null;

            if (isManualTrigger && config.AllowMinimapScaleFallback && config.TargetMode == RecognitionTargetMode.ExpandedMinimapOnly)
            {
                var fallbackRoi = DetectExpandedMinimapBounds(rgba, width, height, config.CustomMinimapRoi)[0];
                double span = Math.Clamp(config.MinimapFallbackMeters, 200, 2000);
                var relVp = new ViewportRect(0, 0, span, span, 1, 0, true, fallbackRoi, "n-scale-fallback");
                var (selfId, players, markers, lines) = DetectEntities(
                    rgba, width, height, refMap: null, relVp, config.Palette, config.SelfSlot,
                    anchorSelfAtCenter: true, fullScreenBigMap: false, detectLines: wantLines);
                sw.Stop();
                return new FrameRecognitionResult(
                    CaptureState.MapVisible, RecognitionSourceKind.ExpandedMinimapFallback, refMap.MapId, relVp,
                    selfId, false, players, markers, 0, sw.ElapsedMilliseconds, "n-scale-fallback", lines);
            }
        }

        sw.Stop();
        return new FrameRecognitionResult(
            CaptureState.MapHidden, RecognitionSourceKind.None, refMap.MapId, null,
            config.SelfSlot, true, [], [], 0, sw.ElapsedMilliseconds, "hidden", []);
    }

    private FrameRecognitionResult BuildBigMapResult(
        byte[] rgba, int width, int height, ReferencePyramid refMap, ViewportRect bigVp,
        HudConfig config, bool wantLines, Stopwatch sw)
    {
        _prevBigMapViewport = bigVp;
        bool isWidescreen = (double)width / Math.Max(1, height) > 1.12;
        var (selfId, players, markers, lines) = DetectEntities(
            rgba, width, height, refMap, bigVp, config.Palette, config.SelfSlot,
            anchorSelfAtCenter: false, fullScreenBigMap: isWidescreen && bigVp.Zoom > 1.12,
            excludeRect: config.OverlayExcludeRect, detectLines: wantLines);
        var selfP = players.FirstOrDefault(p => p.Id == selfId);
        if (selfP is not null) _lastSelfWorldPos = (selfP.X, selfP.Y);

        sw.Stop();
        return new FrameRecognitionResult(
            CaptureState.MapVisible, RecognitionSourceKind.BigMap, refMap.MapId, bigVp,
            selfId, true, players, markers, Math.Round(bigVp.Score, 3), sw.ElapsedMilliseconds, bigVp.Path, lines);
    }

    // --- Fast Viewport Calibration & Measurement for Manual Line-Drawing Ruler Mode ---

    public RulerViewportContext? LocateViewportForRuler(
        byte[] rgba, int width, int height, MapAssets assets, HudConfig config)
    {
        var sw = Stopwatch.StartNew();
        string targetMapId = config.MapId;

        if (config.AutoDetectMap && config.TargetMode != RecognitionTargetMode.ExpandedMinimapOnly)
        {
            var thumbs = assets.GetAllThumbnails128();
            var bestMap = IdentifyBestMap(rgba, width, height, thumbs, config.CustomBigMapRoi);
            if (bestMap is not null &&
                (bestMap.Value.Score >= 0.42 || (bestMap.Value.Score >= 0.34 && bestMap.Value.Margin >= 0.08)))
                targetMapId = bestMap.Value.MapId;
        }

        if (_lastMapId != targetMapId)
        {
            ResetTracking();
            _lastMapId = targetMapId;
        }

        var refMap = assets.GetPyramid(targetMapId);

        bool tryMiniFirst = config.TargetMode == RecognitionTargetMode.ExpandedMinimapOnly;
        for (int pass = 0; pass < 2; pass++)
        {
            bool doMini = tryMiniFirst ? pass == 0 : pass == 1;
            if (!doMini)
            {
                var bigVp = RegisterBigMap(rgba, width, height, refMap, config.CustomBigMapRoi);
                if (bigVp.Reliable)
                {
                    _prevBigMapViewport = bigVp;
                    sw.Stop();
                    return new RulerViewportContext(
                        refMap.MapId, RecognitionSourceKind.BigMap, bigVp,
                        width, height, HasWorldCoords: true, Math.Round(bigVp.Score, 3), sw.ElapsedMilliseconds, bigVp.Path);
                }
            }
            else
            {
                var miniVp = RegisterExpandedMinimap(rgba, width, height, refMap, config.CustomMinimapRoi);
                if (miniVp.Reliable)
                {
                    _prevMinimapViewport = miniVp;
                    sw.Stop();
                    return new RulerViewportContext(
                        refMap.MapId, RecognitionSourceKind.ExpandedMinimap, miniVp,
                        width, height, HasWorldCoords: true, Math.Round(miniVp.Score, 3), sw.ElapsedMilliseconds, miniVp.Path);
                }
            }
        }

        if (config.AllowMinimapScaleFallback && config.TargetMode == RecognitionTargetMode.ExpandedMinimapOnly)
        {
            var fallbackRoi = DetectExpandedMinimapBounds(rgba, width, height, config.CustomMinimapRoi)[0];
            double span = Math.Clamp(config.MinimapFallbackMeters, 200, 2000);
            var relVp = new ViewportRect(0, 0, span, span, 1, 0, true, fallbackRoi, "ruler-n-fallback");
            sw.Stop();
            return new RulerViewportContext(
                refMap.MapId, RecognitionSourceKind.ExpandedMinimapFallback, relVp,
                width, height, HasWorldCoords: false, 0, sw.ElapsedMilliseconds, relVp.Path);
        }

        return null;
    }

    public static RulerMeasurement MeasureRulerLine(
        RulerViewportContext ctx,
        double normX1,
        double normY1,
        double normX2,
        double normY2,
        ElevationGrid? elevGrid,
        long nowMs)
    {
        var vp = ctx.Viewport;
        var roi = vp.Roi;
        double metersPerPxX = vp.SpanX / Math.Max(1.0, roi.W);
        double metersPerPxY = vp.SpanY / Math.Max(1.0, roi.H);

        double ax = vp.X0 + (normX1 * ctx.FrameWidth - roi.X) * metersPerPxX;
        double ay = vp.Y0 + (normY1 * ctx.FrameHeight - roi.Y) * metersPerPxY;
        double bx = vp.X0 + (normX2 * ctx.FrameWidth - roi.X) * metersPerPxX;
        double by = vp.Y0 + (normY2 * ctx.FrameHeight - roi.Y) * metersPerPxY;

        var spec = MapCatalog.Resolve(ctx.MapId);
        if (ctx.HasWorldCoords)
        {
            ax = Math.Clamp(ax, 0, spec.ExtentMeters);
            ay = Math.Clamp(ay, 0, spec.ExtentMeters);
            bx = Math.Clamp(bx, 0, spec.ExtentMeters);
            by = Math.Clamp(by, 0, spec.ExtentMeters);
        }

        var (meters, bearing) = Ballistics.Measure(ax, ay, bx, by);
        MortarSolution? mortar = null;
        if (ctx.HasWorldCoords && elevGrid is not null)
        {
            double? elevA = elevGrid.Sample(spec.ExtentMeters, ax, ay);
            double? elevB = elevGrid.Sample(spec.ExtentMeters, bx, by);
            mortar = Ballistics.MortarRange(meters, elevA, elevB);
        }

        return new RulerMeasurement(
            ctx.MapId, ctx.SourceKind,
            Math.Round(ax, 1), Math.Round(ay, 1),
            Math.Round(bx, 1), Math.Round(by, 1),
            meters, bearing, mortar, ctx.HasWorldCoords, nowMs);
    }
}

internal static class MathCompat
{
    public static double hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
}
