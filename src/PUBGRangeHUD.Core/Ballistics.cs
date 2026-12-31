using System.IO.Compression;
using System.Text;

namespace PUBGRangeHUD.Core;

public sealed class ElevationGrid
{
    public int Size { get; }
    private readonly short[] _z;

    public ElevationGrid(int size, short[] z)
    {
        Size = size;
        _z = z;
    }

    public static ElevationGrid LoadFromGzip(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        var buf = ms.ToArray();
        if (buf.Length < 8 || Encoding.ASCII.GetString(buf, 0, 4) != "ELV1")
            throw new InvalidDataException($"Invalid elevation file header: {path}");

        int n = BitConverter.ToInt32(buf, 4);
        int expected = 8 + n * n * 2;
        if (buf.Length < expected)
            throw new InvalidDataException($"Truncated elevation file: {path}");

        var z = new short[n * n];
        Buffer.BlockCopy(buf, 8, z, 0, n * n * 2);
        return new ElevationGrid(n, z);
    }

    // Bilinear elevation sample in meters (matches web/topo.js sampleElev)
    public double? Sample(double extentMeters, double xMeters, double yMeters)
    {
        if (extentMeters <= 0 || Size < 2) return null;
        if (!double.IsFinite(xMeters) || !double.IsFinite(yMeters)) return null;

        double u = Math.Clamp(xMeters / extentMeters, 0.0, 1.0) * (Size - 1);
        double v = Math.Clamp(yMeters / extentMeters, 0.0, 1.0) * (Size - 1);
        int x0 = Math.Min(Size - 2, (int)Math.Floor(u));
        int y0 = Math.Min(Size - 2, (int)Math.Floor(v));
        double fx = u - x0;
        double fy = v - y0;

        int row0 = y0 * Size;
        int row1 = (y0 + 1) * Size;
        double z00 = _z[row0 + x0] * 0.1;
        double z10 = _z[row0 + x0 + 1] * 0.1;
        double z01 = _z[row1 + x0] * 0.1;
        double z11 = _z[row1 + x0 + 1] * 0.1;

        double top = z00 * (1 - fx) + z10 * fx;
        double bot = z01 * (1 - fx) + z11 * fx;
        return top * (1 - fy) + bot * fy;
    }
}

public static class Ballistics
{
    public const int MortarMin = 121;
    public const int MortarMax = 700;

    public static (int Meters, int Bearing) Measure(double ax, double ay, double bx, double by)
    {
        double dx = bx - ax;
        double dy = by - ay;
        int meters = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy));
        int bearing = ((int)Math.Round(Math.Atan2(dx, -dy) * 180.0 / Math.PI) % 360 + 360) % 360;
        return (meters, bearing);
    }

    public static string FormatBearing(int meters, int bearing) =>
        meters <= 0 ? "—" : $"{((bearing % 360) + 360) % 360:D3}°";

    public static MortarSolution MortarRange(int distance, double? elevA, double? elevB)
    {
        if (elevA is null || elevB is null || !double.IsFinite(elevA.Value) || !double.IsFinite(elevB.Value))
        {
            string flatStatus = distance < MortarMin ? "low" : distance > MortarMax ? "high" : "ok";
            return new MortarSolution(null, distance, 0, true, false, flatStatus);
        }

        double dh = elevB.Value - elevA.Value;
        int dhRounded = (int)Math.Round(dh);
        if (distance <= 0)
            return new MortarSolution(dhRounded, 0, 0, true, true, "low");

        double disc = (double)MortarMax * MortarMax - (double)distance * distance - 2.0 * MortarMax * dh;
        if (disc < 0)
            return new MortarSolution(dhRounded, null, null, false, true, "unreachable");

        double tanTheta = (MortarMax + Math.Sqrt(disc)) / distance;
        int adjusted = (int)Math.Round(MortarMax * 2.0 * tanTheta / (1.0 + tanTheta * tanTheta));
        string status = adjusted < MortarMin ? "low" : adjusted > MortarMax ? "high" : "ok";
        return new MortarSolution(dhRounded, adjusted, adjusted - distance, true, true, status);
    }
}
