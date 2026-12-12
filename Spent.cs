using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace AutoExpedition;

/// <summary>
/// Where a frame goes, measured rather than reasoned about.
///
/// **A plugin reported at eighty per cent of the host's time is a number with no second half.**
/// ExileCore2 times the whole of Render and nothing inside it, so the only thing that can be said
/// from its figure is that this plugin is the expensive one - which leaves a dozen candidates and
/// no way to order them. Every attempt to rank them by reading is a guess, and the drawing here is
/// full of things that are cheap per item and run over tens of thousands of items.
///
/// So each stage is timed where it runs, and the dump prints the table. One frame says nothing -
/// a solve lands in one of them and a garbage collection in another - so what is kept is the total
/// over a window of frames and the worst single frame in it, which are the two figures that
/// separate "this is always slow" from "this occasionally stalls".
///
/// **Cheap enough to leave on.** A Stopwatch timestamp is a few nanoseconds against stages measured
/// in hundreds of microseconds, and the alternative - a switch nobody turns on until something is
/// already wrong - means the measurement never exists for the frame that caused the complaint.
/// </summary>
internal static class Spent
{
    /// <summary>How many frames a window covers before the figures start again.</summary>
    private const int Window = 240;

    /// <summary>
    /// The stage that contains the others, so the table can say what they do not account for.
    ///
    /// A parent and its children in one list is only readable if the difference is stated: the
    /// children are named without a dot and the parent with one, which is the same rule the stage
    /// names already follow.
    /// </summary>
    private const string Whole = "Overlay.Draw";

    /// <summary>
    /// The other entry point, timed whole beside its parts.
    ///
    /// **ExileCore2 lists this plugin twice and only one of them was ever measured.** Render is
    /// what draws; Tick is the once-a-frame work behind it - the scan, the pricing, the polling,
    /// the saving - and every stage timed until now was inside Render. A host reporting an average
    /// this plugin's own table could not account for is the signature of a whole entry point going
    /// unwatched.
    /// </summary>
    private const string Other = "Tick";

    /// <summary>
    /// The stages that run OUTSIDE the whole, so the untimed figure does not subtract them from it.
    ///
    /// Named rather than pattern-matched. The first version took anything with a dot in its name to
    /// be outside, which is how Minimap.Draw - squarely inside - came off the total and overstated
    /// the gap by three quarters of a millisecond. A list is checkable against the call sites; a
    /// rule about punctuation is not.
    /// </summary>
    private static readonly HashSet<string> Outside = new(StringComparer.Ordinal)
    {
        "Catalogue.Draw", "Options.Draw", "Landed.Observe", "Panels.Covered", "Cleared.Observe", "Panels.ClearOfPanels",

        // Inside Reachable, which is itself inside the whole - so counting them again would take
        // them off the total twice. A stage with a slash in it is a part of the stage before it.
        "Ready/Pointed", "Ready/Owed", "Ready/Blocked", "Reachable/Ready", "Forbidden/Gather",
        "Scan.Tick/Sweep", "Scan.Tick/Keep", "Scan.Tick/Refresh", "Blocked/Furnished", "Blocked/Covered",
        "Banners/Follow", "Banners/Reads", "Banners/Search",



        // Inside the sweep, which is inside Scan.Tick. Timed per entity, so their call counts say
        // how many entities took each branch as well as what each branch costs.
        "Sweep/GridPos", "Sweep/Metadata", "Sweep/Correct", "Sweep/Sockets", "Sweep/Classify",
        "Sweep/Filter",

        // Called from everywhere, so its time is already inside whichever stage called it. Counted
        // as its own line to say how much of the frame goes on one reading of the game, and left
        // out of the sum for the same reason the others here are.
        "Detonator.PlacedExplosiveGridPositions", "Remnants/Labels", "Remnants/Unpriced", "Remnants/Anchor",
        "Remnants/Take", "Readout/MeasureText", "Status/Paint", "Status/ToggleRect",

        // The rest of the parts of Remnants. Advice and Waves were missing from this list while
        // being timed, so the untimed figure had them subtracted twice - a fifth of a millisecond
        // over a window, which is small enough to have gone unnoticed and wrong all the same.
        "Remnants/Advice", "Remnants/Waves", "Remnants/Button", "Remnants/Rewards",

        // Inside Ready/Owed, which is inside Reachable/Ready.
        "Owed/Selection", "Owed/Rates",
    };

