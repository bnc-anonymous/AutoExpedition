namespace AutoExpedition;

/// <summary>
/// Every offset this plugin reads the client's memory at, and how to repair them after a patch.
///
/// ExileCore2 states none of them. Both shipped assemblies are protected, so ILSpy returns a
/// different nonsense `FieldOffset` for the same field on every run and the runtime refuses to load
/// the structs at all - `Marshal.OffsetOf` cannot ask either. They are ours to maintain, and each one
/// names the instruction it was read from so it can be checked again later.
///
/// ## Repairing them
///
/// **Start from an anchor, never from the addresses below.** A patch moves the code as well as the
/// data, so an address here says where a number came from, not where to look next time.
///
/// ### 1. Notice
///
/// **The plugin says so itself.** `Terrain.Trusted` checks the routing grid against what a real one
/// has to be - a sane size, enough bytes for it, the detonator's own cell inside it, and not almost
/// entirely blocked - and a grid that fails any of those raises "Offsets are broken" in red, naming
/// the check that failed. `Planning.Start` then refuses to solve at all.
///
/// That refusal is deliberate and is the whole point: planning from a straight-line stand-in for the
/// game's placement rule draws exactly as confidently on screen and quietly produces worse chains,
/// so there is nothing to notice. A plugin that stops is a bug report; one that carries on is not.
///
/// To check without waiting to be told, stand at a dig site with the placement circle up and press
/// the **Dump key** (Debug settings), which writes a `site_*.txt` into the plugin's `dumps` folder.
/// In it:
///
/// <code>
/// volumes N ...     a count for each stage of the tile walk. The first stage reading nought names
///                   the offset that moved, which makes this the most useful check here.
/// engine-search     "the search has not run" means the A* node array is not where it was.
/// </code>
///
/// On screen, every spot drawn green means the routing grid is not being read at all.
///
/// ### 2. Confirm it is these and not an unhandled case
///
/// Run **Sweep the boundary and check it against the game** (Debug settings) before changing
/// anything. It walks the cursor over the ground and compares the game's own verdict against ours.
/// The rule is validated at 2,117 spots with none disagreeing, so disagreements in quantity mean
/// something read here has moved; a handful means a case never handled, which is different work.
///
/// ### 3. Recover from an anchor
///
/// Find something distinctive a patch will not rename, then read the offsets off the code that uses
/// it:
///
/// <code>
/// B8 0C 97 00 00             mov eax, 0x970C   the route builder: exactly two in .text, both in it
/// 44100.0                    float in .rdata   the leash test in the cursor-action dispatcher,
///                                              whose mode 1 calls SetPlacement
/// 17.94                      float in .rdata   the pole spacing, read by the route builder
/// 0xB21642C9                 dword literal     every divide by 23
/// 1.4142099618911743         float literal     the A* diagonal cost, so the router and its nodes
/// 0xCBF29CE484222325         qword literal     FNV-1a, so the table that resolves a component
/// </code>
///
/// How the chain was found in the 1.0 client (2026-12-11): the 44100.0 float has one reader, a
/// `comiss` in the dispatcher at `0x1405515A0`. Its mode 1 calls SetPlacement at `0x1419D5160`, which
/// calls the route builder at `0x1422FBC00` with the session `[[this + 0x48] + 0x2270]` and the grid
/// `[this + 0x1A8] + 0x38`. The route builder calls the terrain getter through the session's vtable,
/// the tag test at `0x1421A83B0`, the A* at `0x1421731A0` and the line test at `0x14217FE40`. The tag
/// test gives the tile offsets and calls the resolver at `0x141997A40` and the rectangle test at
/// `0x1420F7900`; the resolver calls the table lookup at `0x1401D37A0`.
///
/// Up to the 28 September 2026 client the anchor was the utf-16 string `expedition_no_placement`,
/// which the client hashed at load into a global. The 1.0 client holds neither the string nor the
/// global: the hash is compiled in, which is why the `mov eax, 0x970C` above is the anchor now.
///
/// Use `.pdata` for function bounds: every non-leaf function has an entry, so the function containing
/// an address is a lookup rather than a guess. Cross-reference by scanning bytes rather than
/// disassembling forwards - a linear sweep of a 48 MB `.text` desynchronises on the first data island
/// and then finds nothing at all. The session's vtables were found by the constructors that store
/// them, since game classes carry no RTTI.
///
/// ### 4. Two traps
///
/// **A module-relative address is not a file address.** VolumeDescriptor is relative to the image
/// base and must be added to `Memory.AddressOfProcess`. Using the address a disassembler prints
/// matches nothing, for every type, and looks exactly like the field not existing.
///
/// **A failed lookup and a missing field read identically.** When the component resolver returned -1
/// for every type, that fitted both "the key is wrong" and "these types have no such component"
/// equally. Printing the table's own contents separated them - our key was in it. Print the
/// intermediate state instead of choosing between two explanations.
///
/// ### 5. Verify against the game
///
/// `Peek.Searched` reads the engine's own finished A* node array and compares its costs with ours
/// cell by cell, so a plausible guess cannot satisfy it. Then sweep the boundary again and expect no
/// disagreements, including inside any forbidden rectangle. A tagged-component count in the low
/// single figures out of a thousand instances is right; a large one means the filter is wrong rather
/// than the site unusual.
/// </summary>
internal static class Offsets
{
    // ---- the walk from the detonator element to the terrain ------------------------------------
    //
    // Every value in this file was re-read from the 1.0 client (PathOfExile.exe of 2026-12-11), and
    // the addresses cited are in that client. Where a value changed, its doc comment gives the value
    // before it, which was read from the client of 28 September 2026 or earlier.
    //
    // The route builder calls `[vtable + 0x1C8]` on its session at `0x1422FBCC5`. Both session vtables
    // that constructors store (`0x1435D70B0` at `0x140D33EF4`, `0x14391D7C8` at `0x1418BE895`) hold
    // `lea rax, [rcx + 0x940]; ret` in that slot and the next, and the constructor at `0x1418C09D5`
    // builds an object at `this + 0x940` - so the terrain sits at a fixed offset inside the session.

