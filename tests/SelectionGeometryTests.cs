using System;
using Point = CS2MCP.SelectionGeometry.Point;

namespace CS2MCP
{
    public static class SelectionGeometryTests
    {
        public static void Run()
        {
            var polygon = new[] { new Point(0,0), new Point(100,0), new Point(100,100),
                new Point(60,100), new Point(60,40), new Point(40,40), new Point(40,100), new Point(0,100) };
            if (!SelectionGeometry.Contains(polygon, new Point(20,60), 16) ||
                SelectionGeometry.Contains(polygon, new Point(20,60), 21) ||
                SelectionGeometry.Contains(polygon, new Point(), 1))
                throw new Exception("Invalid stop boundary result");
            var a = new Point(20,20);
            var d = new Point(80,20);
            if (!SelectionGeometry.ContainsRoad(polygon, 8, a, new Point(40,20), new Point(60,20), d) ||
                SelectionGeometry.ContainsRoad(polygon, 8, a, new Point(40,80), new Point(60,80), d))
                throw new Exception("Invalid road boundary result");
        }
    }
}
