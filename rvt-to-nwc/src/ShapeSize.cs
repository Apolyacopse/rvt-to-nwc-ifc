using System.Globalization;
using RvtIO.Meshes;

namespace AvaTools.RvtToNwc;

/// <summary>
/// The upper and lower side of a floor, roof, ceiling or foundation slab, measured on its shape. The area stored in the file can be older than
/// the shape: Revit works it out again when it opens the model. A stored area that does not agree with the shape is left out, so that no
/// outdated quantity gets into the NWC.
/// </summary>
public sealed class ShapeSize
{
    private const double SquareFoot = 0.09290304;

    private readonly double up, down;
    private readonly bool slab;

    /// <summary>Side area in m² of a straight upright wall whose two sides are equal, otherwise null.</summary>
    public double? WallArea { get; }

    /// <summary>Its volume in m³.</summary>
    public double? WallVolume { get; }

    public ShapeSize(IEnumerable<TriangleMesh> meshes, int category, double thickness = 0)
    {
        slab = category is -2000032 or -2000035 or -2000038 or -2001300;    // floors, roofs, ceilings, foundations
        if (category == -2000011 && thickness > 0)
            (WallArea, WallVolume) = Wall(meshes, thickness);
        if (!slab)
            return;
        foreach (TriangleMesh mesh in meshes)
        {
            double[] p = mesh.Positions;
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                int a = 3 * mesh.Indices[i], b = 3 * mesh.Indices[i + 1], c = 3 * mesh.Indices[i + 2];
                double ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx, twice = Math.Sqrt(x * x + y * y + z * z);
                if (z > 0.01 * twice)
                    up += twice / 2 * SquareFoot;
                else if (z < -0.01 * twice)
                    down += twice / 2 * SquareFoot;
            }
        }
    }

    /// <summary>
    /// Every surface has to stand along or across the thickness, the two sides have to be equal, and their distance has to be the thickness of
    /// the type (feet). Then side times thickness is the volume, whatever openings and joins the wall has.
    /// </summary>
    private static (double? Area, double? Volume) Wall(IEnumerable<TriangleMesh> meshes, double thickness)
    {
        var triangles = new List<(double X, double Y, double Z, double Area, double[] Point)>();
        foreach (TriangleMesh mesh in meshes)
        {
            double[] p = mesh.Positions;
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                int a = 3 * mesh.Indices[i], b = 3 * mesh.Indices[i + 1], c = 3 * mesh.Indices[i + 2];
                double ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx, twice = Math.Sqrt(x * x + y * y + z * z);
                if (twice > 1e-9)
                    triangles.Add((x / twice, y / twice, z / twice, twice / 2, new[] { p[a], p[a + 1], p[a + 2] }));
            }
        }
        foreach (var way in triangles.Where(t => Math.Abs(t.Z) < 0.001).OrderByDescending(t => t.Area).Take(8))
        {
            double front = 0, back = 0, low = double.PositiveInfinity, high = double.NegativeInfinity;
            bool plain = true;
            foreach (var t in triangles)
            {
                double along = t.X * way.X + t.Y * way.Y, at = t.Point[0] * way.X + t.Point[1] * way.Y;
                if (along > 0.9999)
                    (front, high) = (front + t.Area, Math.Max(high, at));
                else if (along < -0.9999)
                    (back, low) = (back + t.Area, Math.Min(low, at));
                else if (Math.Abs(along) > 0.001)
                    plain = false;
            }
            if (plain && Math.Abs(front - back) <= 0.0001 * front && Math.Abs(high - low - thickness) <= 0.0001)
            {
                // A recess, or a surface that is missing, shows as a difference between the enclosed volume and side times thickness.
                var o = triangles[0].Point;
                double enclosed = triangles.Sum(t => t.Area * (t.X * (t.Point[0] - o[0]) + t.Y * (t.Point[1] - o[1]) + t.Z * (t.Point[2] - o[2]))) / 3;
                return Math.Abs(enclosed - front * thickness) <= 0.0001 * front * thickness ? (front * SquareFoot, enclosed * SquareFoot * 0.3048) : (null, null);
            }
        }
        return (null, null);
    }

    /// <summary>True when the value is an area of a slab that its shape does not have.</summary>
    public bool Contradicts(string name, string value) => slab && name == "Area" && value.EndsWith(" m²", StringComparison.Ordinal)
        && double.TryParse(value[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out double area) && !Near(area, up) && !Near(area, down);

    private static bool Near(double a, double b) => Math.Abs(a - b) <= 0.0001 * b + 0.00001;
}
