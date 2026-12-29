using System.Numerics;

using Aetherfolio.UI;

static class TooltipLayoutTests
{
    private static void Inside(TooltipBounds inner, TooltipBounds outer)
    {
        const float tolerance = 0.01f;
        if (inner.Size.X < 1 || inner.Size.Y < 1
            || inner.Position.X < outer.Position.X - tolerance || inner.Position.Y < outer.Position.Y - tolerance
            || inner.Position.X + inner.Size.X > outer.Position.X + outer.Size.X + tolerance
            || inner.Position.Y + inner.Size.Y > outer.Position.Y + outer.Size.Y + tolerance)
            throw new Exception($"Tooltip {inner} escapes {outer}.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Shared hover placement anchors to an available mouse corner and flips at each edge", () =>
        {
            var bounds = new TooltipBounds(new(100, 100), new(600, 400));
            var size = new Vector2(180, 120);
            foreach (var pair in new[] {
                (Pointer: new Vector2(110, 110), Position: new Vector2(122, 122)),
                (Pointer: new Vector2(690, 110), Position: new Vector2(498, 122)),
                (Pointer: new Vector2(110, 490), Position: new Vector2(122, 358)),
                (Pointer: new Vector2(690, 490), Position: new Vector2(498, 358)) })
            {
                var placed = TooltipLayout.Place(bounds, pair.Pointer, size, 12);
                Inside(placed, bounds);
                if (placed.Position != pair.Position || placed.Size != size)
                    throw new Exception("Wrong hover corner.");
            }
            var partial = TooltipLayout.Place(bounds, new(400, 300), new(500, 350), 12);
            Inside(partial, bounds);
            if (partial.Size != new Vector2(500, 350))
                throw new Exception("Available content was unnecessarily resized.");
        });
        test("Tooltip stays inside root window at every edge and shrinks oversized content", () =>
        {
            var bounds = new TooltipBounds(new(100, 150), new(600, 400));
            foreach (var pointer in new Vector2[] { new(100, 150), new(700, 150), new(100, 550), new(700, 550), new(400, 350) })
                foreach (var size in new Vector2[] { new(120, 80), new(900, 700), new(1, 1) })
                    Inside(TooltipLayout.Place(bounds, pointer, size, 12), bounds);
        });
        test("Tooltip intersection handles negative monitor origins and partially or fully offscreen windows", () =>
        {
            var viewport = new TooltipBounds(new(-1920, -100), new(1920, 1080));
            foreach (var root in new TooltipBounds[] { new(new(-1800, 0), new(800, 600)),
                new(new(-2100, -200), new(600, 400)), new(new(-200, 800), new(800, 600)),
                new(new(100, 100), new(800, 600)), new(new(-3000, -1000), new(100, 100)) })
            {
                var bounds = TooltipLayout.Intersect(root, viewport, 6);
                Inside(bounds, viewport);
                Inside(TooltipLayout.Place(bounds, new(-10, 900), new(420, 500), 12), bounds);
                if (root.Position.X < 0 && root.Position.X + root.Size.X > -1920
                    && root.Position.Y < 980 && root.Position.Y + root.Size.Y > -100)
                    Inside(bounds, root);
            }
        });
        test("Tooltip containment holds for scaled windows and random cursor positions", () =>
        {
            var random = new Random(3241);
            foreach (var scale in new[] { 0.75f, 1f, 1.5f, 2f })
                for (var i = 0; i < 200; i++)
                {
                    var viewport = new TooltipBounds(new(-1920, 0), new(3840, 1080));
                    var root = new TooltipBounds(new(random.Next(-2200, 2000), random.Next(-300, 1200)),
                        new(random.Next(1, 1100) * scale, random.Next(1, 800) * scale));
                    var bounds = TooltipLayout.Intersect(root, viewport, 6 * scale);
                    Inside(bounds, viewport);
                    Inside(TooltipLayout.Place(bounds, new(random.Next(-2400, 2200), random.Next(-400, 1400)),
                        new(random.Next(1, 1000) * scale, random.Next(1, 900) * scale), 12 * scale), bounds);
                }
        });
    }
}
