using ExileCore2;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using Graphics = ExileCore2.Graphics;

namespace AutoExpedition;

/// <summary>
/// The plan, and what is left to scout, drawn on the minimap.
///
/// **A Grand site does not fit on the screen.** Fifteen explosives span most of a 2370 by 1449 map,
/// so the world overlay can only ever show the two or three links you are standing among - and the
/// question a fifteen link chain raises is about its shape, which is exactly what you cannot see.
/// The minimap already holds the whole site.
///
/// **The projection is the engine's, not ours.** Graphics.GridToMap turns a grid position into a
/// point on whichever map is up, DrawCircleOnMap draws a ring at a grid radius around a grid
/// position, and MapSurfaceClip cuts both at the edge of the corner map. This class had its own copy
/// of that transform first - the isometric skew, the camera's 38.7 degree tilt, the terrain height
/// term - reconstructed from what MinimapIcons does, and it worked. It was still the wrong thing to
/// keep: a private copy of somebody else's projection is a second thing to be right, and it goes
/// wrong silently the day the game changes the first.
/// </summary>
internal static class Minimap
{
    /// <summary>
    /// How many sides a ring gets on the minimap.
    ///
    /// Fewer than the world rings get, and deliberately: a blast circle a hundred pixels across in
    /// the world is a dozen on the minimap, where the sides are below a pixel long well before the
    /// count matters. Fifteen of these a frame is the budget being spent.
    /// </summary>
    private const int Segments = 20;

    /// <summary>
    /// A ring on the map for every barrel's own blast. See the world drawing for why it is drawn.
    ///
    /// Here as well as in the world because a Grand site is walked rather than seen: the barrel that
    /// matters to a chain is routinely off screen when the chain is being planned, and the map is
    /// where the whole site is visible at once.
    ///
    /// The setting and the site having been set off are both the caller's to check, so that the
    /// coverage closure behind blown is not worked out for a surface that will draw nothing.
    /// </summary>
    public static void Barrels(Graphics graphics, AutoExpeditionSettings settings,
        List<Target> targets, HashSet<(int, int)> blown)
    {
        foreach (var target in targets)
        {
            if (target.Sets > 0f && !target.Spent &&
                blown?.Contains(((int)MathF.Round(target.Grid.X), (int)MathF.Round(target.Grid.Y)))
                    != true)
            {
                graphics.DrawCircleOnMap(target.Grid, false, target.Sets,
                    settings.Display.ThePlan.BarrelColour, 1f, Segments);
            }
        }
    }

    public static void Draw(Graphics graphics, GameController gc, AutoExpeditionSettings settings,
        Plan plan, Blast blast, Cleared cleared, bool[] reach, bool everywhere)
    {
        if (plan is not { Points.Count: > 0 } || !Showing(gc))
            return;

        var radius = blast.Radius(gc, settings);

        if (radius == null)
            return;

        // Which spot is next, read off the game's own list exactly as the world overlay does, so the
        // two agree about which ring is emphasised.
        var placed = Detonator.PlacedExplosiveGridPositions(gc);
        var queue = -1;

        for (var i = 0; i < plan.Points.Count; i++)
        {
            if (!Already(placed, plan.Points[i]))
            {
                queue = i;

                break;
            }
        }

        using var clip = graphics.MapSurfaceClip();

        // The same rules the world drawing uses, for the same reasons - see Overlay's Chain.
        //
        // **A ring stops being drawn once its explosive is down**, because the game draws that one
        // itself and two rings on the same ground only make it harder to see which is the plan. A
        // LINK carries on being drawn though: a spot with its explosive on it is still part of the
        // route you are building, and a line that retracted as you placed would hide the shape of
        // the thing before it was finished. It is after detonation that a link stops being worth
        // drawing, and then the test is whether its blast has been fought out.
        //
        // Mirrored rather than simplified: the minimap and the world showing different pictures of
        // the same chain is worse than either picture on its own.
        var from = queue == 0 ? Detonator.LastExplosiveGridPosition(gc) : Vector2.Zero;
        var behind = false;
        var thickness = MathF.Max(0.5f, settings.Display.ThePlan.PlanThickness.Value);
        var headStillToDraw = Detonator.SetOffHere(gc);

        for (var i = 0; i < plan.Points.Count; i++)
        {
            var at = plan.Points[i];
            var gone = cleared.Is(i);
            var done = Already(placed, at);
            var next = i == queue;

            // The same answers the world drawing reached, passed in rather than asked again -
            // the two pictures of one chain must never disagree about them. See Overlay.Reachable.
            var ready = reach != null && i < reach.Length && reach[i] && (next || everywhere);
            var colour = ready ? settings.Display.ThePlan.StepColour : settings.Display.ThePlan.LaterColour;

            // The same switch the world drawing answers, so the two pictures of one chain agree
            // about which links are shown. See PlanDisplaySettings.ShowLater.
            if (!gone && !done && (ready || next || settings.Display.ThePlan.ShowLater))
            {
                // Radius in grid units, which is what the blast is measured in - no conversion,
                // unlike the world drawing where the same number has to be taken up to world units.
                graphics.DrawCircleOnMap(at, false, radius.Value, colour,
                    next ? 2f : 1f, Segments);
            }

            if (from != Vector2.Zero && !gone && !behind)
            {
                graphics.DrawLineOnMap(from, at, thickness,
                    headStillToDraw ? settings.Display.ThePlan.ChainHeadColour : colour);
                headStillToDraw = false;
            }

            from = at;
            behind = gone;
        }
    }

