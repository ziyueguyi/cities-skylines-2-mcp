using Colossal.Mathematics;
using Newtonsoft.Json;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private sealed class SelectionPoint
        {
            [JsonProperty(Required = Required.Always)] public float x;
            [JsonProperty(Required = Required.Always)] public float z;
        }

        private static bool WithinSelection(float2 p, float radius, string json)
        {
            SelectionPoint[] points;
            try { points = JsonConvert.DeserializeObject<SelectionPoint[]>(json); }
            catch (JsonException) { return false; }
            if (points == null || points.Length < 3 || points.Length > 256 ||
                !math.all(math.isfinite(p))) return false;
            bool inside = false;
            for (int i = 0; i < points.Length; i++)
            {
                var first = points[i];
                var second = points[(i + 1) % points.Length];
                if (first == null || second == null) return false;
                var a = new float2(first.x, first.z);
                var b = new float2(second.x, second.z);
                if (!math.all(math.isfinite(a))) return false;
                float2 delta = b - a;
                float squared = math.lengthsq(delta);
                if (squared == 0) continue;
                float projection = math.saturate(math.dot(p - a, delta) / squared);
                if (math.distance(p, a + projection * delta) < radius) return false;
                if ((a.y > p.y) != (b.y > p.y) && p.x < a.x + delta.x * (p.y - a.y) / delta.y)
                    inside = !inside;
            }
            return inside;
        }

        private static bool RoadWithinSelection(Bezier4x3 curve, float width, string json)
        {
            SelectionPoint[] points;
            try { points = JsonConvert.DeserializeObject<SelectionPoint[]>(json); }
            catch (JsonException) { return false; }
            if (points == null || points.Length < 3 || points.Length > 256 ||
                !math.isfinite(width) || width <= 0) return false;
            var polygon = new float2[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                if (points[i] == null) return false;
                polygon[i] = new float2(points[i].x, points[i].z);
                if (!math.all(math.isfinite(polygon[i]))) return false;
            }
            float speed = 3 * math.max(math.distance(curve.a.xz, curve.b.xz),
                math.max(math.distance(curve.b.xz, curve.c.xz), math.distance(curve.c.xz, curve.d.xz)));
            if (!math.isfinite(speed) || speed <= 0 || speed > 6000) return false;
            int steps = (int)math.ceil(speed / 8);
            float radius = width / 2 + 8 + speed / (2 * steps);
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps, u = 1 - t;
                float2 p = u*u*u*curve.a.xz + 3*u*u*t*curve.b.xz +
                    3*u*t*t*curve.c.xz + t*t*t*curve.d.xz;
                bool inside = false;
                for (int j = 0; j < polygon.Length; j++)
                {
                    float2 a = polygon[j], b = polygon[(j + 1) % polygon.Length];
                    float2 delta = b - a;
                    float squared = math.lengthsq(delta);
                    if (squared == 0) continue;
                    float projection = math.saturate(math.dot(p - a, delta) / squared);
                    if (math.distance(p, a + projection * delta) < radius) return false;
                    if ((a.y > p.y) != (b.y > p.y) && p.x < a.x + delta.x * (p.y - a.y) / delta.y)
                        inside = !inside;
                }
                if (!inside) return false;
            }
            return true;
        }
    }
}
