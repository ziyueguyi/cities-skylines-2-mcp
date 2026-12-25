using Colossal.Mathematics;
using Newtonsoft.Json;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private static SelectionGeometry.Point[] ParseSelection(string json)
        {
            try { return JsonConvert.DeserializeObject<SelectionGeometry.Point[]>(json); }
            catch (JsonException) { return null; }
        }

        private static bool WithinSelection(float2 p, float radius, string json)
        {
            return SelectionGeometry.Contains(ParseSelection(json), new SelectionGeometry.Point(p.x, p.y), radius);
        }

        private static bool RoadWithinSelection(Bezier4x3 curve, float width, string json)
        {
            return SelectionGeometry.ContainsRoad(ParseSelection(json), width,
                new SelectionGeometry.Point(curve.a.x, curve.a.z),
                new SelectionGeometry.Point(curve.b.x, curve.b.z),
                new SelectionGeometry.Point(curve.c.x, curve.c.z),
                new SelectionGeometry.Point(curve.d.x, curve.d.z));
        }
    }
}