    /// <summary>
    /// The ground nobody has been near, painted over the map as a single image.
    ///
    /// **It was a heap of filled quads and no amount of merging made it look right.** Every version
    /// of that idea - a tile each, a row each, greedily merged rectangles - has the same fault,
    /// which is that a translucent fill is anti-aliased by feathering outward, so the seam between
    /// two patches is painted twice and reads as a brighter line. A field of patches then reads as a
    /// hatch drawn over the map rather than as an area.
    ///
    /// One image has no seams in it. See Wash, and Radar, which draws the whole walkable map this
    /// way and is where the approach came from.
    /// </summary>
    public static void Unscouted(Graphics graphics, GameController gc, AutoExpeditionSettings settings,
        Scouted scouted)
    {
        if (!scouted.Ready || !Showing(gc))
            return;

        var colour = settings.Display.UnscoutedGround.UnscoutedColour.Value;
        var surface = Surface(gc);

        // The ground the layer is drawn level with: the dig site's, or the player's before there is one. See Wash.Ready.
        var heightAt = Detonator.DetonatorGridPosition(gc);

        if (heightAt == Vector2.Zero)
            heightAt = Safe.Read(gc, static g => g.Player.GridPos, Vector2.Zero);

        // **One image over four projected corners, which is how Radar draws the walkable map.**
        // See Wash for why the quads had to go: a translucent fill is feathered outward, so every
        // seam between two patches was painted twice and a field of them read as a hatch.
        if (!Wash.Ready(graphics, scouted, colour, heightAt))
        {
            Washed = (0, 0, "the texture could not be built", surface, Large(gc));

            return;
        }

        var texture = Wash.Texture(graphics);

        if (texture == 0)
        {
            Washed = (0, 0, "no texture registered", surface, Large(gc));

            return;
        }

        // About the player as Radar draws on the large map; through GridToMap otherwise. See Wash.CornersAboutPlayer.
        var heightOffset = settings.Display.UnscoutedGround.UnscoutedHeightOffset.Value;
        var (a, b, c, d) = Wash.CornersAboutPlayer(gc, scouted, Wash.Reference, heightOffset) ??
                           Wash.Corners(graphics, scouted, heightAt);

        if (a == Vector2.Zero && c == Vector2.Zero)
        {
            Washed = (0, 0, "the map projection gave nothing", surface, Large(gc));

            return;
        }

        // Its own draw list rather than the one MapSurfaceClip cuts, because that clip belongs to
        // the shapes list and AddImageQuad is not on it. The clip is done here instead, against the
        // surface the map is drawn on - the same rectangle that decided whether a quad was visible.
        var shapes = ImGui.GetBackgroundDrawList();

        shapes.PushClipRect(new Vector2(surface.X, surface.Y),
            new Vector2(surface.X + surface.Width, surface.Y + surface.Height), true);

        // Dear ImGui 1.92 and later take an ImTextureRef. One with no texture data and only an id is a user texture
        // id, which is what Graphics.GetTextureId returns. Built field by field because the constructor's first
        // parameter is a pointer, which would need an unsafe context.
        var textureRef = default(ImTextureRef);
        textureRef.TexID = texture;
        shapes.AddImageQuad(textureRef, a, b, c, d);
        shapes.PopClipRect();

        // **Where the image puts a point against where the map does.** A grid point maps into the image's quad by its
        // share of the width and height, after the move its tile's height gives it; GridToMap places it as the chain's
        // circles are placed. The two should agree; the difference is the layer's offset there, in screen pixels.
        var (wideGrid, highGrid) = (scouted.Wide * (float)Scouted.Tile, scouted.High * (float)Scouted.Tile);

        string Agreement(string called, Vector2 grid)
        {
            if (grid == Vector2.Zero)
                return "";

            var lift = (scouted.HeightAt(grid) - Wash.Reference) / Detonator.GridToWorld / 2f;
            var moved = grid - new Vector2(lift, lift);
            var through = a + (b - a) * (moved.X / wideGrid) + (d - a) * (moved.Y / highGrid);
            var itself = Safe.Read(() => graphics.GridToMap(grid, grid), Vector2.Zero);
            var apart = through - itself;

            return $"; {called} ({grid.X:0},{grid.Y:0}) at ({itself.X:0},{itself.Y:0}) on the map, ({through.X:0},{through.Y:0}) " +
                   $"through the image, {apart.X:0},{apart.Y:0} px apart";
        }

        Washed = (1, 1,
            $"one image {scouted.Wide}x{scouted.High} placed {(Wash.CornersAboutPlayer(gc, scouted, Wash.Reference) != null ? $"about the player as Radar does, {heightOffset} world units above the ground" : "through GridToMap")} over ({a.X:0},{a.Y:0})-({c.X:0},{c.Y:0}), level with the ground at " +
            $"({heightAt.X:0},{heightAt.Y:0}), height {scouted.HeightAt(heightAt):0}" +
            Agreement("the site", heightAt) +
            Agreement("the player", Safe.Read(gc, static g => g.Player.GridPos, Vector2.Zero)) +
            (scouted.PaintedHeightExtremes() is { } extremes
                ? Agreement($"the highest painted tile, height {scouted.HeightAt(extremes.Highest):0},", extremes.Highest) +
                  Agreement($"the lowest painted tile, height {scouted.HeightAt(extremes.Lowest):0},", extremes.Lowest)
                : ""),
            surface, Large(gc));
    }