    /// <summary>
    /// ClientExpedition + this is the object holding the session. Read at `0x1419D53A6` in SetPlacement
    /// and at `0x1419D4C9C` in the explosion radius routine.
    /// </summary>
    public const int ExpeditionOwner = 0x48;

    /// <summary>
    /// That object + this is the session. Read at `0x1419D53B7` in SetPlacement and at `0x1419D4CAA` in
    /// the explosion radius routine. 0x20F0 before the 1.0 client.
    /// </summary>
    public const int OwnerSession = 0x2270;

    /// <summary>
    /// And the session + this is TerrainStruct. See VtableTerrain. 0x8D0 before the 1.0 client.
    /// </summary>
    public const int SessionTerrain = 0x940;

    /// <summary>
    /// The vtable slot that hands back the terrain, for confirming the walk by reading it. Called at
    /// `0x1422FBCC5` and three more times in the route builder. 0x1A0 before the 1.0 client.
    /// </summary>
    public const int VtableTerrain = 0x1C8;

    // ---- TerrainStruct -------------------------------------------------------------------------
    //
    // Indexed by the tag test at `0x1421A83B0`, which bounds-checks a point against these two times 23
    // and then indexes the tile array by `(y / 23) * wide + (x / 23)`. The layer fields are from the
    // cell read at `0x14217DCC0`. All six are unchanged in the 1.0 client.

    // Named as GameOffsets2 names them. Where ExileCore2 already has a word for something, this uses
    // that word rather than a better one: two names for one field is how two files come to disagree
    // about what a number means, and the cost of looking it up is paid once.

    /// <summary>Tiles across.</summary>
    public const int NumTileIndexCols = 0x18;

