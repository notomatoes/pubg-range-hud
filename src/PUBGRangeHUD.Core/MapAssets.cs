using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text;

namespace PUBGRangeHUD.Core;

public sealed class MapAssets
{
    private readonly string _assetsRoot;
    private readonly object _activeLock = new();
    private ReferencePyramid? _activePyramid;
    private string? _activeElevMapId;
    private ElevationGrid? _activeElevation;
    private Dictionary<string, float[]>? _thumbs128;

    public MapAssets(string? assetsRoot = null)
    {
        _assetsRoot = ResolveAssetsRoot(assetsRoot);
    }

    public string AssetsRoot => _assetsRoot;

    private static string ResolveAssetsRoot(string? explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot) && Directory.Exists(explicitRoot))
            return explicitRoot;

        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "assets"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "assets")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "assets")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "assets")),
            Path.Combine(Environment.CurrentDirectory, "assets"),
            Path.Combine(Environment.CurrentDirectory, "range-hud", "assets"),
        ];
        foreach (string c in candidates)
        {
            if (File.Exists(Path.Combine(c, "baked", "thumbs.bin")) ||
                File.Exists(Path.Combine(c, "maps", "erangel.png")))
                return c;
        }
        return Path.Combine(baseDir, "assets");
    }

    // Strict single-map on-demand loader: at most ONE map's 4096px feature pack lives in memory at any time.
    public ReferencePyramid GetPyramid(string mapId)
    {
        var spec = MapCatalog.Resolve(mapId);
        lock (_activeLock)
        {
            if (_activePyramid is not null &&
                string.Equals(_activePyramid.MapId, spec.Id, StringComparison.OrdinalIgnoreCase))
            {
                return _activePyramid;
            }
            // Drop previous map reference before loading the new one so peak RAM stays minimal
            _activePyramid = null;
            _activePyramid = LoadPyramid(spec);
            return _activePyramid;
        }
    }

    // Ultra-fast 1ms load of all 10 maps' 128x128 normalized feature vectors (~640 KB total).
    public IReadOnlyDictionary<string, float[]> GetAllThumbnails128()
    {
        lock (_activeLock)
        {
            if (_thumbs128 is not null) return _thumbs128;
            var dict = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            string thumbsPath = Path.Combine(_assetsRoot, "baked", "thumbs.bin");
            if (File.Exists(thumbsPath))
            {
                using var fs = File.OpenRead(thumbsPath);
                using var br = new BinaryReader(fs, Encoding.UTF8);
                string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
                if (magic == "TMB1")
                {
                    int count = br.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        int idLen = br.ReadInt32();
                        string id = Encoding.UTF8.GetString(br.ReadBytes(idLen));
                        byte[] raw = br.ReadBytes(128 * 128 * 4);
                        var vec = new float[128 * 128];
                        Buffer.BlockCopy(raw, 0, vec, 0, raw.Length);
                        dict[id] = vec;
                    }
                    _thumbs128 = dict;
                    return _thumbs128;
                }
            }

            // Fallback to PNGs if baked thumbs.bin is missing
            foreach (var spec in MapCatalog.All)
            {
                string pngPath = Path.Combine(_assetsRoot, "maps", spec.AssetKey + ".png");
                if (!File.Exists(pngPath)) continue;
                var (rgba, w, h) = LoadImageAsRgba(pngPath);
                dict[spec.Id] = RecognitionEngine.BuildThumbnail128(rgba, w, h);
            }
            _thumbs128 = dict;
            return _thumbs128;
        }
    }

    // Strict single-map on-demand elevation loader.
    public ElevationGrid? GetElevation(string mapId)
    {
        var spec = MapCatalog.Resolve(mapId);
        if (!spec.HasTopo) return null;
        lock (_activeLock)
        {
            if (string.Equals(_activeElevMapId, spec.Id, StringComparison.OrdinalIgnoreCase))
                return _activeElevation;

            _activeElevation = null;
            _activeElevMapId = spec.Id;
            string elevPath = Path.Combine(_assetsRoot, "topo", spec.AssetKey + ".elev.gz");
            if (File.Exists(elevPath))
                _activeElevation = ElevationGrid.LoadFromGzip(elevPath);
            return _activeElevation;
        }
    }

    private ReferencePyramid LoadPyramid(MapSpec spec)
    {
        string bakedPath = Path.Combine(_assetsRoot, "baked", spec.AssetKey + ".mbk.gz");
        if (File.Exists(bakedPath))
            return LoadBakedPyramid(bakedPath, spec.Id);

        string pngPath = Path.Combine(_assetsRoot, "maps", spec.AssetKey + ".png");
        if (!File.Exists(pngPath))
            throw new FileNotFoundException($"Map asset not found: {bakedPath} / {pngPath}");

        var (rgba, w, h) = LoadImageAsRgba(pngPath);
        return RecognitionEngine.BuildReferencePyramid(rgba, w, h, spec.Id, spec.ExtentMeters);
    }

    private static ReferencePyramid LoadBakedPyramid(string path, string mapId)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var br = new BinaryReader(gz, Encoding.ASCII);

        string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        if (magic != "MBK1")
            throw new InvalidDataException($"Invalid baked map header: {path}");

        int extent = br.ReadInt32();
        int hiFeatSize = br.ReadInt32();
        int hiRgbSize = br.ReadInt32();

        byte[] vec128Raw = ReadExact(br, 128 * 128 * 4);
        var vec128 = new float[128 * 128];
        Buffer.BlockCopy(vec128Raw, 0, vec128, 0, vec128Raw.Length);

        byte[] feat256Bytes = ReadExact(br, 256 * 256);
        byte[] feat512Bytes = ReadExact(br, 512 * 512);
        byte[] featHi = ReadExact(br, hiFeatSize * hiFeatSize);

        byte[] rgbRaw = ReadExact(br, hiRgbSize * hiRgbSize * 2);
        var rgb565Hi = new ushort[hiRgbSize * hiRgbSize];
        Buffer.BlockCopy(rgbRaw, 0, rgb565Hi, 0, rgbRaw.Length);

        return RecognitionEngine.BuildPyramidFromBaked(
            mapId, extent, vec128, feat256Bytes, feat512Bytes, featHi, hiFeatSize, rgb565Hi, hiRgbSize);
    }

    private static byte[] ReadExact(BinaryReader br, int count)
    {
        var buf = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = br.Read(buf, offset, count - offset);
            if (read <= 0) throw new EndOfStreamException("Unexpected EOF in baked map file.");
            offset += read;
        }
        return buf;
    }

    public static (byte[] Rgba, int Width, int Height) LoadImageAsRgba(string filePath)
    {
        using var bmp = new Bitmap(filePath);
        return BitmapToRgba(bmp);
    }

    public static unsafe (byte[] Rgba, int Width, int Height) BitmapToRgba(Bitmap src)
    {
        int w = src.Width;
        int h = src.Height;
        using var converted = src.PixelFormat == PixelFormat.Format32bppArgb
            ? null
            : src.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppArgb);
        var bmp = converted ?? src;

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rgba = new byte[w * h * 4];
            byte* basePtr = (byte*)data.Scan0;
            int stride = data.Stride;
            for (int y = 0; y < h; y++)
            {
                byte* row = basePtr + y * stride;
                int dstOff = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int s = x * 4;
                    int d = dstOff + s;
                    rgba[d] = row[s + 2];     // R
                    rgba[d + 1] = row[s + 1]; // G
                    rgba[d + 2] = row[s];     // B
                    rgba[d + 3] = 255;
                }
            }
            return (rgba, w, h);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