    /// <summary>
    /// What the last wash actually put on screen. See Unscouted.
    ///
    /// **"The draw call ran" is not "the player saw something."** This layer clears every gate it
    /// has - the setting, the site size, the terrain, an open map - and still shows nothing when its
    /// quads land outside the map surface, which is what happens whenever the part of the site you
    /// have not walked is the part the visible map does not reach. Nothing about that is visible
    /// from the gates, so the draw reports its own result.
    /// </summary>
    public static (int Drew, int Inside, string First, ExileCore2.Shared.RectangleF Surface, bool Large) Washed;

    /// <summary>
    /// Where a patch has to land to be seen, which is a different rectangle for each map.
    ///
    /// **The LARGE map's own rectangle lies.** It reports 0x0 while plainly open and covering the
    /// screen, so a test against it counted nothing as visible and said so with total confidence -
    /// a measurement that can only return one answer is worse than none, because it looks like
    /// evidence. The window is used instead, and the large map covers it anyway.
    ///
    /// **The SMALL one does not lie, and using the window for it was the bug.** It reports a real
    /// rectangle - 2190,9 362x362 in the dump this was found in - while the image quad is the whole
    /// tile grid projected, thousands of pixels tall. Clipped to the window rather than to the
    /// minimap, the unscouted layer painted across the screen; whether that looked wrong depended
    /// on where the site happened to sit, which is why it showed on some sites and not others.
    ///
    /// Falls back to the window if the small map reports nothing, because a clip of zero area draws
    /// nothing at all and silence is the worse failure of the two.
    /// </summary>
    private static ExileCore2.Shared.RectangleF Surface(GameController gc)
    {
        var window = Safe.Read(gc, static g => g.Window.GetWindowRectangle(),
            default(ExileCore2.Shared.RectangleF));

        if (Large(gc))
            return window;

        var map = Safe.Read(gc, static g => g.IngameState.IngameUi.Map, null);

        var small = map == null
            ? default
            : Safe.Read(map, static m => m.SmallMiniMap.GetClientRectCache,
                default(ExileCore2.Shared.RectangleF));

        return small.Width > 0f && small.Height > 0f ? small : window;
    }

    /// <summary>What each map says about itself, for the dump. See Washed.</summary>
    public static string Maps(GameController gc)
    {
        var map = Safe.Read(gc, static g => g.IngameState.IngameUi.Map, null);

        if (map == null)
            return "no map element";

        var small = Safe.Read(map, static m => m.SmallMiniMap.GetClientRectCache,
            default(ExileCore2.Shared.RectangleF));
        var large = Safe.Read(map, static m => m.LargeMap.GetClientRectCache,
            default(ExileCore2.Shared.RectangleF));

        return $"small {small.X:0},{small.Y:0} {small.Width:0}x{small.Height:0} " +
               $"visible {Safe.Read(map, static m => m.SmallMiniMap.IsVisibleLocal, false)}; " +
               $"large {large.X:0},{large.Y:0} {large.Width:0}x{large.Height:0} " +
               $"visible {Safe.Read(map, static m => m.LargeMap.IsVisibleLocal, false)}";
    }

    /// <summary>Whether the big map is the one up, which is the one that reaches the far corners.</summary>
    private static bool Large(GameController gc)
    {
        var map = Safe.Read(gc, static g => g.IngameState.IngameUi.Map, null);

        return map != null && Safe.Read(map, static m => m.LargeMap.IsVisibleLocal, false);
    }

    private static Vector2 At(Graphics graphics, float x, float y)
    {
        var grid = new Vector2(x, y);

        return graphics.GridToMap(grid, grid);
    }