    private static readonly Dictionary<string, Tally> Stages = new(StringComparer.Ordinal);

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static int _frames;

    private sealed class Tally
    {
        public double Total;
        public long Bytes;
        public double Worst;
        public int Hits;
        public long LastBytes;
        public double LastTotal;
        public double LastWorst;
        public int LastHits;

        /// <summary>ExileCore2 element-path messages logged while the stage was open. See MissingElementMessages.</summary>
        public long Missing;

        public long LastMissing;
    }

    /// <summary>
    /// Times one stage. Dispose ends it, so a stage is a using statement and cannot be left open.
    /// </summary>
    public static Timer On(string stage) => new(stage);

    internal readonly struct Timer : IDisposable
    {
        private readonly string _stage;
        private readonly long _from;
        private readonly long _had;
        private readonly long _missingBefore;

        public Timer(string stage)
        {
            _stage = stage;

            // Read before the clock and the allocation count start, so the probe is not part of what it measures.
            _missingBefore = MissingElementMessages.Total();
            _had = GC.GetAllocatedBytesForCurrentThread();
            _from = Clock.ElapsedTicks;
        }

        public void Dispose()
        {
            var took = (Clock.ElapsedTicks - _from) * 1000d / Stopwatch.Frequency;

            // **What a stage allocates, beside what it costs.** A stage that is slow because it is
            // doing arithmetic and one that is slow because it is building throwaway strings look
            // identical in a column of milliseconds, and they want opposite fixes. They are told
            // apart here: the matcher that took a rule apart on every query read 24 microseconds an
            // entity and several hundred bytes with it, and the bytes are what named the cause.
            var grew = GC.GetAllocatedBytesForCurrentThread() - _had;

            // Never negative: Refresh can drop a message that has expired, which lowers the total.
            var missing = Math.Max(0L, MissingElementMessages.Total() - _missingBefore);

            lock (Stages)
            {
                if (!Stages.TryGetValue(_stage, out var tally))
                {
                    tally = new Tally();
                    Stages[_stage] = tally;
                }

                tally.Total += took;
                tally.Bytes += grew;
                tally.Hits++;
                tally.Missing += missing;

                if (took >= SlowStageMs && _slowThisFrame.Count < SlowStagesKept)
                    _slowThisFrame.Add((_stage, took));

                if (took > tally.Worst)
                    tally.Worst = took;
            }
        }
    }

    /// <summary>
    /// Closes a frame. Called once per Render, and rolls the window over when it is full.
    ///
    /// The window is rolled rather than decayed so the figures are a straight sum over a known
    /// number of frames: an average with a decay constant in it is a number nobody can check
    /// against a stopwatch.
    /// </summary>
    /// <summary>
    /// Starts the window and every running total again.
    ///
    /// **A measurement run should measure what it caused.** The pause figure, the collection
    /// counts, the allocation totals and the leaf counts all run from when the plugin loaded, so a
    /// change tested by pressing the reset button and then dumping was being read against
    /// everything that happened before the press - including the area that was walked through to
    /// get somewhere worth testing. See Caches.Clear.
    /// </summary>
    public static void Forget()
    {
        lock (Stages)
        {
            Stages.Clear();
            _frames = 0;
            Framed = 0;
            Paused = 0d;
            Widest = 0d;
            Over20 = 0;
            Over50 = 0;
            _widest = 0d;
            _over20 = 0;
            _over50 = 0;
            _lastFrame = 0L;
            Collected = (0, 0, 0);
            Allocated = (0L, 0L, 0L);
            _mine = GC.GetAllocatedBytesForCurrentThread();
            _paused = GC.GetTotalPauseDuration();
            _allocated = GC.GetTotalAllocatedBytes(false);
            _counted = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        }

        LeafCalls.Forget();
    }