    /// <summary>Tiles down.</summary>
    public const int NumTileIndexRows = 0x20;

    /// <summary>The tile array, one TileBytes record per tile.</summary>
    public const int TileArray = 0x28;

    /// <summary>The first of the four terrain layer vectors. `0x14217DCC0` reads layer 0 here.</summary>
    public const int Layers = 0xD0;

    /// <summary>How far apart those four vectors sit.</summary>
    public const int LayerStride = 0x18;

    /// <summary>Bytes per packed row, two cells to a byte. `0x14217DCC0` divides x by 2.</summary>
    public const int BytesPerRow = 0x130;

    // ---- one tile ------------------------------------------------------------------------------
    //
    // ExileCore2's GameOffsets2.TileStructure declares Size = 56, which is TileBytes, and an
    // EntitiesList StdVector, which is the pair below - so this much is already named upstream.

    /// <summary>One tile record. 0x38 = 56.</summary>
    public const int TileBytes = 0x38;

    /// <summary>The tile's own object vector: begin.</summary>
    public const int TileObjectsFirst = 0x10;

    /// <summary>And end.</summary>
    public const int TileObjectsLast = 0x18;

    /// <summary>One entry in that vector.</summary>
    public const int ObjectEntryBytes = 0x10;

    /// <summary>
    /// The byte `0x1421A847C` orders the vector by, whose low seven bits under four are skipped.
    /// </summary>
    public const int ObjectEntryKind = 0x8;

    // ---- an object, its type, and its components -----------------------------------------------
    //
    // The resolver at `0x141997A40`: the instance is `[[entry] + 8]`, its type `[inst + 8]`, the type's
    // table `[type + 0x28] + 0x28`, and the component array `[inst + 0x10]` indexed by what the table
    // says. Unchanged in the 1.0 client.

    /// <summary>A pointer at +8 on both: entry to instance, and instance to type.</summary>
    public const int Inner = 0x8;

    /// <summary>The instance's component array, which the table's index selects from.</summary>
    public const int Components = 0x10;

    /// <summary>The type's registry, which holds the table.</summary>
    public const int TypeRegistry = 0x28;

    // ---- the table that turns a static type key into a component slot ---------------------------
    //
    // The lookup at `0x1401D37A0`, open-addressed: 16-byte entries of key then slot, an 8-byte side
    // table of tag then entry number, FNV-1a over the eight bytes of the key address folded by the
    // golden ratio. The constructor at `0x1417CC527` sets the shift byte of a new table to 0x3E,
    // which is four slots.

    /// <summary>The registry + this is the table.</summary>
    public const int TableAt = 0x28;

    /// <summary>The table's side table, eight bytes a slot: begin.</summary>
    public const int TableSlots = 0x18;

    /// <summary>
    /// And end, so the slot count is `(end - begin) / 8`. `0x1401D38A7` computes it that way to wrap
    /// the probe. Before the 1.0 client the plugin read a slot count at this offset.
    /// </summary>
    public const int TableSlotsLast = 0x20;

    /// <summary>
    /// How far to shift the folded hash to index the slots. Read at `0x1401D385E`. 0x36 before the
    /// 1.0 client.
    /// </summary>
    public const int TableShift = 0x3E;

    // ---- the tagged volume component -------------------------------------------------------------
    //
    // `0x1421A84D1` compares the tag; `0x1420F7900` builds the rectangle from the size and the
    // owner's position, near edge taking size/2 truncated and the far edge the remainder. The 1.0
    // client moved the tag after the two sizes, and the position eight bytes on.

    /// <summary>
    /// The authored tag, as a word. See Volumes for the one this plugin looks for. Compared at
    /// `0x1421A84D1`. 0x40 before the 1.0 client.
    /// </summary>
    public const int VolumeTag = 0x48;

    /// <summary>
    /// The rectangle's width and height, in grid units. Read at `0x1420F7916` and `0x1420F7919`. 0x44
    /// and 0x48 before the 1.0 client.
    /// </summary>
    public const int VolumeWide = 0x40;