    /// <summary>Whether either map is up, so nothing is drawn into a screen that has neither.</summary>
    /// <summary>
    /// The must-take markers, ringed on the minimap.
    ///
    /// The same pair of rings the world drawing uses, for the same reason - see Overlay's Musts. On
    /// a Grand site this is the half that matters: the marker you pointed at is usually nowhere near
    /// the screen by the time you are looking at the chain it changed.
    /// </summary>
    public static void Musts(Graphics graphics, GameController gc, AutoExpeditionSettings settings,
        List<Target> targets)
    {
        if ((Insisted.Here.Count == 0 && !(MustAvoidMods.Banned > 0 && MustAvoidMods.DrawOnMap)) ||
            targets == null || !Showing(gc))
            return;

        using var clip = graphics.MapSurfaceClip();

        // The planner's green for a must take and the refusal colour for a must avoid. See the
        // world drawing in Overlay's Musts, which this mirrors.
        var green = (Color)settings.Display.ThePlan.StepColour;
        var red = (Color)settings.Display.Remnants.Rewards.OverruledColour;

        foreach (var target in targets)
        {
            var said = Insisted.Here.Of(target.Grid);

            // The same automatic avoid the world drawing shows, under its own switch. See
            // MustAvoidMods.DrawOnMap.
            if (MustAvoidMods.DrawOnMap && said == Insisted.Said.Nothing &&
                MustAvoidMods.Bans(target))
                said = Insisted.Said.Avoid;

            if (said == Insisted.Said.Nothing)
                continue;

            var colour = said == Insisted.Said.Take ? green : red;

            // Two and a half times the first size, which at 3.2 and 4.4 grid was hard to pick out on the corner map.
            graphics.DrawCircleOnMap(target.Grid, false, 8f, colour, 1.5f, Segments);
            graphics.DrawCircleOnMap(target.Grid, false, 11f, colour, 1.5f, Segments);

            // A third ring for the marker the chain takes last, as in the world. See Insisted.IsTakenLast.
            if (said == Insisted.Said.Take && Insisted.Here.IsTakenLast(target.Grid))
                graphics.DrawCircleOnMap(target.Grid, false, 14f, colour, 1.5f, Segments);
        }
    }

    /// <summary>
    /// Forgets the text queued beside remnants on the map last frame. Called once a frame before SocketCounts,
    /// RollFigures and HighlightedRunes queue theirs; DrawRemnantLines places and draws it after them. See
    /// QueueLineUnderRemnant.
    /// </summary>
    public static void StartRemnantLines()
    {
        RemnantLines.Clear();
        RemnantLabels.Clear();
        LabelOfRemnant.Clear();
    }

    /// <summary>
    /// One remnant's lines of text on the map as one block - its socket count, reroll figure and highlighted runes, top
    /// to bottom in the order they were queued - and where PlaceRemnantLabels put it.
    /// </summary>
    internal struct RemnantLabel
    {
        /// <summary>The remnant's place on the map in screen pixels, where the game draws its icon.</summary>
        public Vector2 Icon;

        /// <summary>The widest line's text plus TextPaddingPx either side, in pixels.</summary>
        public float Width;

        /// <summary>Every line's height added together, in pixels.</summary>
        public float Height;

        /// <summary>The block's top left corner, once placed.</summary>
        public Vector2 Corner;

        /// <summary>Which side of the icon the block was placed on.</summary>
        public RemnantLabelSide Side;

        /// <summary>
        /// How many square pixels of other blocks and other remnants' icons the block still covers once placed: zero
        /// unless every side was blocked, and then the least of the four.
        /// </summary>
        public float Overlap;
    }

    /// <summary>The sides of a remnant's icon its text can go on, in the order PlaceRemnantLabels tries them.</summary>
    internal enum RemnantLabelSide
    {
        Below,
        Above,
        Right,
        Left,
    }

    /// <summary>One line of text queued for a remnant's block, OffsetY down from the block's top. See RemnantLabel.</summary>
    private readonly record struct RemnantLine(int Label, string Text, Color Colour, float OffsetY, Vector2 Size);

    private static readonly List<RemnantLine> RemnantLines = new();

    private static readonly List<RemnantLabel> RemnantLabels = new();

    /// <summary>
    /// Which block in RemnantLabels belongs to which remnant. Keyed by the target itself: the overlay's site list and the
    /// scan's list hold the same objects.
    /// </summary>
    private static readonly Dictionary<Target, int> LabelOfRemnant = new();

    /// <summary>
    /// Queues one line of text for a remnant's block on the map, below any line already queued for it this frame.
    /// Nothing is drawn until DrawRemnantLines, which needs every block's size to keep them apart.
    /// </summary>
    private static void QueueLineUnderRemnant(Graphics graphics, Target target, Vector2 at, string text, Color colour)
    {
        var size = graphics.MeasureText(text);

        if (!LabelOfRemnant.TryGetValue(target, out var index))
        {
            index = RemnantLabels.Count;
            RemnantLabels.Add(new RemnantLabel { Icon = at });
            LabelOfRemnant[target] = index;
        }

        var label = RemnantLabels[index];

        RemnantLines.Add(new RemnantLine(index, text, colour, label.Height, size));
        label.Height += size.Y;
        label.Width = MathF.Max(label.Width, size.X + 2f * TextPaddingPx);
        RemnantLabels[index] = label;
    }