    /// <summary>
    /// One long gap between two frames, with what the process was doing across it. See LongGaps.
    /// </summary>
    /// <param name="When">When the gap ended, local time.</param>
    /// <param name="Ms">How long the gap was.</param>
    /// <param name="CollectingMs">How much of it the runtime spent paused for garbage collection.</param>
    /// <param name="Collections">Collections of each generation that happened inside it.</param>
    /// <param name="Solving">Solver workers running when it ended. See Planning.WorkersRunning.</param>
    /// <param name="Enumerating">Whether an opening enumeration was in progress when it ended.</param>
    /// <param name="PoolThreads">Thread pool threads when it ended.</param>
    /// <param name="PoolQueued">Work items waiting for a pool thread when it ended.</param>
    /// <param name="AllocatedKb">What the whole process allocated inside it.</param>
    /// <param name="Slow">Timed stages that took over SlowStageMs inside it, outermost first as they closed last.</param>
    /// <param name="OutOfFocus">Whether the game window was seen out of the foreground during it, when the host
    /// does not draw at all.</param>
    /// <param name="AreaChanged">Whether the area changed during it, which is a loading screen.</param>
    /// <param name="Jobs">The background jobs running when it ended, by name. See BackgroundWork.RunningJobs.</param>
    /// <param name="HostStages">The host's own timings that were longest when the gap ended: every plugin's Tick and
    /// Render and the host's stages. See HostStagesSaid.</param>
    /// <param name="HostStagesNext">The same, a frame later. See HostStagesSaid.</param>
    internal readonly record struct LongGap(DateTime When, double Ms, double CollectingMs,
        (int Gen0, int Gen1, int Gen2) Collections, int Solving, bool Enumerating, int PoolThreads, long PoolQueued,
        long AllocatedKb, string Slow, bool OutOfFocus, bool AreaChanged, string Jobs, string LastCollection,
        string HostStages = "", string HostStagesNext = "", string Memory = "");

