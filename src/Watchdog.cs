using System;
using System.Threading;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// Notices when the board stops answering: a timer on the UI thread beats every quarter of a second, a background thread
/// watches the beats. When they stop for more than 2 seconds it writes to error.log how long the board hung, what it was
/// doing then (the step named with <see cref="Step"/> around the heavy work: a rebuild, a save, a check of the folder …)
/// and how full the system's memory was – so the next freeze can be told apart from another program's (on 2026-10-30
/// Unity filled the memory and froze everything).
/// </summary>
/// <summary>
/// Start-up timing: the board doesn't answer until start-up is through, and the watchdog only sees that as one long
/// hang. Each <see cref="Mark"/> names the part done since the last one; <see cref="Done"/> writes the parts to error.log
/// when they took more than 1.5 s in all (each part is named while it runs, so a hang inside one says which).
/// </summary>
sealed class StartLaps
{
    readonly System.Diagnostics.Stopwatch _all = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Text.StringBuilder _parts = new();
    long _last;
    bool _done;

    public void Mark(string part)
    {
        long now = _all.ElapsedMilliseconds;
        if (now - _last >= 50) _parts.Append(_parts.Length > 0 ? ", " : "").Append(part).Append(' ').Append(now - _last).Append(" ms");
        _last = now;
    }

    /// <summary>Called twice: at the first frame (the start-up proper) and after the work put off until the board is idle.</summary>
    public void Done(string part)
    {
        Mark(part);
        if (_all.ElapsedMilliseconds >= 1500 && _parts.Length > 0)
            Log.Error($"start-up{(_done ? " (until idle)" : "")}: {_all.ElapsedMilliseconds} ms – {_parts}");
        _done = true;
        _parts.Clear();
        _last = _all.ElapsedMilliseconds;
    }
}

/// <summary>
/// Timing of named parts while the app starts (<see cref="On"/> until it is idle): a part over 250 ms goes to error.log, so
/// a slow start says which part is slow. Costs nothing after start-up.
/// </summary>
static class Perf
{
    public static volatile bool On = true;

    public static Part Time(string what) => new(On ? what : null);

    public readonly struct Part : IDisposable
    {
        readonly string? _what;
        readonly long _from;
        public Part(string? what) { _what = what; _from = what != null ? Environment.TickCount64 : 0; }
        public void Dispose()
        {
            if (_what == null) return;
            long ms = Environment.TickCount64 - _from;
            if (ms >= 250) Log.Error($"perf: {_what} {ms} ms");
        }
    }
}

static class Watchdog
{
    static long _beat = Environment.TickCount64;
    static volatile string _doing = "";

    public static void Start(Dispatcher ui)
    {
        var beat = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromMilliseconds(250) };
        beat.Tick += (_, _) => Interlocked.Exchange(ref _beat, Environment.TickCount64);
        beat.Start();
        // what the UI thread runs right now (a queued call or a timer's tick), so a hang outside the named steps still says where
        ui.Hooks.OperationStarted += (_, e) => _op = e.Operation;
        ui.Hooks.OperationCompleted += (_, e) => { if (ReferenceEquals(_op, e.Operation)) _op = null; };
        ui.Hooks.OperationAborted += (_, e) => { if (ReferenceEquals(_op, e.Operation)) _op = null; };
        new Thread(Watch) { IsBackground = true, Name = "TaskWall watchdog", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>Names what the UI thread does until the returned scope ends (it's then what it was before).</summary>
    public static Scope Step(string what)
    {
        var before = _doing;
        _doing = what;
        return new Scope(before);
    }

    public readonly struct Scope : IDisposable
    {
        readonly string _before;
        public Scope(string before) => _before = before;
        public void Dispose() => _doing = _before;
    }

    static void Watch()
    {
        bool hung = false, longReported = false;
        long hungSince = 0;
        string during = "";
        long last = Environment.TickCount64;
        while (true)
        {
            Thread.Sleep(500);
            long now = Environment.TickCount64;
            // the computer slept (or everything stalled, this thread too): not the board's hang – start counting again
            if (now - last > 5000) { Interlocked.Exchange(ref _beat, now); hung = false; last = now; continue; }
            last = now;
            long quiet = now - Interlocked.Read(ref _beat);
            if (!hung && quiet > 2000)
            {
                hung = true;
                longReported = false;
                hungSince = Interlocked.Read(ref _beat);
                during = _doing.Length > 0 ? _doing : Describe(_op);
            }
            else if (hung && quiet > 10000 && !longReported)
            {
                // written now as well: a board that never comes back (killed by hand) still leaves a trace
                longReported = true;
                Log.Error($"hang: the board hasn't answered for {quiet / 1000.0:0} s – {What(during)}; {Memory()}");
            }
            else if (hung && quiet < 1000)
            {
                hung = false;
                Log.Error($"hang: the board didn't answer for {(now - hungSince) / 1000.0:0.0} s – {What(during)}; {Memory()}");
            }
        }
    }

    static string What(string during) => during.Length > 0 ? "during: " + during : "outside the named steps and queued calls (a window message: input, layout, painting)";

    static volatile DispatcherOperation? _op;

    /// <summary>
    /// The method a queued call runs, as "Type.Method"; for a timer's tick the handlers of its Tick (a timer's own call is
    /// only "DispatcherTimer.FireTick"). Read on the watchdog's thread through reflection – best effort, never throws.
    /// </summary>
    static string Describe(DispatcherOperation? op)
    {
        try
        {
            if (op == null) return "";
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            if (op.GetType().GetField("_method", flags)?.GetValue(op) is not Delegate method) return "a queued call";
            // a timer's tick is queued as a static lambda with the timer as its argument (older versions: the timer's own method)
            var timer = method.Target as DispatcherTimer ?? op.GetType().GetField("_args", flags)?.GetValue(op) as DispatcherTimer;
            if (timer != null
                &&typeof(DispatcherTimer).GetField("Tick", flags)?.GetValue(timer) is EventHandler tick)
                return "timer tick: " + string.Join(", ", Array.ConvertAll(tick.GetInvocationList(), Name)) + $" (every {timer.Interval.TotalMilliseconds:0} ms)";
            return "queued call: " + Name(method);
        }
        catch { return ""; }
    }

    static string Name(Delegate d) => (d.Method.DeclaringType?.FullName?.Replace("TaskWall.", "") ?? "?") + "." + d.Method.Name;

    static string Memory()
    {
        try
        {
            var info = GC.GetGCMemoryInfo();
            double load = info.TotalAvailableMemoryBytes > 0 ? 100.0 * info.MemoryLoadBytes / info.TotalAvailableMemoryBytes : 0;
            return $"system memory {load:0}% used, the board {Environment.WorkingSet / 1048576} MB";
        }
        catch { return "memory unknown"; }
    }
}