    /// <summary>
    /// Places every block queued this frame with PlaceRemnantLabels and draws it. Each line on a dark background
    /// TextPaddingPx wider than its text either side, so it reads over the map; the background is drawn here rather than
    /// by DrawTextWithBackground, which ends at the text's edge, and a space either side was a character too wide. Lines
    /// are centred in a block above or below the icon, and against the icon in a block beside it. With Avoid overlapping
    /// minimap text off, every block goes under its icon. See RemnantDisplaySettings.AvoidOverlappingMinimapText.
    /// </summary>
    public static void DrawRemnantLines(Graphics graphics, AutoExpeditionSettings settings)
    {
        if (RemnantLabels.Count == 0)
            return;

        var avoidOverlap = settings.Display.Remnants.AvoidOverlappingMinimapText.Value;

        PlaceRemnantLabels(RemnantLabels, avoidOverlap);
        LastRemnantLabels = SummaryOfRemnantLabels(RemnantLabels, avoidOverlap);

        using var clip = graphics.MapSurfaceClip();

        foreach (var line in RemnantLines)
        {
            var label = RemnantLabels[line.Label];
            var spare = label.Width - 2f * TextPaddingPx - line.Size.X;
            var shift = label.Side switch
            {
                RemnantLabelSide.Right => 0f,
                RemnantLabelSide.Left => spare,
                _ => spare / 2f,
            };
            var corner = new Vector2(label.Corner.X + TextPaddingPx + shift, label.Corner.Y + line.OffsetY);

            graphics.DrawBox(new ExileCore2.Shared.RectangleF(corner.X - TextPaddingPx, corner.Y,
                line.Size.X + 2f * TextPaddingPx, line.Size.Y), RemnantLineBackground);
            graphics.DrawText(line.Text, corner, line.Colour);
        }
    }

    /// <summary>The background of every line DrawRemnantLines draws. Chosen.</summary>
    private static readonly Color RemnantLineBackground = Color.FromArgb(170, 0, 0, 0);

    /// <summary>
    /// Puts each remnant's block of text on the first side of its icon - below, above, right, left - where it covers no
    /// block already placed and no other remnant's icon. Where every side covers something, the side covering the
    /// fewest square pixels, and the block's Overlap says how many. Without avoidOverlap every block goes below, as it
    /// would with nothing near it, and Overlap still says what it covers. Each remnant's icon is taken to reach
    /// TextClearOfIconPx from its position each way, the distance the text keeps from its own icon; the icon's real size
    /// is not read.
    ///
    /// Blocks are placed from the top of the map down, then left to right. The order depends only on where the remnants
    /// are relative to each other, so moving or zooming the map does not change it and a block does not jump between
    /// sides as the player walks. Greedy: a block placed early keeps its side even where moving it would free a better
    /// side for a later one.
    ///
    /// Internal and free of drawing so the offline harness can check it.
    /// </summary>
    internal static void PlaceRemnantLabels(List<RemnantLabel> labels, bool avoidOverlap)
    {
        PlacementOrder.Clear();

        for (var i = 0; i < labels.Count; i++)
            PlacementOrder.Add(i);

        PlacementOrder.Sort((a, b) =>
        {
            var byY = labels[a].Icon.Y.CompareTo(labels[b].Icon.Y);

            return byY != 0 ? byY : labels[a].Icon.X.CompareTo(labels[b].Icon.X);
        });

        PlacedBoxes.Clear();

        foreach (var i in PlacementOrder)
        {
            var label = labels[i];
            var bestSide = RemnantLabelSide.Below;
            var bestBox = BoxBesideIcon(label, bestSide);
            var bestOverlap = float.MaxValue;

            for (var tried = 0; tried < (avoidOverlap ? RemnantLabelSides.Length : 1); tried++)
            {
                var side = RemnantLabelSides[tried];
                var box = BoxBesideIcon(label, side);
                var overlap = OverlapOfBox(box, labels, i);

                if (overlap < bestOverlap)
                {
                    bestSide = side;
                    bestBox = box;
                    bestOverlap = overlap;
                }

                if (overlap <= 0f)
                    break;
            }

            label.Side = bestSide;
            label.Corner = bestBox.Min;
            label.Overlap = bestOverlap;
            labels[i] = label;
            PlacedBoxes.Add(bestBox);
        }
    }

    private static readonly RemnantLabelSide[] RemnantLabelSides =
        [RemnantLabelSide.Below, RemnantLabelSide.Above, RemnantLabelSide.Right, RemnantLabelSide.Left];