    /// <summary>
    /// The system's memory and this process's own at the moment a long gap ended: physical memory available and in use,
    /// the commit charge against its limit, and the process's private bytes. Whether long gaps come when memory is
    /// short is the question it answers: the overlay waited in Present for most of them, with the system at 86% of its
    /// commit limit (2026-10-12 01:47), and memory pressure is one possible reason, not a shown one. See LongGap.
    /// </summary>
    private static string MemorySaid()
    {
        try
        {
            var status = new MemoryStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>() };

            if (!GlobalMemoryStatusEx(ref status))
                return "memory unreadable";

            var privateMb = Process.GetCurrentProcess().PrivateMemorySize64 / 1048576d;

            return $"memory: {status.AvailablePhysical / 1073741824d:N1}GB of {status.TotalPhysical / 1073741824d:N1}GB available " +
                   $"({status.MemoryLoad}% in use), commit {(status.TotalPageFile - status.AvailablePageFile) / 1073741824d:N1} of " +
                   $"{status.TotalPageFile / 1073741824d:N1}GB, this process {privateMb:N0}MB private";
        }
        catch (Exception e)
        {
            return $"memory unreadable ({e.GetType().Name})";
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    /// <summary>
    /// The host's timings that were longest on their last frame, by name, longest first: ExileCore2 times every plugin's
    /// Tick and Render, and its own stages, as DebugInformation in Core.DebugInformations, each with its last frame's
    /// time as Tick. On a long gap this names who had the time - a plugin, the host, or nobody it times.
    ///
    /// **Read twice: when the gap is seen, and a frame later.** Plugins run in turn and this one runs early, so when it
    /// sees a gap some plugins' last frame is the stalled one and others' is the frame before it.
    /// </summary>
    private static string HostStagesSaid()
    {
        try
        {
            var all = (ExileCore2.Core.DebugInformations?.ToArray() ?? []).Where(d => d != null).ToList();

            // **The host's sums apart, and area-change timings left out.** A sum - Total, Core, All plugins - and an
            // "[A]" timing, which is the last area change and not this frame, took places in the six named: a 585ms gap
            // named ReAgent at 308ms of an All plugins 1,065ms and nobody for the rest (dump 2026-10-12 01:20:39).
            var sums = all.Where(d => HostSums.Contains(d.Name)).Select(d => $"{d.Name} {d.Tick:N0}ms").ToList();
            var longest = all
                .Where(d => !HostSums.Contains(d.Name) && !(d.Name ?? "").EndsWith("[A]", StringComparison.Ordinal) &&
                            d.Tick >= HostStageShownMs)
                .OrderByDescending(d => d.Tick)
                .Take(HostStagesShown)
                .Select(d => $"{d.Name} {d.Tick:N0}ms")
                .ToList();

            return (longest.Count > 0 ? string.Join(", ", longest) : $"no host timing over {HostStageShownMs:N0}ms") +
                   (sums.Count > 0 ? $" (sums: {string.Join(", ", sums)})" : "");
        }
        catch (Exception e)
        {
            return $"host timings unreadable ({e.GetType().Name})";
        }
    }

    /// <summary>The shortest of the host's timings named on a long gap, and how many. Chosen.</summary>
    private const double HostStageShownMs = 5d;

    private const int HostStagesShown = 8;

    /// <summary>The host's timings that sum others, named apart from them. See HostStagesSaid.</summary>
    private static readonly HashSet<string> HostSums = new(StringComparer.Ordinal) { "Total", "Core", "All plugins" };

    /// <summary>Whether the last long gap still wants the host's timings of the frame after it. See HostStagesSaid.</summary>
    private static bool _hostStagesNextWanted;

    /// <summary>
    /// The most recent gen0 or gen1 collection as the runtime reports it: which generation, how long it stopped
    /// the process, how much survived it and was promoted, and what gen1 held after it - with how many routes the
    /// kept router holds. A long gen1 pause is paid in proportion to what survives, not to what is allocated,
    /// so this says whether a pause came from garbage or from something being kept. For LongGap.
    /// </summary>
    private static string LastEphemeralCollection()
    {
        try
        {
            var info = GC.GetGCMemoryInfo(GCKind.Ephemeral);
            var pause = info.PauseDurations.Length > 0 ? info.PauseDurations[0].TotalMilliseconds : 0d;
            var gen1After = info.GenerationInfo.Length > 1 ? info.GenerationInfo[1].SizeAfterBytes : 0L;

            return $"last ephemeral collection #{info.Index} gen{info.Generation} paused {pause:N0}ms, promoted " +
                   $"{info.PromotedBytes / 1048576d:N0}MB, gen1 {gen1After / 1048576d:N0}MB after, heap " +
                   $"{info.HeapSizeBytes / 1048576d:N0}MB; router holds {Terrain.KeptRouter?.Paths ?? 0:N0} paths";
        }
        catch (Exception e)
        {
            return $"last ephemeral collection unreadable ({e.GetType().Name})";
        }
    }

    /// <summary>
    /// Starts polling whether the game window is in the foreground, every 200ms on a timer thread.
    ///
    /// **Polled apart from the frames, because the host stops drawing while the game is in the background** - so
    /// the frame after a gap always finds it in front again, and a gap spent tabbed out read exactly like a
    /// freeze. Measured: a 19,587ms gap with nothing running, taken while the dump's reader was typing elsewhere.
    /// </summary>
    public static void WatchFocus(Func<bool> isForeground)
    {
        _isForeground = isForeground;
        _focusTimer ??= new System.Threading.Timer(_ =>
        {
            try
            {
                if (_isForeground != null && !_isForeground())
                    System.Threading.Interlocked.Exchange(ref _lastOutOfFocusTicks, DateTime.UtcNow.Ticks);
            }
            catch
            {
                // A focus reading that fails says nothing about focus; the gap is simply not marked.
            }
        }, null, 200, 200);
    }

    /// <summary>Notes an area change, so a gap spanning a loading screen can say so. See LongGap.AreaChanged.</summary>
    public static void AreaChanged() =>
        System.Threading.Interlocked.Exchange(ref _lastAreaChangeTicks, DateTime.UtcNow.Ticks);

    private static Func<bool> _isForeground;

    private static System.Threading.Timer _focusTimer;

    private static long _lastOutOfFocusTicks;

    private static long _lastAreaChangeTicks;

    /// <summary>
    /// Every gap between two frames longer than LongGapMs this session, most recent last, capped at LongGapsKept.
    ///
    /// **The frame table only covers the last 240 frames**, so a freeze was caught only if the dump was taken
    /// within a few seconds of it - and when it was caught, the table could say that no stage was open across it
    /// but not what the process was doing instead. Read at each frame are the collection count, the pause total
    /// and the allocation total, which are counters the runtime keeps anyway, so the cost is a few reads a frame.
    /// </summary>
    public static IReadOnlyList<LongGap> LongGaps
    {
        get
        {
            lock (_longGaps)
                return [.._longGaps];
        }
    }

    private static readonly List<LongGap> _longGaps = [];

    private const double LongGapMs = 250d;

    /// <summary>A stage this slow inside one frame is named on a long gap. See LongGap.Slow.</summary>
    private const double SlowStageMs = 50d;

    private const int SlowStagesKept = 12;

    /// <summary>Stages over SlowStageMs since the last frame, written under the Stages lock.</summary>
    private static readonly List<(string Stage, double Ms)> _slowThisFrame = [];

    private const int LongGapsKept = 30;

    private static TimeSpan _pausedAtLastFrame = GC.GetTotalPauseDuration();

    private static long _allocatedAtLastFrame = GC.GetTotalAllocatedBytes(false);

    private static (int Gen0, int Gen1, int Gen2) _collectionsAtLastFrame =
        (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

    /// <summary>Whether a moment, in UTC ticks, fell inside the gap that has just ended, give or take a poll.</summary>
    private static bool WithinGap(long ticks, double gapMs) =>
        ticks > 0 && (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalMilliseconds <= gapMs + 250d;

    private static string SlowStagesThisFrame()
    {
        lock (Stages)
        {
            if (_slowThisFrame.Count == 0)
                return "no timed stage over 50ms";

            var said = new List<string>();

            for (var i = _slowThisFrame.Count - 1; i >= 0; i--)
                said.Add($"{_slowThisFrame[i].Stage} {_slowThisFrame[i].Ms:N0}ms");

            return string.Join(", ", said);
        }
    }

    public static void Frame()
    {
        // Here because Frame runs between Render and the next Tick, with no stage open. See MissingElementMessages.
        MissingElementMessages.Refresh();

        if (_hostStagesNextWanted)
        {
            _hostStagesNextWanted = false;

            lock (_longGaps)
            {
                if (_longGaps.Count > 0)
                    _longGaps[^1] = _longGaps[^1] with { HostStagesNext = HostStagesSaid() };
            }
        }

        var pausedNow = GC.GetTotalPauseDuration();
        var allocatedNow = GC.GetTotalAllocatedBytes(false);
        var collectionsNow = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

        // **The frame itself, which is the only figure that can see a hang this plugin did not
        // cause.** Every stage measures code this plugin runs; a stop that lands in the host's loop,
        // or between Tick and Render, or in a collection nobody's stopwatch was open across, is
        // invisible to all of them - and the table then reports a worst frame of seven milliseconds
        // about a session with visible hangs in it.
        //
        // Wall time between one Render and the next. If this says a hundred milliseconds while the
        // stages sum to seven, the hang is real and is not in the stages.
        var ticked = Clock.ElapsedTicks;

        if (_lastFrame > 0L)
        {
            var apart = (ticked - _lastFrame) * 1000d / Stopwatch.Frequency;

            if (apart > _widest)
                _widest = apart;

            if (apart > LongGapMs)
            {
                var gap = new LongGap(DateTime.Now, apart, (pausedNow - _pausedAtLastFrame).TotalMilliseconds,
                    (collectionsNow.Item1 - _collectionsAtLastFrame.Gen0,
                        collectionsNow.Item2 - _collectionsAtLastFrame.Gen1,
                        collectionsNow.Item3 - _collectionsAtLastFrame.Gen2),
                    Planning.WorkersRunning, Openings.Generating, System.Threading.ThreadPool.ThreadCount,
                    System.Threading.ThreadPool.PendingWorkItemCount,
                    (allocatedNow - _allocatedAtLastFrame) / 1024,
                    SlowStagesThisFrame(),
                    WithinGap(System.Threading.Interlocked.Read(ref _lastOutOfFocusTicks), apart),
                    WithinGap(System.Threading.Interlocked.Read(ref _lastAreaChangeTicks), apart),
                    BackgroundWork.RunningJobs(),
                    LastEphemeralCollection(),
                    HostStagesSaid(),
                    Memory: MemorySaid());

                _hostStagesNextWanted = true;

                lock (_longGaps)
                {
                    if (_longGaps.Count >= LongGapsKept)
                        _longGaps.RemoveAt(0);

                    _longGaps.Add(gap);
                }
            }

            if (apart > 50d)
                _over50++;
            else if (apart > 20d)
                _over20++;
        }

        _lastFrame = ticked;

        lock (Stages)
            _slowThisFrame.Clear();

        _pausedAtLastFrame = pausedNow;
        _allocatedAtLastFrame = allocatedNow;
        _collectionsAtLastFrame = collectionsNow;

        lock (Stages)
        {
            if (++_frames < Window)
                return;

            foreach (var tally in Stages.Values)
            {
                tally.LastBytes = tally.Bytes;
                tally.Bytes = 0L;
                tally.LastTotal = tally.Total;
                tally.LastWorst = tally.Worst;
                tally.LastHits = tally.Hits;
                tally.Total = 0d;
                tally.Worst = 0d;
                tally.Hits = 0;
                tally.LastMissing = tally.Missing;
                tally.Missing = 0L;
            }

            var missingNow = MissingElementMessages.Total();

            MissingInWindow = Math.Max(0L, missingNow - _missingAtWindowStart);
            _missingAtWindowStart = missingNow;

            var now = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

            Collected = (now.Item1 - _counted.Gen0, now.Item2 - _counted.Gen1,
                now.Item3 - _counted.Gen2);
            _counted = now;

            var grew = GC.GetTotalAllocatedBytes(false);
            var ours = 0L;

            // LastBytes, not Bytes: the roll above has already moved the window's totals across
            // and zeroed the live ones, so reading Bytes here reported nought for every stage and
            // made this plugin look like it allocated nothing at all.
            foreach (var (stage, tally) in Stages)
                if (string.Equals(stage, Whole, StringComparison.Ordinal) ||
                    string.Equals(stage, Other, StringComparison.Ordinal))
                    ours += tally.LastBytes;

            // **The whole of this thread, beside the part of it inside a stage.**
            //
            // Three figures rather than two, because two could not tell apart the only two answers
            // that matter. A gap between the process and this plugin's stages is either work on
            // other threads - the host's, another plugin's - or work on THIS thread that no stage
            // has a stopwatch round, and the first says stop looking here while the second says
            // look harder. Frame runs once per Render, so this thread is the drawing thread.
            var mine = GC.GetAllocatedBytesForCurrentThread();

            Allocated = (grew - _allocated, ours, mine - _mine);
            _allocated = grew;
            _mine = mine;

            var stopped = GC.GetTotalPauseDuration();

            Paused = (stopped - _paused).TotalMilliseconds;
            _paused = stopped;

            LeafCalls.Rolled();

            Widest = _widest;
            Over20 = _over20;
            Over50 = _over50;
            _widest = 0d;
            _over20 = 0;
            _over50 = 0;

            Framed = _frames;
            _frames = 0;
        }
    }

    /// <summary>How many frames the reported window covered, or nought before the first one closed.</summary>
    public static int Framed { get; private set; }

    /// <summary>
    /// ExileCore2 element-path messages over the reported window, from any code: the stages' figures beside it say how
    /// many of them this plugin's stages caused. See MissingElementMessages.
    /// </summary>
    public static long MissingInWindow { get; private set; }

    private static long _missingAtWindowStart;

    /// <summary>
    /// Collections during the reported window, by generation.
    ///
    /// **Stages that are unrelated do not stall together.** A table where the drawing, the sweep and
    /// the banners each report a worst frame near thirty milliseconds is not three slow stages - it
    /// is the process stopping, and whichever stage held the stopwatch when it did wears the whole
    /// pause. Ranking stages by their worst frame is meaningless until that is ruled out, and the
    /// collection count is what rules it out: a window with no gen2 collection in it did not stop
    /// for one.
    /// </summary>
    public static (int Gen0, int Gen1, int Gen2) Collected { get; private set; }

    /// <summary>
    /// How many milliseconds of the window the process spent stopped for collection.
    ///
    /// **The count says how often, this says how long, and only the second one is the stall.** A
    /// window with twenty collections in it and two milliseconds of pause has not stalled; the same
    /// count with sixty milliseconds of pause has. Inferring one from the other is what the counts
    /// alone invited, and a thirty millisecond frame is either most of this figure or none of it -
    /// which settles whether to keep looking inside the plugin at all.
    /// </summary>
    public static double Paused { get; private set; }

    /// <summary>The longest gap between two Renders in the window, in milliseconds. See Frame.</summary>
    public static double Widest { get; private set; }

    /// <summary>How many frames in the window took over 20ms, and over 50ms. See Frame.</summary>
    public static int Over20 { get; private set; }

    /// <summary>See Over20.</summary>
    public static int Over50 { get; private set; }

    private static long _lastFrame;

    private static double _widest;

    private static int _over20;

    private static int _over50;

    /// <summary>
    /// What the whole process allocated over the window, against what this plugin's stages did.
    ///
    /// **A collection stops everything, so whose garbage caused it is the question.** This plugin
    /// shares a process with the host and every other plugin, and a pause measured here is a pause
    /// they all take - including the one whose drawing looks smooth. Reducing what this plugin
    /// allocates is only worth doing if this plugin is what the collections are for, and the stage
    /// bytes cannot say that on their own: they are a share of an unknown total.
    ///
    /// Not exact - the process figure counts every thread and the stages only count their own - so
    /// it is read as a proportion and not a subtraction.
    /// </summary>
    public static (long Process, long Ours, long Thread) Allocated { get; private set; }

    private static long _allocated = GC.GetTotalAllocatedBytes(false);

    private static long _mine = GC.GetAllocatedBytesForCurrentThread();

    private static TimeSpan _paused = GC.GetTotalPauseDuration();

    private static (int Gen0, int Gen1, int Gen2) _counted =
        (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

    /// <summary>
    /// The table, worst first.
    ///
    /// Per frame rather than per call, because the question is what a frame costs: a stage that
    /// runs once every sixty frames and takes a millisecond is a tenth of the cost of one that
    /// takes twenty microseconds every frame, and the per-call figure says the opposite.
    /// </summary>
    public static string Table()
    {
        var said = new StringBuilder();

        lock (Stages)
        {
            // **The window in progress when there is no closed one**, because a dump taken in the
            // first four seconds after a reload is exactly the dump somebody takes to find out why
            // the reload was needed. It refused to say anything at all then, which made the tool
            // useless at the one moment it was reached for.
            //
            // Said as partial, since a short window is a noisier one: a single stall lands in a
            // tenth of eighty frames and a fortieth of a full one.
            var closed = Framed > 0;
            var over = closed ? Framed : _frames;

            if (over == 0)
                return "  nothing measured yet - no frame has finished";

            said.AppendLine(closed
                ? $"  over the last {over} frames, worst stage first:"
                : $"  over {over} frames so far, worst stage first - a PARTIAL window, " +
                  $"{Window} is a whole one:");
            said.AppendLine(
                "    stage                         per frame    worst      calls   bytes/frame");

            // **What the stages do not account for**, which is the figure that matters when a
            // whole is timed beside its parts. A parent measured at fifteen milliseconds whose
            // children come to three is not a slow child - it is twelve milliseconds of code
            // nobody has put a stopwatch round, and no ranking of the children can find it.
            var whole = 0d;
            var parts = 0d;

            foreach (var (stage, tally) in Stages)
            {
                if (string.Equals(stage, Whole, StringComparison.Ordinal) ||
                    string.Equals(stage, Other, StringComparison.Ordinal))
                    whole += closed ? tally.LastTotal : tally.Total;
                else if (!Outside.Contains(stage))
                    parts += closed ? tally.LastTotal : tally.Total;
            }

            if (whole > 0d)
            {
                said.AppendLine($"    {"(Draw and Tick, untimed)",-28} " +
                                $"{Math.Max(0d, whole - parts) / over,8:0.000}ms " +
                                $"{"-",8} {"-",8} {"-",13}");
            }

            var order = new List<KeyValuePair<string, Tally>>(Stages);

            order.Sort((a, b) => (closed ? b.Value.LastTotal : b.Value.Total)
                .CompareTo(closed ? a.Value.LastTotal : a.Value.Total));

            foreach (var (stage, tally) in order)
            {
                var total = closed ? tally.LastTotal : tally.Total;
                var worst = closed ? tally.LastWorst : tally.Worst;
                var hits = closed ? tally.LastHits : tally.Hits;

                if (hits == 0)
                    continue;

                var bytes = closed ? tally.LastBytes : tally.Bytes;

                said.AppendLine($"    {stage,-28} {total / over,8:0.000}ms " +
                                $"{worst,8:0.000}ms {hits,8:N0} {bytes / over,13:N0}");
            }

            MissingElementsByStage(said, closed, over);
        }

        return said.ToString();
    }

    /// <summary>
    /// The stages that caused ExileCore2's "Element with index: N not found. Indices: .." messages over the window.
    ///
    /// A stage counts the messages of every stage inside it, so the culprit is the most deeply nested stage with a
    /// count: Tick and Render contain everything, and a count on one of them with none below it means the read is in
    /// the part of it that has no stage of its own. Tick and Render together falling short of the window's total means
    /// the rest came from outside this plugin's stages - another plugin, or ExileCore2 itself.
    /// </summary>
    private static void MissingElementsByStage(StringBuilder said, bool closed, int over)
    {
        var inStages = new List<(string Stage, long Missing)>();

        foreach (var (stage, tally) in Stages)
        {
            var missing = closed ? tally.LastMissing : tally.Missing;

            if (missing > 0L)
                inStages.Add((stage, missing));
        }

        inStages.Sort((a, b) => b.Missing.CompareTo(a.Missing));

        said.AppendLine();
        said.AppendLine($"  ExileCore2 element-path messages (\"Element with index: N not found. Indices: ..\"): " +
                        (closed ? $"{MissingInWindow:N0} over the window, " : "") +
                        $"{inStages.Count} stage(s) of this plugin caused some; a stage counts those of the stages inside it:");

        foreach (var (stage, missing) in inStages)
            said.AppendLine($"    {stage,-28} {missing,8:N0}  ({(double)missing / over:0.##} a frame)");

        said.AppendLine("  the messages, with ExileCore2's own repeat counts:");
        said.AppendLine(MissingElementMessages.Said());
    }
}
