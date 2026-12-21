using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace LiveBackdrop.UiTests;

/// <summary>Finds controls that are cut off by their container, overlap each other, or a window that's off the screen.</summary>
public static class Layout
{
    /// <summary>Controls people read or click.</summary>
    private static readonly HashSet<ControlType> Leaves = new()
    {
        ControlType.Button, ControlType.CheckBox, ControlType.ComboBox, ControlType.Edit, ControlType.Text,
        ControlType.Hyperlink, ControlType.Slider, ControlType.List, ControlType.RadioButton, ControlType.Spinner,
    };

    private sealed record Item(Rectangle Box, string Label);

    public static List<string> Problems(Window window, Rectangle screen)
    {
        var problems = new List<string>();
        var win = window.BoundingRectangle;
        if (!Inside(screen, win))
            problems.Add($"the window ({win.Width}×{win.Height} at {win.X},{win.Y}) doesn't fit the screen ({screen.Width}×{screen.Height})");

        var leaves = new List<Item>();
        Walk(window, win, leaves, problems);

        for (int i = 0; i < leaves.Count; i++)
            for (int j = i + 1; j < leaves.Count; j++)
            {
                var x = Rectangle.Intersect(leaves[i].Box, leaves[j].Box);
                if (x.Width > 2 && x.Height > 2) problems.Add($"{leaves[i].Label} overlaps {leaves[j].Label}");
            }
        return problems;
    }

    /// <param name="clip">What's visible of the parent: its box cut down by every container above it.</param>
    private static void Walk(AutomationElement parent, Rectangle clip, List<Item> leaves, List<string> problems)
    {
        Rectangle own; AutomationElement[] children; bool scrolls = false;
        try { own = parent.BoundingRectangle; children = parent.FindAllChildren(); }
        catch { return; }
        try { scrolls = parent.Patterns.Scroll.IsSupported; } catch { }

        foreach (var c in children)
        {
            Rectangle box; ControlType type; string name; bool off;
            try { box = c.BoundingRectangle; type = c.ControlType; name = c.Name ?? ""; off = c.IsOffscreen; }
            catch { continue; }
            if (off || box.Width <= 0 || box.Height <= 0) continue;
            if (type == ControlType.TitleBar || type == ControlType.MenuBar || type == ControlType.ScrollBar) continue;

            var label = $"{type} \"{Short(name)}\"";
            // Controls beyond a scrolling panel's edge are reached by scrolling, so only flag fixed containers.
            if (!scrolls && !Inside(own, box))
                problems.Add($"{label} is cut off ({Desc(box)} outside {Desc(own)})");

            // Only what's on screen can overlap: scrolled-away parts don't count.
            var visible = Rectangle.Intersect(box, clip);
            if (visible.Width <= 0 || visible.Height <= 0) continue;
            if (Leaves.Contains(type)) leaves.Add(new Item(visible, label));
            else Walk(c, visible, leaves, problems); // don't look inside combo boxes, sliders and the like
        }
    }

    private static bool Inside(Rectangle outer, Rectangle inner)
    {
        outer.Inflate(2, 2);
        return outer.Contains(inner);
    }

    private static string Desc(Rectangle r) => $"{r.X},{r.Y} {r.Width}×{r.Height}";
    private static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;
}