    private static readonly List<int> PlacementOrder = new();

    private static readonly List<(Vector2 Min, Vector2 Max)> PlacedBoxes = new();

    /// <summary>
    /// Where a block goes on one side of its icon: TextClearOfIconPx from the icon's position, centred across it above
    /// and below, centred along it to the right and left.
    /// </summary>
    private static (Vector2 Min, Vector2 Max) BoxBesideIcon(RemnantLabel label, RemnantLabelSide side)
    {
        var icon = label.Icon;
        var min = side switch
        {
            RemnantLabelSide.Above => new Vector2(icon.X - label.Width / 2f, icon.Y - TextClearOfIconPx - label.Height),
            RemnantLabelSide.Right => new Vector2(icon.X + TextClearOfIconPx, icon.Y - label.Height / 2f),
            RemnantLabelSide.Left => new Vector2(icon.X - TextClearOfIconPx - label.Width, icon.Y - label.Height / 2f),
            _ => new Vector2(icon.X - label.Width / 2f, icon.Y + TextClearOfIconPx),
        };

        return (min, min + new Vector2(label.Width, label.Height));
    }

    /// <summary>
    /// How many square pixels of a box are covered by blocks already placed and by the icons of every remnant but its
    /// own. See PlaceRemnantLabels.
    /// </summary>
    private static float OverlapOfBox((Vector2 Min, Vector2 Max) box, List<RemnantLabel> labels, int own)
    {
        var total = 0f;

        foreach (var placed in PlacedBoxes)
            total += AreaOfIntersection(box, placed);

        for (var j = 0; j < labels.Count; j++)
        {
            if (j == own)
                continue;

            var icon = labels[j].Icon;
            var reach = new Vector2(TextClearOfIconPx, TextClearOfIconPx);

            total += AreaOfIntersection(box, (icon - reach, icon + reach));
        }

        return total;
    }

    private static float AreaOfIntersection((Vector2 Min, Vector2 Max) a, (Vector2 Min, Vector2 Max) b)
    {
        var width = MathF.Min(a.Max.X, b.Max.X) - MathF.Max(a.Min.X, b.Min.X);
        var height = MathF.Min(a.Max.Y, b.Max.Y) - MathF.Max(a.Min.Y, b.Min.Y);

        return width > 0f && height > 0f ? width * height : 0f;
    }

    /// <summary>
    /// How the blocks of text beside remnants on the map were last placed, for the dump: whether Avoid overlapping
    /// minimap text was on, how many blocks there were, how many went on each side, and how many still cover another
    /// block or icon. All zero until the map has shown a remnant's text. See DrawRemnantLines.
    /// </summary>
    public static (bool AvoidOverlap, int Blocks, int Below, int Above, int Right, int Left, int Covering) LastRemnantLabels
    {
        get;
        private set;
    }

    private static (bool, int, int, int, int, int, int) SummaryOfRemnantLabels(List<RemnantLabel> labels,
        bool avoidOverlap)
    {
        int below = 0, above = 0, right = 0, left = 0, covering = 0;

        foreach (var label in labels)
        {
            switch (label.Side)
            {
                case RemnantLabelSide.Above: above++; break;
                case RemnantLabelSide.Right: right++; break;
                case RemnantLabelSide.Left: left++; break;
                default: below++; break;
            }

            if (label.Overlap > 0f)
                covering++;
        }

        return (avoidOverlap, labels.Count, below, above, right, left, covering);
    }

    /// <summary>
    /// Each remnant's socket count on whichever map is up, in the propagating rune colour: the first line of its block of
    /// text, which goes under its icon unless that covers other text or another icon. Remnants not yet spent, with a
    /// socket count read. See QueueLineUnderRemnant, PlaceRemnantLabels and RerollDisplaySettings.DrawSocketCountOnMinimap.
    /// </summary>
    public static void SocketCounts(Graphics graphics, GameController gc, AutoExpeditionSettings settings, List<Target> targets)
    {
        if (targets == null || !Showing(gc))
            return;

        var colour = (Color)settings.Display.Remnants.Propagation.PassColour;

        foreach (var target in targets)
        {
            if (target.Kind != TargetKind.Remnant || target.Spent || target.Sockets <= 0)
                continue;

            var at = Safe.Read(() => graphics.GridToMap(target.Grid, target.Grid), Vector2.Zero);

            if (at == Vector2.Zero)
                continue;

            // Beside the remnant's own map icon, which the game draws at its position.
            QueueLineUnderRemnant(graphics, target, at,
                target.Sockets.ToString(System.Globalization.CultureInfo.InvariantCulture), colour);
        }
    }

