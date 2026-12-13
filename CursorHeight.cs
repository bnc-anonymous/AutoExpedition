using System.Numerics;
using ExileCore2;

namespace AutoExpedition;

/// <summary>
/// The cursor height: how far above the ground under the cursor the game is reading the cursor, read once a frame at
/// a dig site. Placement.AimRect aims at the ground plus this offset. Switched by Bugs > Aim at the game's cursor
/// height (BugsSettings.AimAtCursorHeight).
///
/// **The PoE2 1.0 client does not always read the cursor at the ground.** On the 0.5 client the cursor height was the
/// blended height map to within 0.25 on 99% of 1,601 readings (see Placement.BlendedHeight). On 1.0 it read 132.8
/// above the ground after the player cast Arc with the right button (dump 2026-12-13 18:10:34), and the ground after a
/// left click (18:01:47). The player reported that Arc cast from Q raises it as well, and that other skills on the
/// right button do not, so it follows the skill last used rather than the button. The placement indicator follows the
/// game's cursor, so it showed about 110 px below the mouse, and a run aiming at the ground landed off the planned cell
/// and stopped. Which skills raise the cursor height, and by how much, is not known, so it is measured rather than
/// assumed.
///
/// A reading is taken only on a frame where the cursor pixel and the game's cursor ground point are both unchanged
/// from the frame before, so the two describe the same cursor position, and only when some height puts the ground
/// point within PickMissPx of the pixel. A reading below the height map is dropped: on 0.5 the only readings off the
/// ground were of that kind, with the cursor over a wall or a ramp the game treats as flat (NOTES, "Where the game
/// reads the cursor"), and taking one would aim a run at a wall's height.
///
/// Not known: whether a raised cursor height keeps its offset from the ground over sloped ground, or stays level.
/// Trenches, where it was measured, reads 0 everywhere. AimRect takes it to follow the ground.
/// </summary>
internal static class CursorHeight
{
    /// <summary>
    /// How far off the cursor pixel the solved height may leave the game's ground point and still be a reading, in
    /// pixels. The dumps read 0.01 px, and NOTES records 0.03 px on 0.5; a cursor that moved between the two reads
    /// misses by whole pixels.
    /// </summary>
    private const float PickMissPx = 0.5f;

    /// <summary>
    /// How far below the height map a reading may be and still be taken, in world units: the half unit
    /// either way that Placement.AimRect already allows the ground.
    /// </summary>
    private const float BelowGroundTolerance = 0.5f;

    private static float? _groundOffset;
    private static bool _switchedOff;
    private static uint _area;
    private static Vector2 _previousPixel;
    private static Vector2 _previousWorld;
    private static Vector2 _solvedPixel;
    private static Vector2 _solvedWorld;

    /// <summary>
    /// The newest reading: the cursor height minus the blended ground there, in world height, up being negative.
    /// 0, the ground, when there has been no reading in this area or the setting is off.
    /// </summary>
    internal static float GroundOffset => _groundOffset ?? 0f;

    /// <summary>Whether GroundOffset comes from a reading in this area rather than from the default.</summary>
    internal static bool HasReading => _groundOffset.HasValue;

    /// <summary>Whether Bugs > Aim at the game's cursor height was off at the last Observe.</summary>
    internal static bool SwitchedOff => _switchedOff;

    /// <summary>
    /// Takes a reading if this frame allows one. Once a frame, at a dig site. With aimAtCursorHeight off, drops the
    /// reading so GroundOffset is the ground. See CursorHeight.
    /// </summary>
    internal static void Observe(GameController gc, bool aimAtCursorHeight)
    {
        _switchedOff = !aimAtCursorHeight;

        if (_switchedOff)
        {
            _groundOffset = null;
            _solvedPixel = default;
            _solvedWorld = default;

            return;
        }

        var area = Safe.Read(gc, static g => g.Area.CurrentArea.Hash, 0u);

        if (area != _area)
        {
            _area = area;
            _groundOffset = null;
            _solvedPixel = default;
            _solvedWorld = default;
        }

        var pixel = Safe.Read(gc, static g => new Vector2(g.IngameState.MousePosX, g.IngameState.MousePosY),
            Vector2.Zero);
        var world = Safe.Read(gc, static g =>
        {
            var at = g.IngameState.ServerData.WorldMousePosition;

            return new Vector2(at.X, at.Y);
        }, Vector2.Zero);
        var still = pixel == _previousPixel && world == _previousWorld;

        _previousPixel = pixel;
        _previousWorld = world;

        if (!still || pixel == Vector2.Zero || world == Vector2.Zero)
            return;

        // Already read at this cursor position, and nothing has changed since.
        if (pixel == _solvedPixel && world == _solvedWorld)
            return;

        var data = Safe.Read(gc, static g => g.IngameState.Data, null);
        var camera = Safe.Read(gc, static g => g.IngameState.Camera, null);
        var view = camera == null ? null : Safe.Read(camera, static c => c.Snapshot, null);

        if (data == null || view == null)
            return;

        var ground = Placement.BlendedHeight(data, world / Detonator.GridToWorld);

        if (float.IsNaN(ground))
            return;

        var (height, miss) = Safe.Read(() => Placement.SolveCursorHeight(view.WorldToScreen, world, pixel, ground),
            (float.NaN, float.NaN));

        _solvedPixel = pixel;
        _solvedWorld = world;

        if (float.IsNaN(height) || miss > PickMissPx || height - ground > BelowGroundTolerance)
            return;

        _groundOffset = height - ground;
    }
}