    public const int VolumeHigh = 0x44;

    /// <summary>The component's owner + this is where it is placed. Read at `0x1420F791D`.</summary>
    public const int OwnerPlaced = 0x98;

    /// <summary>
    /// And that + these is the position the rectangle is centred on. Read at `0x1420F7941` and
    /// `0x1420F792B`; the dispatcher's leash test at `0x140551650` reads the same pair off another
    /// object's `+0x98`. 0x444 and 0x448 before the 1.0 client.
    /// </summary>
    public const int PlacedX = 0x44C;

    public const int PlacedY = 0x450;

    // ---- the coarse routing grid -----------------------------------------------------------------
    //
    // The grid the A* at `0x1421731A0` searches. Layout from the route builder at `0x1422FBD3E` and the
    // A* at `0x14217353A`: width and height as words at +0 and +2, its origin tile at +4 and +6, the
    // connectivity masks at +8. SetPlacement reads the two offsets below at `0x1419D539B`. All
    // unchanged in the 1.0 client. Of the two, the patch of 2026-12-23 moved ExpeditionRouting.

    /// <summary>
    /// ClientExpedition + this is the object the routing grid hangs off. Read at `0x1419EF4CB` in
    /// SetPlacement in the client of 2026-12-23; 0x1A8 before it.
    ///
    /// To find it by hand: the ClientExpedition constructor stores it at `0x1419EE415`, taking it from the
    /// session's object list as the entry whose word at +8 is 0x86A.
    ///
    /// **The grid is sized to the encounter, not to the map**, which is why it carries an origin
    /// tile at all: one Grand site read 121 x 121 coarse cells on a map 2300 grid across. Anything
    /// that checks it by comparing its dimensions with the area's is wrong.
    /// </summary>
    public const int ExpeditionRouting = 0x228;

    /// <summary>And that object + this is the grid.</summary>
    public const int RoutingGrid = 0x38;

    /// <summary>
    /// The grid + this is the A* node array, eight bytes a cell, which survives the search. The A*
    /// sizes it to the mask array and fills it at `0x14217327E`.
    ///
    /// The same number as RoutingGrid and a different structure, which is exactly the coincidence
    /// that made two files disagree about what Stride meant. Named apart on purpose.
    /// </summary>
    public const int RoutingNodes = 0x38;

    // ---- constants read out of the client ----------------------------------------------------------

    /// <summary>
    /// The tag the route builder tests for, `expedition_no_placement` hashed.
    ///
    /// Not an offset, but the same kind of liability: a constant read out of the client that a patch
    /// could change. The 1.0 client loads it as an immediate, `mov eax, 0x970C`, at `0x1422FBCB5` and
    /// `0x1422FC334`, the two tag tests in the route builder.
    ///
    /// Before the 1.0 client it was computed at load from the utf-16 string and stored in a global at
    /// rva 0x047159B4, which read 0x970C at runtime. After the 28 September 2026 update that global
    /// read nothing (NOTES.md 8ad); the 1.0 client has neither the string nor the global, so there is
    /// nothing at runtime to read it from.
    /// </summary>
    public const ushort NoPlacementTag = 0x970C;

    /// <summary>
    /// The static type descriptor the resolver loads at `0x1419B279D` to find the volume component,
    /// relative to the image base: add Memory.AddressOfProcess, since the client is relocated and a
    /// file address matches nothing at all. 0x34D2E80 before the 28 September 2026 update, and
    /// 0x34D4AF0 from then until the 1.0 client, and 0x3A711D0 until the patch of 2026-12-23.
    /// </summary>
    public const long VolumeDescriptor = 0x143A9D1AC - 0x140000000;


    // ---- guards ------------------------------------------------------------------------------------

    /// <summary>Below this an address is not a pointer, it is a small number read by mistake.</summary>
    public const long Lowest = 0x10000;
}