    /// <summary>
    /// Each remnant's reroll verdict, "+200 (30%)", on whichever map is up, in the colour Overlay.RollFigureColour gives:
    /// in the remnant's block of text, on the line below the socket count where one is drawn, in its place where not. See
    /// PlaceRemnantLabels for where the block goes. The remnants Overlay.ShowsRollFigures picks for the
    /// figure beside the button, so the map and the world never disagree about which remnants have one. See
    /// Overlay.RollFigureText and RerollDisplaySettings.RollFiguresOnMinimap.
    ///
    /// Not under a lone remnant, one attached to no dig site: no chain reaches it, so its verdict is a keep at 0 for lying past the chain's reach (dump 2026-10-17 13:18:07)
    /// and the figure under it said nothing. See Scan.Loose and Target.Lone.
    /// </summary>
    public static void RollFigures(Graphics graphics, GameController gc, AutoExpeditionSettings settings, Scan scan,
        List<Target> targets)
    {
        if (targets == null || !Showing(gc))
            return;

        foreach (var target in targets)
        {
            if (target.Kind != TargetKind.Remnant || target.Spent || !Overlay.ShowsRollFigures(settings, target) ||
                target.Lone == true || scan != null && scan.Loose(gc, target.Grid))
                continue;

            var said = Rolling.Here.Of(target.Grid);

            if (said == null)
                continue;

            var at = Safe.Read(() => graphics.GridToMap(target.Grid, target.Grid), Vector2.Zero);

            if (at == Vector2.Zero)
                continue;

            QueueLineUnderRemnant(graphics, target, at, Overlay.RollFigureText(said),
                Overlay.RollFigureColour(settings, target.Grid));
        }
    }

    /// <summary>
    /// The runes Highlight Opulent on minimap and Highlight Power on minimap ask for, named beside each remnant
    /// propagating one on whichever map is up, in its block of text on the line below the socket count and reroll
    /// figure, in the highlighted rune colour. See PlaceRemnantLabels for where the block goes.
    /// Both on one line, "Opulent, Power", when a remnant propagates both. Remnants not yet spent, on every dig site in
    /// the scan; which of them propagate a rune is RemnantPropagatesRune. See
    /// PropagationDisplaySettings.HighlightOpulentOnMinimap.
    /// </summary>
    public static void HighlightedRunes(Graphics graphics, GameController gc, AutoExpeditionSettings settings,
        List<Target> targets)
    {
        if (targets == null || !Showing(gc))
            return;

        var propagation = settings.Display.Remnants.Propagation;
        var opulent = propagation.HighlightOpulentOnMinimap.Value;
        var power = propagation.HighlightPowerOnMinimap.Value;

        if (!opulent && !power)
            return;

        var plannedOnly = propagation.HighlightPlannedRunesOnly.Value;
        var colour = (Color)propagation.HighlightedRuneColour;

        foreach (var target in targets)
        {
            if (target.Kind != TargetKind.Remnant || target.Spent)
                continue;

            var propagatesOpulent = opulent && RemnantPropagatesRune(target, OpulentRuneId, plannedOnly);
            var propagatesPower = power && RemnantPropagatesRune(target, PowerRuneId, plannedOnly);

            if (!propagatesOpulent && !propagatesPower)
                continue;

            var at = Safe.Read(() => graphics.GridToMap(target.Grid, target.Grid), Vector2.Zero);

            if (at == Vector2.Zero)
                continue;

            var text = propagatesOpulent && propagatesPower
                ? RuneInfo.Called(OpulentRuneId) + ", " + RuneInfo.Called(PowerRuneId)
                : RuneInfo.Called(propagatesOpulent ? OpulentRuneId : PowerRuneId);

            QueueLineUnderRemnant(graphics, target, at, text, colour);
        }
    }

