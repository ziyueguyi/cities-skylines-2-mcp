using System;

namespace CS2MCP
{
    internal static class SelectionGeometry
    {
        internal sealed class Point
        {
            public double x = double.NaN;
            public double z = double.NaN;
            public Point() { }
            public Point(double x, double z) { this.x = x; this.z = z; }
            public bool Valid => Math.Abs(x) <= 100000 && Math.Abs(z) <= 100000;
        }

        private static double Distance(Point a, Point b)
        {
            double dx = a.x - b.x, dz = a.z - b.z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        internal static bool Contains(Point[] polygon, Point p, double radius)
        {
            if (polygon == null || polygon.Length < 3 || polygon.Length > 256 ||
                p == null || !p.Valid || !(radius >= 0)) return false;
            bool inside = false;
            for (int i = 0; i < polygon.Length; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Length];
                if (a == null || b == null || !a.Valid || !b.Valid) return false;
                double dx = b.x - a.x, dz = b.z - a.z;
                double squared = dx * dx + dz * dz;
                if (squared == 0) continue;
                double t = Math.Max(0, Math.Min(1, ((p.x-a.x)*dx + (p.z-a.z)*dz) / squared));
                double rx = p.x - a.x - t * dx, rz = p.z - a.z - t * dz;
                if (rx*rx + rz*rz < radius*radius) return false;
                if ((a.z > p.z) != (b.z > p.z) && p.x < a.x + dx * (p.z - a.z) / dz)
                    inside = !inside;
            }
            return inside;
        }

        internal static bool ContainsRoad(Point[] polygon, double width, Point a, Point b, Point c, Point d)
        {
            double speed = 3 * Math.Max(Distance(a,b), Math.Max(Distance(b,c), Distance(c,d)));
            if (!(width > 0 && speed > 0 && speed <= 6000)) return false;
            int steps = (int)Math.Ceiling(speed / 8);
            double radius = width / 2 + 8 + speed / (2 * steps);
            for (int i = 0; i <= steps; i++)
            {
                double t = i / (double)steps, u = 1 - t;
                var p = new Point(
                    u*u*u*a.x + 3*u*u*t*b.x + 3*u*t*t*c.x + t*t*t*d.x,
                    u*u*u*a.z + 3*u*u*t*b.z + 3*u*t*t*c.z + t*t*t*d.z);
                if (!Contains(polygon, p, radius)) return false;
            }
            return true;
        }
    }
}