    /// <summary>
    /// Whether a remnant propagates a rune, by id: whether a combination puts it in one of the remnant's propagating
    /// slots, the ones the game borders in yellow. A rune only in an ordinary slot does not count. With plannedOnly, the
    /// combination the plan takes there, and false at a remnant the plan does not take (Options.Solved). Without, any of
    /// the remnant's combinations. The rune already in the ground needs no test of its own: every combination holds it,
    /// so it is in each one's propagating runes when its slot propagates. False while the propagating slots are unread,
    /// since Reward.Carrying is then empty. See HighlightedRunes.
    /// </summary>
    private static bool RemnantPropagatesRune(Target target, string id, bool plannedOnly)
    {
        // Read once: the scan replaces the list whole when it re-prices a remnant, and Solved's index is into the list
        // it read, so the bound is checked against this one.
        var rewards = target.Rewards;

        if (rewards == null)
            return false;

        if (plannedOnly)
        {
            var taken = Options.Solved(target);

            return taken >= 0 && taken < rewards.Count && RewardPropagatesRune(rewards[taken], id);
        }

        foreach (var reward in rewards)
        {
            if (RewardPropagatesRune(reward, id))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a combination puts a rune in one of its remnant's propagating slots, by id. See Reward.Carrying, which is
    /// Propagation.IdsOfSlots of the combination's slots and the remnant's propagating slots.
    /// </summary>
    private static bool RewardPropagatesRune(Reward reward, string id)
    {
        foreach (var carried in reward?.Carrying ?? [])
        {
            if (string.Equals(carried, id, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The ids of the runes HighlightedRunes can pick out, spelt as Runes.Tier and Planner spell them and as the weight
    /// table keys them after "rune:", and compared ignoring case as those are.
    /// </summary>
    private const string OpulentRuneId = "opulent";

    private const string PowerRuneId = "power";

    /// <summary>How far under a remnant's place on the map the first line of text under it goes, in pixels. Chosen.</summary>
    private const float TextClearOfIconPx = 8f;

    /// <summary>How far the background of a line under a remnant reaches past the text on the left and right, in pixels. Chosen.</summary>
    private const float TextPaddingPx = 2f;

    /// <summary>
    /// A line from the player to the remnant worth rolling, on whichever map is up.
    ///
    /// Drawn under the same condition as the world line - only while the advice is about the chain on
    /// screen - so the two never point at different remnants. See Overlay's Rolls and
    /// RerollDisplaySettings.RollLineOnMinimap.
    /// </summary>
    public static void Rolls(Graphics graphics, GameController gc, AutoExpeditionSettings settings)
    {
        if (!Rolling.Here.Fresh || Rolling.Here.Advised is not { } best || best.Grid == Vector2.Zero ||
            !Showing(gc))
            return;

        var at = Safe.Read(gc, static g => g.Player.GridPos, Vector2.Zero);

        if (at == Vector2.Zero)
            return;

        using var clip = graphics.MapSurfaceClip();

        graphics.DrawLineOnMap(at, best.Grid, settings.Display.Remnants.Rerolls.RollLineThicknessOnMinimap.Value,
            settings.Display.Remnants.Rerolls.RollColour);
    }

    /// <summary>
    /// A line from the player to each remnant rich enough for a reward line, on whichever map is up.
    ///
    /// The same remnants the world lines go to, decided in one place. See Overlay.WantsRewardLine and
    /// RemnantRewardSettings.LineOnMinimap.
    /// </summary>
    public static void RewardLines(Graphics graphics, GameController gc, List<Target> targets,
        AutoExpeditionSettings settings, Valuation valuation)
    {
        if (targets == null || !Showing(gc))
            return;

        var at = Safe.Read(gc, static g => g.Player.GridPos, Vector2.Zero);

        if (at == Vector2.Zero)
            return;

        using var clip = graphics.MapSurfaceClip();

        var thickness = settings.Display.Remnants.Rewards.LineThicknessOnMinimap.Value;
        var colour = (Color)settings.Display.Remnants.Rewards.LineColour;

        foreach (var target in targets)
        {
            if (Overlay.WantsRewardLine(target, settings, valuation, at))
                graphics.DrawLineOnMap(at, target.Grid, thickness, colour);
        }
    }

    /// <summary>
    /// Whether either map is up. Public because the dump asks it: every gate on a layer that is not
    /// appearing has to be answerable from outside, or the only way to tell which one is shut is to
    /// guess.
    /// </summary>
    public static bool Showing(GameController gc)
    {
        var map = Safe.Read(gc, static g => g.IngameState.IngameUi.Map, null);

        if (map == null)
            return false;

        // **Both guarded on IsValid, and only one of them was.**
        //
        // Reading a wrapper element that does not resolve makes ExileCore2 log "Element with index:
        // 0 not found" - it is not an exception and Safe.Read never sees it, so the miss is silent
        // to us and a line in the log to everybody else. The large map is absent whenever it is not
        // open, which is nearly always, and this runs once per frame from Draw and again from
        // Musts - both of which only start once there is a plan, which is exactly when the message
        // begins.
        //
        // IsValid asks whether the element resolved at all. Asking it first is the same discipline
        // the small map already had beside it.
        return Safe.Read(map, static m => m.SmallMiniMap.IsValid && m.SmallMiniMap.IsVisibleLocal, false) ||
               Safe.Read(map, static m => m.LargeMap.IsValid && m.LargeMap.IsVisibleLocal, false);
    }

    /// <summary>
    /// Whether an explosive is already standing on this spot. Mirrors the world overlay.
    ///
    /// **It did not mirror it.** This allowed two grid and Overlay's copy allows one and a half, so
    /// a spot between the two counted as placed here and unplaced there - one ring missing from the
    /// minimap, a different link emphasised as next, and the two pictures of one chain disagreeing
    /// about how far through it is. That is the exact thing the mirroring exists to prevent, and a
    /// tolerance is the easiest half of it to copy wrongly.
    /// </summary>
    private static bool Already(Vector2[] placed, Vector2 at)
    {
        foreach (var was in placed ?? [])
        {
            if (Vector2.DistanceSquared(was, at) < 1.5f * 1.5f)
                return true;
        }

        return false;
    }
}
