using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TaskWall;

/// <summary>Single task. Day == null means the task lives in the backlog.</summary>
public sealed class TaskItem : IJsonOnDeserialized
{
    /// <summary>Fields written by a newer version of the app: kept as they are, so an older copy on another computer doesn't drop them.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public bool Done { get; set; }
    /// <summary>yyyy-MM-dd, or null for backlog.</summary>
    public string? Day { get; set; }
    public double Order { get; set; }
    /// <summary>UTC; used for last-writer-wins merging between computers.</summary>
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    /// <summary>Estimated hours (optional).</summary>
    public double? Estimate { get; set; }
    /// <summary>Hidden from the board but kept (search, year view, archive window).</summary>
    public bool Archived { get; set; }
    public DateTime? ArchivedAt { get; set; }

    /// <summary>Sub-tasks (null = none).</summary>
    public List<CheckItem>? Checklist { get; set; }
    /// <summary>Planned hours (HH:mm), e.g. "14-16" typed with the task.</summary>
    public string? Time { get; set; }
    public string? End { get; set; }
    /// <summary>Earlier days the unfinished task was planned on before it moved on – shown there as "continued", so the board doesn't pretend it took one day.</summary>
    public List<string>? WorkedDays { get; set; }
    /// <summary>Planned last day of a multi-day task (yyyy-MM-dd, after <see cref="Day"/>): the workdays up to it show the task too.</summary>
    public string? PlanEnd { get; set; }
    /// <summary>
    /// The middle state of the circle ("in progress"). Only a started task that isn't done carries on to the next day as a
    /// multi-day one (its earlier days stay as "↷ 1/3"); a task not started yet just moves on.
    /// </summary>
    public bool? Started { get; set; }
    /// <summary>"Review": after in progress, before done (a started task waiting for its review / acceptance).</summary>
    public bool? Review { get; set; }
    /// <summary>"Tests": after review, before done.</summary>
    public bool? Testing { get; set; }
    /// <summary>
    /// "Hold": blocked (waiting for someone else's work) – no work on it now. On top of its state, which comes back when it
    /// is released; its days count as held, not as work, in the history, the reports and the day's hours.
    /// </summary>
    public bool? Hold { get; set; }
    [JsonIgnore] public bool IsHold => !Done && Hold == true;
    /// <summary>In progress, in review or in tests (all carry on to the next days until done).</summary>
    [JsonIgnore] public bool IsStarted => !Done && (Started == true || Review == true || Testing == true);
    [JsonIgnore] public bool IsTesting => !Done && Testing == true;
    [JsonIgnore] public bool IsReview => !Done && Review == true && Testing != true;
    /// <summary>"todo", "started", "review", "tests", "hold" or "done".</summary>
    [JsonIgnore] public string State => Done ? "done" : IsHold ? "hold" : WorkState;
    /// <summary>The state under a hold (what it goes back to): "todo", "started", "review" or "tests".</summary>
    [JsonIgnore] public string WorkState => IsTesting ? "tests" : IsReview ? "review" : IsStarted ? "started" : "todo";
    /// <summary>The state the task had on each of its earlier days ("started" / "review"), for its history and the reports.</summary>
    public Dictionary<string, string>? DayStates { get; set; }

    /// <summary>Progress 0..1: done = 1, a checklist by its ticked items, otherwise tests ¾, review ½, in progress ¼.</summary>
    [JsonIgnore] public double Progress => Done ? 1 : Checklist is { Count: > 0 } c ? (double)c.Count(x => x.Done) / c.Count : IsTesting ? 0.75 : IsReview ? 0.5 : IsStarted ? 0.25 : 0;

    /// <summary>Moving an unfinished task forward from a past day leaves that day in its history; moving it back takes it out.</summary>
    public void NoteMove(string? from, string? to, string today)
    {
        if (to != null && WorkedDays != null) WorkedDays.RemoveAll(d => string.CompareOrdinal(d, to) >= 0);
        if (PlanEnd != null && (to == null || string.CompareOrdinal(PlanEnd, to) <= 0)) PlanEnd = null; // the plan ran out (or went to the backlog)
        if (!IsStarted && !IsHold) return; // not started: it simply moves, the board doesn't pretend it was worked on
        if (Done || from == null || to == null || string.CompareOrdinal(from, today) >= 0 || string.CompareOrdinal(to, from) <= 0) return;
        WorkedDays ??= new();
        if (!WorkedDays.Contains(from)) WorkedDays.Add(from);
        WorkedDays.Sort(StringComparer.Ordinal);
        (DayStates ??= new()).TryAdd(from, State);
    }

    /// <summary>
    /// Remembers the state the task has on its day now (the last change of the day counts): that day keeps it in the
    /// history when the task carries on to the next day.
    /// </summary>
    public void NoteState(string today)
    {
        if (Day == null || string.CompareOrdinal(Day, today) > 0) return; // planned ahead: nothing happened yet
        if (IsStarted || IsHold) (DayStates ??= new())[Day] = State;
        else DayStates?.Remove(Day); // back to "to do" (or done): no in-progress / review mark for that day
    }

    /// <summary>
    /// A task in progress / in review on a past day goes on to <paramref name="today"/>: its day and every working day
    /// since stay in its history with the state it had (the reports show the days worked on it). Done = it stops.
    /// </summary>
    public bool Stretch(DateTime today, Func<DateTime, bool> workday)
    {
        var tk = Days.Key(today);
        if (!(IsStarted || IsHold) || Archived || Day == null || string.CompareOrdinal(Day, tk) >= 0) return false; // held: it waits on, day by day
        if (!DateTime.TryParseExact(Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var from)) return false;
        WorkedDays ??= new();
        DayStates ??= new();
        // each day keeps the state it had (set when it changed that day, see NoteState); the days since the task's own
        // day carry its state on – in progress until the day it became review, review from then on
        for (var d = from; d < today.Date && (today.Date - d).TotalDays <= 366; d = d.AddDays(1))
        {
            if (!workday(d)) continue; // weekends, holidays, leave: not worked (unless overtime was set for them)
            var k = Days.Key(d);
            if (!WorkedDays.Contains(k)) WorkedDays.Add(k);
            DayStates.TryAdd(k, State);
        }
        WorkedDays.Sort(StringComparer.Ordinal);
        if (PlanEnd != null && string.CompareOrdinal(PlanEnd, tk) <= 0) PlanEnd = null; // the plan ran out: today is the day
        Day = tk;
        // the hours were that day's plan: the new day is planned afresh (the task waits in "Bez godziny")
        Time = null;
        End = null;
        return true;
    }

    /// <summary>The six states as their flags: "todo", "started", "review", "tests", "done"; "hold" keeps the state under it.</summary>
    public void ApplyState(string state)
    {
        if (state == "hold") { Hold = true; return; }
        Hold = null;
        Done = state == "done";
        if (!Done) Started = state is "started" or "review" or "tests" ? true : null;
        Review = state == "review" ? true : null;
        Testing = state == "tests" ? true : null;
    }

    /// <summary>
    /// Puts the history right: the task has had <paramref name="state"/> since the day <paramref name="from"/> (e.g. it went
    /// to review yesterday and nobody clicked it then). A work state or hold: every working day from then up to its current
    /// day is in its history with that state (days before it was on the board join it, like "Rozpoczęte…"). To do: no work
    /// from that day on – those days leave its history. Done: finished that day – the task goes back to it and the days
    /// after it leave the history. A day on or after its current day is a plain change of its state.
    /// </summary>
    public void SetStateSince(string from, string state, string today, Func<DateTime, bool> workday)
    {
        if (Day == null || string.CompareOrdinal(from, Day) >= 0 || string.CompareOrdinal(from, today) > 0)
        {
            ApplyState(state);
            NoteState(today);
            return;
        }
        bool After(string k) => string.CompareOrdinal(k, from) >= 0;
        if (state is "done" or "todo")
        {
            // no work from that day on: its later days are no longer in the history
            WorkedDays?.RemoveAll(After);
            if (DayStates != null) foreach (var k in DayStates.Keys.Where(After).ToList()) DayStates.Remove(k);
            if (state == "done")
            {
                // finished that day: the task is on it (its hours were the plan of another day)
                if (Day != from) { Time = null; End = null; }
                Day = from;
                PlanEnd = null;
            }
            ApplyState(state);
        }
        else
        {
            ApplyState(state);
            WorkedDays ??= new();
            DayStates ??= new();
            // up to its current day (a task planned ahead: up to yesterday – the days to come haven't happened yet)
            string end = string.CompareOrdinal(Day, today) <= 0 ? Day : today;
            var start = Days.Parse(from) ?? DateTime.Today;
            for (var d = start; string.CompareOrdinal(Days.Key(d), end) < 0 && (d - start).TotalDays <= 366; d = d.AddDays(1))
            {
                var k = Days.Key(d);
                if (!workday(d) && !WorkedDays.Contains(k)) continue; // a day off stays off (unless worked on)
                if (!WorkedDays.Contains(k)) WorkedDays.Add(k);
                DayStates[k] = state;
            }
            WorkedDays.Sort(StringComparer.Ordinal);
        }
        NoteState(today);
        if (WorkedDays is { Count: 0 }) WorkedDays = null;
        if (DayStates is { Count: 0 }) DayStates = null;
    }

    /// <summary>
    /// The state of one earlier day of the task (its history), e.g. review on Tuesday only. To do = not worked on that day
    /// (it leaves the history); done = finished that day (see <see cref="SetStateSince"/>). Its current day: its state.
    /// </summary>
    public void SetDayState(string day, string state, string today)
    {
        if (Day == null || string.CompareOrdinal(day, Day) >= 0 || state == "done") { SetStateSince(day, state, today, _ => true); return; }
        if (state == "todo")
        {
            WorkedDays?.Remove(day);
            DayStates?.Remove(day);
            if (WorkedDays is { Count: 0 }) WorkedDays = null;
            if (DayStates is { Count: 0 }) DayStates = null;
            return;
        }
        WorkedDays ??= new();
        if (!WorkedDays.Contains(day)) { WorkedDays.Add(day); WorkedDays.Sort(StringComparer.Ordinal); }
        (DayStates ??= new())[day] = state;
    }

    /// <summary>Recurring series this task came from, and the occurrence day it replaces.</summary>
    public string? RuleId { get; set; }
    public string? RuleDay { get; set; }

    // Notion metadata (only for imported tasks)
    public string? NotionId { get; set; }
    public string? Url { get; set; }
    public string? Status { get; set; }
    public string? Priority { get; set; }
    /// <summary>Title as last read from Notion (sync renames the task only while its text still matches it).</summary>
    public string? NotionTitle { get; set; }
    /// <summary>Notion sub-item: page id of its main task (shown indented under it).</summary>
    public string? ParentNotionId { get; set; }
    /// <summary>Name of the Notion database the task comes from (when an account reads more than one).</summary>
    public string? NotionSource { get; set; }
    /// <summary>When the task was added (UTC; null for tasks older than 0.18) – the timeline can sort by it.</summary>
    public DateTime? Created { get; set; }
    /// <summary>Time measured with the task's timer (minutes), and when the running timer was started (UTC, null = stopped).</summary>
    public double TrackedMinutes { get; set; }
    public DateTime? TrackStart { get; set; }
    [JsonIgnore] public bool IsTracking => TrackStart != null;
    /// <summary>Measured time including the running part.</summary>
    [JsonIgnore] public double TrackedNow => TrackedMinutes + (TrackStart is { } s ? Math.Max(0, (DateTime.UtcNow - s).TotalMinutes) : 0);

    [JsonIgnore] public bool IsBacklog => Day == null;
    [JsonIgnore] public bool HasLink => !string.IsNullOrEmpty(Url);
    /// <summary>Generated on the fly from a recurring rule; becomes a real task on first interaction.</summary>
    [JsonIgnore] public bool IsVirtual { get; set; }

    /// <summary>
    /// When each part of the task last changed and short hashes of its earlier texts / checklists, so two computers'
    /// edits of different parts both stay and a concurrent edit of the text is told from an older version (see
    /// <see cref="TaskParts"/>). Null: the task was last changed by a version before 0.56 (merged as a whole, as then).
    /// </summary>
    public TaskSync? Sync { get; set; }
    /// <summary>The parts as they were at the last stamp / read / merge: <see cref="Touch"/> stamps the parts that differ.</summary>
    string[]? _seen;
    void IJsonOnDeserialized.OnDeserialized() => _seen = TaskParts.All(this);
    /// <summary>The current parts count as seen (after a merge took another computer's version).</summary>
    public void MarkSeen() => _seen = TaskParts.All(this);

    /// <summary>Never goes backwards, even when this PC's clock is behind the one that wrote the last change.</summary>
    public void Touch() => StampAt(Stamp.After(Modified));
    /// <summary>An automatic change (carried on to today …): one tick newer only, so a real edit made elsewhere meanwhile still wins.</summary>
    public void Nudge() => StampAt(Modified.AddTicks(1));

    /// <summary>
    /// Made by an import (Notion), not by the user: every part but <paramref name="keep"/> counts as changed long ago, so the
    /// same task placed, timed or estimated by hand on another computer wins the merge. Without it a computer that imported
    /// the page later (it had never seen the task) put its backlog copy over the work PC's 12:00–17:30 on the day.
    /// </summary>
    public void StampAsImported(params string[] keep)
    {
        if (Sync?.At == null) return;
        foreach (var k in TaskParts.Keys)
            if (Array.IndexOf(keep, k) < 0) Sync.At[k] = Imported;
    }
    /// <summary>The part time of what an import set (older than any real edit).</summary>
    public static readonly DateTime Imported = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>A task last stamped by a version before 0.56 (no part times, or the times of an older edit an older version kept).</summary>
    [JsonIgnore] public bool IsLegacy => Sync?.At == null || !Sync.At.TryGetValue("*", out var all) || all != Modified;

    void StampAt(DateTime at)
    {
        var now = TaskParts.All(this);
        var before = Modified;
        bool legacy = IsLegacy;
        var s = Sync = Sync?.Copy() ?? new TaskSync();
        if (legacy || s.At == null)
        {
            // first stamp since an older version: every part counts as changed when the whole task last did
            s.At = new Dictionary<string, DateTime>();
            foreach (var k in TaskParts.Keys) s.At[k] = before;
        }
        Modified = at;
        for (int i = 0; i < TaskParts.Keys.Length; i++)
        {
            if (_seen != null && _seen.Length == now.Length && _seen[i] == now[i]) continue;
            s.At[TaskParts.Keys[i]] = at;
            // the text / checklist it replaced: an older copy of it elsewhere is an ancestor, not a concurrent edit
            if (_seen != null && _seen.Length == now.Length && TaskParts.Tracked(i) is { } prefix) s.Remember(prefix + TaskParts.Hash(_seen[i]));
        }
        s.At["*"] = at;
        _seen = now;
    }

    public TaskItem Clone()
    {
        var c = (TaskItem)MemberwiseClone();
        c.Checklist = CopyList(Checklist); // never share the list between two tasks
        c.WorkedDays = WorkedDays == null ? null : new List<string>(WorkedDays);
        c.DayStates = DayStates == null ? null : new Dictionary<string, string>(DayStates);
        c.Sync = Sync?.Copy();
        return c;
    }

    static List<CheckItem>? CopyList(List<CheckItem>? l) => l?.Select(x => new CheckItem { Text = x.Text, Done = x.Done }).ToList();

    /// <summary>Takes over all stored fields (merges keep the local instance, so UI references stay valid).</summary>
    public void CopyFrom(TaskItem o)
    {
        Text = o.Text; Done = o.Done; Day = o.Day; Order = o.Order; Modified = o.Modified; Estimate = o.Estimate;
        Archived = o.Archived; ArchivedAt = o.ArchivedAt; RuleId = o.RuleId; RuleDay = o.RuleDay;
        NotionId = o.NotionId; Url = o.Url; Status = o.Status; Priority = o.Priority; NotionTitle = o.NotionTitle; ParentNotionId = o.ParentNotionId; NotionSource = o.NotionSource; Created = o.Created; TrackedMinutes = o.TrackedMinutes; TrackStart = o.TrackStart;
        Checklist = CopyList(o.Checklist);
        Time = o.Time; End = o.End; WorkedDays = o.WorkedDays == null ? null : new List<string>(o.WorkedDays); PlanEnd = o.PlanEnd;
        Started = o.Started; Review = o.Review; Testing = o.Testing; Hold = o.Hold;
        DayStates = o.DayStates == null ? null : new Dictionary<string, string>(o.DayStates);
        Extra = o.Extra;
        Sync = o.Sync?.Copy(); // what was seen stays: Ctrl+Z (CopyFrom, then Changed) stamps the parts it put back
    }

    static readonly Regex TagRx = new(@"^\s*\[([^\[\]]{1,24})\]");

    /// <summary>Leading "[ART]" / "[VFX]"… tags, normalized to upper case.</summary>
    public static List<string> Tags(string text, out string rest)
    {
        // asked for every row, chip, menu and filter: the regex runs once per text (callers get their own list)
        lock (TagCache)
        {
            if (TagCache.TryGetValue(text, out var hit)) { rest = hit.Remainder; return new List<string>(hit.Tags); }
            var tags = ParseTags(text, out rest);
            if (TagCache.Count > 5000) TagCache.Clear();
            TagCache[text] = (tags.ToArray(), rest);
            return tags;
        }
    }

    static readonly Dictionary<string, (string[] Tags, string Remainder)> TagCache = new();

    static List<string> ParseTags(string text, out string rest)
    {
        var tags = new List<string>();
        rest = text;
        for (Match m; (m = TagRx.Match(rest)).Success;)
        {
            tags.Add(m.Groups[1].Value.Trim().ToUpperInvariant());
            rest = rest[m.Length..];
        }
        rest = rest.TrimStart(' ', '-', '–', ':');
        return tags;
    }

    public const string MeetingTag = "MEETING";
    [JsonIgnore] public bool IsMeeting => Tags(Text, out _).Contains(MeetingTag);
}

public sealed class CheckItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

/// <summary>A task's sync stamps: when each part last changed ("*" = the whole task's stamp) and hashes of earlier texts.</summary>
public sealed class TaskSync
{
    /// <summary>Part (<see cref="TaskParts.Keys"/>) → UTC time of its last change; "*" = <see cref="TaskItem.Modified"/> when stamped.</summary>
    public Dictionary<string, DateTime>? At { get; set; }
    /// <summary>Short hashes of the texts ("t:…") and checklists ("l:…") this task had before, newest first.</summary>
    public List<string>? Was { get; set; }
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public const int WasMax = 16;

    public TaskSync Copy() => new() { At = At == null ? null : new Dictionary<string, DateTime>(At), Was = Was == null ? null : new List<string>(Was), Extra = Extra };

    public void Remember(string hash)
    {
        Was ??= new();
        Was.Remove(hash);
        Was.Insert(0, hash);
        if (Was.Count > WasMax) Was.RemoveRange(WasMax, Was.Count - WasMax);
    }
}

/// <summary>
/// The parts of a task that merge on their own between computers: one computer ticking a task done while the other
/// renames it keeps both. A part is a group of fields that only make sense together (the day with its order, history and hours).
/// </summary>
public static class TaskParts
{
    public static readonly string[] Keys = { "text", "state", "place", "estimate", "archive", "list", "track", "notion", "origin" };
    const int TextPart = 0, ListPart = 5;
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    public static string Sig(TaskItem t, int part) => part switch
    {
        0 => t.Text,
        1 => $"{t.Done}|{t.Started}|{t.Review}|{t.Testing}|{t.Hold}",
        2 => $"{t.Day}|{t.Order.ToString("R", Inv)}|{t.PlanEnd}|{t.Time}|{t.End}|{(t.WorkedDays == null ? "∅" : string.Join(",", t.WorkedDays))}|{(t.DayStates == null ? "∅" : string.Join(",", t.DayStates.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)))}",
        3 => t.Estimate?.ToString("R", Inv) ?? "∅",
        4 => $"{t.Archived}|{t.ArchivedAt?.Ticks}",
        5 => t.Checklist == null ? "∅" : string.Join("\u001f", t.Checklist.Select(c => (c.Done ? "1" : "0") + c.Text)),
        6 => $"{t.TrackedMinutes.ToString("R", Inv)}|{t.TrackStart?.Ticks}",
        7 => $"{t.NotionId}|{t.Url}|{t.Status}|{t.Priority}|{t.NotionTitle}|{t.ParentNotionId}|{t.NotionSource}",
        _ => $"{t.RuleId}|{t.RuleDay}|{t.Created?.Ticks}",
    };

    public static string[] All(TaskItem t) => Enumerable.Range(0, Keys.Length).Select(i => Sig(t, i)).ToArray();

    /// <summary>The prefix of the parts whose earlier versions are remembered (text, checklist).</summary>
    public static string? Tracked(int part) => part == TextPart ? "t:" : part == ListPart ? "l:" : null;

    public static void Copy(TaskItem to, TaskItem from, int part)
    {
        switch (part)
        {
            case 0: to.Text = from.Text; break;
            case 1: to.Done = from.Done; to.Started = from.Started; to.Review = from.Review; to.Testing = from.Testing; to.Hold = from.Hold; break;
            case 2:
                to.Day = from.Day; to.Order = from.Order; to.PlanEnd = from.PlanEnd; to.Time = from.Time; to.End = from.End;
                to.WorkedDays = from.WorkedDays == null ? null : new List<string>(from.WorkedDays);
                to.DayStates = from.DayStates == null ? null : new Dictionary<string, string>(from.DayStates);
                break;
            case 3: to.Estimate = from.Estimate; break;
            case 4: to.Archived = from.Archived; to.ArchivedAt = from.ArchivedAt; break;
            case 5: to.Checklist = from.Checklist?.Select(x => new CheckItem { Text = x.Text, Done = x.Done }).ToList(); break;
            case 6: to.TrackedMinutes = from.TrackedMinutes; to.TrackStart = from.TrackStart; break;
            case 7: to.NotionId = from.NotionId; to.Url = from.Url; to.Status = from.Status; to.Priority = from.Priority; to.NotionTitle = from.NotionTitle; to.ParentNotionId = from.ParentNotionId; to.NotionSource = from.NotionSource; break;
            default: to.RuleId = from.RuleId; to.RuleDay = from.RuleDay; to.Created = from.Created; break;
        }
    }

    public static string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..12];

    static DateTime PartTime(TaskItem t, int part) => t.Sync!.At!.TryGetValue(Keys[part], out var at) ? at : DateTime.MinValue;

    /// <summary>One copy's version of a part is an ancestor of the other's (or the same): no concurrent edit to keep.</summary>
    static bool Known(TaskItem holder, TaskItem other, int part) =>
        Sig(holder, part) == Sig(other, part) || holder.Sync?.Was?.Contains(Tracked(part) + Hash(Sig(other, part))) == true;

    /// <summary>
    /// Merges two copies of one task, both stamped per part (neither <see cref="TaskItem.IsLegacy"/>): each part from the
    /// copy that changed it last (<paramref name="newer"/>: the copy the rest comes from). A text both computers changed without seeing each
    /// other's comes back as <paramref name="conflict"/> (the losing copy, kept by the caller); checklists changed on both
    /// keep every item. The result is the same whichever computer merges.
    /// </summary>
    /// <summary>
    /// <paramref name="x"/>'s part <paramref name="part"/> was set by a later import of a task <paramref name="other"/>
    /// already had (made before 0.59.5 stamped imports as old): x was created after the other copy and the part hasn't
    /// changed since. Then it yields, like <see cref="TaskItem.StampAsImported"/>; Notion's own fields stay current.
    /// </summary>
    static bool Reimported(TaskItem x, TaskItem other, int part)
    {
        if (Keys[part] == "notion" || x.NotionId == null || x.Created is not { } xc || other.Created is not { } oc || xc <= oc.AddMinutes(1)) return false;
        return x.Sync?.At?.TryGetValue(Keys[part], out var at) == true && Math.Abs((at - xc).TotalSeconds) < 2;
    }

    public static TaskItem Merge(TaskItem a, TaskItem b, TaskItem newer, out TaskItem? conflict)
    {
        conflict = null;
        var r = newer.Clone();
        var older = ReferenceEquals(newer, a) ? b : a;
        var max = a.Modified > b.Modified ? a.Modified : b.Modified;
        var at = new Dictionary<string, DateTime>();
        var was = new List<string>();
        var joined = new List<int>(); // parts that got a value neither copy had: newer than both, so it stays
        for (int i = 0; i < Keys.Length; i++)
        {
            DateTime ta = Reimported(a, b, i) ? TaskItem.Imported : PartTime(a, i), tb = Reimported(b, a, i) ? TaskItem.Imported : PartTime(b, i);
            // the same time with different values (two first stamps of an older task): by the value itself, so a merge of
            // the merged copy with either one again picks the same
            var win = tb > ta ? b : ta > tb ? a : string.CompareOrdinal(Sig(b, i), Sig(a, i)) > 0 ? b : a;
            var lose = ReferenceEquals(win, a) ? b : a;
            Copy(r, win, i);
            at[Keys[i]] = ta > tb ? ta : tb;
            if (Tracked(i) is not { } prefix || Sig(win, i) == Sig(lose, i)) continue;
            if (Known(win, lose, i) || Known(lose, win, i)) continue; // one is an older version of the other
            // both changed it without seeing the other's change: nothing may get lost
            was.Add(prefix + Hash(Sig(lose, i)));
            was.Add(prefix + Hash(Sig(win, i)));
            if (i == ListPart && lose.Checklist is { Count: > 0 } extra && extra.Any(x => win.Checklist?.All(y => y.Text != x.Text) != false))
            {
                r.Checklist ??= new();
                foreach (var x in extra.Where(x => r.Checklist.All(y => y.Text != x.Text))) r.Checklist.Add(new CheckItem { Text = x.Text, Done = x.Done });
                joined.Add(i);
            }
            else if (i == TextPart && lose.Text.Trim().Length > 0)
            {
                if (win.Text.Trim().Length == 0) { r.Text = lose.Text; joined.Add(i); } // an empty text never wins over a written one
                else conflict = lose.Clone();
            }
        }
        if (joined.Count > 0)
        {
            max = max.AddTicks(1);
            foreach (var i in joined) at[Keys[i]] = max;
            if (joined.Contains(ListPart)) was.Add("l:" + Hash(Sig(r, ListPart)));
        }
        r.Modified = max;
        at["*"] = max;
        var sync = new TaskSync { At = at, Extra = newer.Sync?.Extra };
        // what both copies remember (and the versions just merged), newest first, a fixed order on both computers
        var remembered = was.Concat((newer.Sync?.Was ?? new List<string>()).Interleave(older.Sync?.Was ?? new List<string>())).Distinct().Take(TaskSync.WasMax).ToList();
        if (remembered.Count > 0) sync.Was = remembered;
        r.Sync = sync;
        return r;
    }

    static IEnumerable<string> Interleave(this List<string> x, List<string> y)
    {
        for (int i = 0; i < Math.Max(x.Count, y.Count); i++)
        {
            if (i < x.Count) yield return x[i];
            if (i < y.Count) yield return y[i];
        }
    }
}

/// <summary>
/// Recurring series of tasks or day marks: every N days / weeks (chosen weekdays) / months / years, or every
/// workday – optionally only within a period (Start … End).
/// </summary>
public sealed class RecurringRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Task text, or the mark code (HO …) for a day-mark series.</summary>
    public string Text { get; set; } = "";
    /// <summary>daily | weekdays | weekly | monthly | yearly (biweekly = legacy weekly ×2)</summary>
    public string Pattern { get; set; } = "weekly";
    /// <summary>Every N days / weeks / months / years.</summary>
    public int Interval { get; set; } = 1;
    /// <summary>Weekly: days of the week (0 = Sunday … 6 = Saturday); null = the start's weekday.</summary>
    public List<int>? Weekdays { get; set; }
    /// <summary>Not on Sundays and public holidays.</summary>
    public bool SkipSundaysHolidays { get; set; }
    public string Start { get; set; } = "";
    public string? End { get; set; }
    public double? Estimate { get; set; }
    public double Order { get; set; }
    /// <summary>Occurrences removed by the user.</summary>
    public List<string> Skips { get; set; } = new();
    public bool Deleted { get; set; }
    public DateTime Modified { get; set; } = DateTime.UtcNow;

    /// <summary>Labels in the UI language (built on each access, so the language chosen at start-up applies).</summary>
    public static (string Code, string Label)[] Patterns => new[]
    {
        ("daily", L.T("Codziennie")),
        ("weekdays", L.T("W dni robocze")),
        ("weekly", L.T("Co tydzień")),
        ("biweekly", L.T("Co 2 tygodnie")),
        ("monthly", L.T("Co miesiąc")),
        ("yearly", L.T("Co rok")),
    };

    string? _parsedFrom;
    DateTime _start;

    [JsonIgnore] public DateTime StartDate => Parse() ? _start : DateTime.MinValue;

    bool Parse()
    {
        if (_parsedFrom == Start) return true;
        if (!DateTime.TryParseExact(Start, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _start)) return false;
        _parsedFrom = Start;
        return true;
    }

    static DateTime Monday(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    public bool Occurs(DateTime d)
    {
        if (Deleted || string.IsNullOrEmpty(Start) || !Parse()) return false;
        var s = _start;
        d = d.Date;
        if (d < s) return false;
        var key = Days.Key(d);
        if (End != null && string.CompareOrdinal(key, End) > 0) return false;
        if (Skips.Contains(key)) return false;
        if (SkipSundaysHolidays && (d.DayOfWeek == DayOfWeek.Sunday || DaysOff.Is(d))) return false; // Sundays, holidays, BŚU / leave
        int n = Math.Max(1, Interval);
        switch (Pattern)
        {
            case "daily": return (d - s).Days % n == 0;
            case "weekdays": return d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            case "weekly":
            case "biweekly":
            {
                if (Pattern == "biweekly") n = 2;
                bool day = Weekdays is { Count: > 0 } w ? w.Contains((int)d.DayOfWeek) : d.DayOfWeek == s.DayOfWeek;
                return day && ((Monday(d) - Monday(s)).Days / 7) % n == 0;
            }
            case "monthly":
            {
                int months = (d.Year - s.Year) * 12 + d.Month - s.Month;
                return months % n == 0 && d.Day == Math.Min(s.Day, DateTime.DaysInMonth(d.Year, d.Month));
            }
            case "yearly":
                return (d.Year - s.Year) % n == 0 && d.Month == s.Month && d.Day == Math.Min(s.Day, DateTime.DaysInMonth(d.Year, d.Month));
            default: return false;
        }
    }

    /// <summary>"co 2 tygodnie: pn, śr · od 5 paź do 30 lis"</summary>
    [JsonIgnore] public string Summary => Describe(Pattern, Interval, Weekdays, StartDate, End) + (SkipSundaysHolidays ? " · " + L.T("bez niedziel, świąt i BŚU") : "");

    public static string Describe(string pattern, int interval, List<int>? weekdays, DateTime start, string? end)
    {
        var c = L.Culture;
        int n = Math.Max(1, interval);
        // Polish: co 2/3/4/22 tygodnie, co 5/12/25 tygodni; English: every 2 weeks
        string Every(string one, string few, string many, string en) => n == 1 ? L.T(one)
            : L.En ? $"every {n} {en}"
            : $"co {n} " + (n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? few : many);
        var text = pattern switch
        {
            "daily" => Every("codziennie", "dni", "dni", "days"),
            "weekdays" => L.T("w dni robocze"),
            "weekly" => Every("co tydzień", "tygodnie", "tygodni", "weeks"),
            "biweekly" => L.T("co 2 tygodnie"),
            "monthly" => Every("co miesiąc", "miesiące", "miesięcy", "months"),
            "yearly" => Every("co rok", "lata", "lat", "years"),
            _ => pattern,
        };
        if (pattern is "weekly" or "biweekly")
        {
            var days = weekdays is { Count: > 0 } w ? w : new List<int> { (int)start.DayOfWeek };
            text += ": " + string.Join(", ", days.OrderBy(x => (x + 6) % 7).Select(x => c.DateTimeFormat.AbbreviatedDayNames[x]));
        }
        if (start > DateTime.MinValue) text += " · " + L.F("od {0}", start.ToString("d MMM yyyy", c));
        if (end != null && DateTime.TryParse(end, out var e)) text += " " + L.F("do {0}", e.ToString("d MMM yyyy", c));
        return text;
    }

    public void Touch() => Modified = Stamp.After(Modified);

    public void CopyFrom(RecurringRule o)
    {
        Text = o.Text; Pattern = o.Pattern; Interval = o.Interval; Weekdays = o.Weekdays == null ? null : new List<int>(o.Weekdays);
        Start = o.Start; End = o.End; Estimate = o.Estimate; Order = o.Order;
        Skips = new List<string>(o.Skips); Deleted = o.Deleted; Modified = o.Modified; SkipSundaysHolidays = o.SkipSundaysHolidays;
    }
}

/// <summary>
/// Reminder at a given time (not a task): shows a notification with a sound. One-off or repeating.
/// Synced with the account's board, so it rings on every PC running TaskWall.
/// </summary>
public sealed class Alarm
{
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>"alarm" (rings at <see cref="Time"/>) or "meeting" (Time–End, rings <see cref="Remind"/> minutes before).</summary>
    public string Kind { get; set; } = "alarm";
    public string Text { get; set; } = "";
    /// <summary>yyyy-MM-dd: the day of a one-off entry, the first day of a repeating one.</summary>
    public string Day { get; set; } = "";
    /// <summary>HH:mm (meeting: start)</summary>
    public string Time { get; set; } = "09:00";
    /// <summary>Meeting end, HH:mm.</summary>
    public string? End { get; set; }
    /// <summary>Meeting reminder: minutes before the start; null = none.</summary>
    public int? Remind { get; set; }
    /// <summary>"" (once) | daily | weekdays | weekly | biweekly | monthly</summary>
    public string Repeat { get; set; } = "";
    /// <summary>A repeating alarm / meeting skips public holidays and BŚU / leave days.</summary>
    public bool SkipDaysOff { get; set; }
    /// <summary>Days (yyyy-MM-dd) of a repeating entry removed by the user.</summary>
    public List<string>? Skips { get; set; }
    /// <summary>Last ring ("yyyy-MM-dd HH:mm") – on this or another PC.</summary>
    public string? Rang { get; set; }
    /// <summary>Local time of the last edit: occurrences before it never ring as "missed".</summary>
    public DateTime Armed { get; set; } = DateTime.Now;
    public bool Deleted { get; set; }
    public DateTime Modified { get; set; } = DateTime.UtcNow;

    /// <summary>Labels in the UI language (built on each access, so the language chosen at start-up applies).</summary>
    public static (string Code, string Label)[] Repeats => new[]
    {
        ("", L.T("Jednorazowo")),
        ("daily", L.T("Codziennie")),
        ("weekdays", L.T("W dni robocze")),
        ("weekly", L.T("Co tydzień")),
        ("biweekly", L.T("Co 2 tygodnie")),
        ("monthly", L.T("Co miesiąc")),
        ("days", L.T("W wybrane dni tygodnia")),
    };

    /// <summary>"days:1,2,3" → the ISO weekdays (1 = Monday … 7 = Sunday) of a repeat on chosen days.</summary>
    public static int[] RepeatDays(string? repeat) =>
        repeat != null && repeat.StartsWith("days:") ? repeat[5..].Split(',').Select(s => int.TryParse(s, out var x) ? x : 0).Where(x => x is >= 1 and <= 7).Distinct().OrderBy(x => x).ToArray() : Array.Empty<int>();

    static int Iso(DateTime d) => d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;

    /// <summary>The repeat in words: "Co tydzień", or the chosen days "Pn, Śr, Pt".</summary>
    public static string LabelFor(string? repeat)
    {
        if (RepeatDays(repeat) is { Length: > 0 } days)
        {
            string[] names = L.En ? new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" } : new[] { "Pn", "Wt", "Śr", "Cz", "Pt", "So", "Nd" };
            return string.Join(", ", days.Select(x => names[x - 1]));
        }
        return Repeats.FirstOrDefault(r => r.Code == (repeat ?? "")).Label ?? "";
    }

    [JsonIgnore] public bool Once => string.IsNullOrEmpty(Repeat);
    [JsonIgnore] public bool IsMeeting => Kind == "meeting";

    public bool Occurs(DateTime d)
    {
        if (Deleted || !DateTime.TryParseExact(Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var start)) return false;
        d = d.Date;
        if (d < start) return false;
        if (Skips != null && Skips.Contains(Days.Key(d))) return false;
        if (SkipDaysOff && DaysOff.Is(d)) return false;
        return Repeat switch
        {
            "" or null => d == start,
            "daily" => true,
            "weekdays" => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            "weekly" => d.DayOfWeek == start.DayOfWeek,
            "biweekly" => d.DayOfWeek == start.DayOfWeek && ((d - start).Days / 7) % 2 == 0,
            "monthly" => d.Day == Math.Min(start.Day, DateTime.DaysInMonth(d.Year, d.Month)),
            { } r when r.StartsWith("days:") => RepeatDays(r).Contains(Iso(d)),
            _ => false,
        };
    }

    static TimeSpan ParseTime(string? s, TimeSpan fallback) => TimeSpan.TryParseExact(s, @"h\:mm", System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : fallback;

    [JsonIgnore] public TimeSpan TimeOfDay => ParseTime(Time, TimeSpan.FromHours(9));

    public DateTime At(DateTime day) => day.Date + TimeOfDay;

    /// <summary>Meeting end of its occurrence on <paramref name="day"/>: an end before the start is after midnight (23:00–02:00).</summary>
    public DateTime EndAt(DateTime day)
    {
        var end = day.Date + ParseTime(End, TimeOfDay + TimeSpan.FromHours(1));
        return end < At(day) ? end.AddDays(1) : end;
    }

    [JsonIgnore] public double Hours => IsMeeting ? (EndAt(DateTime.Today) - At(DateTime.Today)).TotalHours : 0;

    /// <summary>A meeting that started the day before and runs past midnight into <paramref name="day"/> (23:00–02:00).</summary>
    public bool ContinuesInto(DateTime day) => IsMeeting && Occurs(day.Date.AddDays(-1)) && EndAt(day.Date.AddDays(-1)) > day.Date;

    /// <summary>
    /// The parts of a meeting on <paramref name="day"/>: the tail of the day before's occurrence (from midnight) and its own
    /// occurrence (up to midnight at most) – a daily 23:00–02:00 has both.
    /// </summary>
    public List<(DateTime From, DateTime To)> PartsOn(DateTime day)
    {
        var parts = new List<(DateTime, DateTime)>();
        if (!IsMeeting) return parts;
        var d = day.Date;
        if (ContinuesInto(d)) parts.Add((d, EndAt(d.AddDays(-1))));
        if (Occurs(d)) { var end = EndAt(d); parts.Add((At(d), end > d.AddDays(1) ? d.AddDays(1) : end)); }
        return parts;
    }

    /// <summary>A meeting's hours on that day (over midnight: each day its own part).</summary>
    public double HoursOn(DateTime day) => PartsOn(day).Sum(p => (p.To - p.From).TotalHours);

    /// <summary>When the occurrence on <paramref name="day"/> rings: alarm at its time, meeting before it (or never).</summary>
    public DateTime? RingAt(DateTime day) => !IsMeeting ? At(day) : Remind is { } m ? At(day).AddMinutes(-m) : null;

    public static string Key(DateTime at) => at.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Next ring strictly after <paramref name="after"/>, or null.</summary>
    public DateTime? Next(DateTime after)
    {
        if (Deleted || !DateTime.TryParseExact(Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var start)) return null;
        if (Once) return RingAt(start) is { } r && r > after ? r : null;
        for (int i = -1; i <= 62; i++) // a reminder may fall on the evening before
        {
            var d = after.Date.AddDays(i);
            if (Occurs(d) && RingAt(d) is { } at && at > after) return at;
        }
        return null;
    }

    /// <summary>Next occurrence (start) after <paramref name="after"/> – for lists of upcoming entries.</summary>
    public DateTime? NextStart(DateTime after)
    {
        for (int i = 0; i <= 62; i++)
        {
            var d = after.Date.AddDays(i);
            if (Occurs(d) && At(d) > after) return At(d);
        }
        return null;
    }

    [JsonIgnore] public string RepeatLabel => LabelFor(Repeat);

    public void Touch() => Modified = Stamp.After(Modified);

    public void CopyFrom(Alarm o)
    {
        Kind = o.Kind; Text = o.Text; Day = o.Day; Time = o.Time; End = o.End; Remind = o.Remind; Repeat = o.Repeat;
        Skips = o.Skips == null ? null : new List<string>(o.Skips);
        Rang = o.Rang; Armed = o.Armed; Deleted = o.Deleted; Modified = o.Modified;
        SkipDaysOff = o.SkipDaysOff;
        Extra = o.Extra;
    }
}

static class Stamp
{
    /// <summary>UtcNow, but always later than <paramref name="previous"/> (clock skew between PCs).</summary>
    public static DateTime After(DateTime previous)
    {
        var now = DateTime.UtcNow;
        return now > previous ? now : previous.AddTicks(1);
    }
}

/// <summary>Per-day info shown in the day header (HO / BŚU …).</summary>
public sealed class DayInfo
{
    /// <summary>Fields of a newer version, kept as they are.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    public string? Mark { get; set; }
    /// <summary>This day's working hours ("HH:mm"), set on the day view's timeline; null = the default from the settings.</summary>
    public string? WorkStart { get; set; }
    public string? WorkEnd { get; set; }
    /// <summary>Extra working periods of the day (overtime), "20:00-22:00" each, besides the regular hours.</summary>
    public List<string>? Overtime { get; set; }
    /// <summary>The end of work was set by hand: moving the start no longer drags it along (8 hours on).</summary>
    public bool? EndSet { get; set; }
    /// <summary>Breaks away from the computer (AFK), "12:00-12:30" each: not working time.</summary>
    public List<string>? Afk { get; set; }
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    /// <summary>
    /// When each part last changed (the mark, the working hours, the overtime, the AFK breaks): two computers editing different parts
    /// of the same day keep both. Missing (older files) = <see cref="Modified"/>.
    /// </summary>
    public DateTime? MarkAt { get; set; }
    public DateTime? HoursAt { get; set; }
    public DateTime? OvertimeAt { get; set; }
    public DateTime? AfkAt { get; set; }

    [JsonIgnore] public DateTime MarkTime => MarkAt ?? Modified;
    [JsonIgnore] public DateTime HoursTime => HoursAt ?? Modified;
    [JsonIgnore] public DateTime OvertimeTime => OvertimeAt ?? Modified;
    [JsonIgnore] public DateTime AfkTime => AfkAt ?? Modified;

    public DayInfo Copy() => new()
    {
        Extra = Extra, Mark = Mark, WorkStart = WorkStart, WorkEnd = WorkEnd, EndSet = EndSet, Overtime = Overtime, Afk = Afk, Modified = Modified,
        MarkAt = MarkAt, HoursAt = HoursAt, OvertimeAt = OvertimeAt, AfkAt = AfkAt,
    };

    /// <summary>Two copies of one day: each part from the copy that changed it last.</summary>
    public static DayInfo Merge(DayInfo a, DayInfo b)
    {
        var newer = b.Modified > a.Modified ? b : a;
        var m = newer.Copy();
        var mark = b.MarkTime > a.MarkTime ? b : a;
        var hours = b.HoursTime > a.HoursTime ? b : a;
        var ot = b.OvertimeTime > a.OvertimeTime ? b : a;
        var afk = b.AfkTime > a.AfkTime ? b : a;
        m.Mark = mark.Mark; m.MarkAt = mark.MarkTime;
        m.WorkStart = hours.WorkStart; m.WorkEnd = hours.WorkEnd; m.EndSet = hours.EndSet; m.HoursAt = hours.HoursTime;
        m.Overtime = ot.Overtime; m.OvertimeAt = ot.OvertimeTime;
        m.Afk = afk.Afk; m.AfkAt = afk.AfkTime;
        m.Modified = a.Modified > b.Modified ? a.Modified : b.Modified;
        return m;
    }
}

/// <summary>The day's notes (the notebook next to the day view's timeline), as light Markdown.</summary>
public sealed class DayNote
{
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    public string Text { get; set; } = "";
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    /// <summary>The computer that wrote this version.</summary>
    public string? By { get; set; }
    /// <summary>
    /// Version counter per computer (bumped by each edit there): a copy whose counters are all at least the other's has
    /// seen it, whatever the two clocks say; neither = both were written without seeing each other (kept both).
    /// </summary>
    public Dictionary<string, long>? Versions { get; set; }
    /// <summary><see cref="Modified"/> when <see cref="Versions"/> was set: differs = an older version (which keeps the counters as they were) edited it since.</summary>
    public DateTime? VersionsAt { get; set; }

    [JsonIgnore] bool Counted => Versions != null && VersionsAt == Modified;

    /// <summary>The next version of a note written on <paramref name="device"/> (its counter one up).</summary>
    public static DayNote Next(DayNote? previous, string text, string device)
    {
        var at = Stamp.After(previous?.Modified ?? DateTime.MinValue);
        var v = previous?.Versions == null ? new Dictionary<string, long>() : new Dictionary<string, long>(previous.Versions);
        v[device] = v.GetValueOrDefault(device) + 1;
        return new DayNote { Text = text, Modified = at, By = device, Versions = v, VersionsAt = at, Extra = previous?.Extra };
    }

    /// <summary>The header put above another computer's version when both edited a note without seeing each other's.</summary>
    public static string ConflictHeader => L.T("Wersja z innego komputera (obie zmiany zachowane):");

    /// <summary>Both versions in one note: this one, then the other under a line and <see cref="ConflictHeader"/>.</summary>
    public static string Join(string mine, string theirs) => mine.TrimEnd() + "\n\n---\n**" + ConflictHeader + "**\n\n" + theirs.Trim();

    /// <summary>
    /// Two copies of one day's note. Counted on both sides: the one that has seen the other wins (clocks don't matter);
    /// written without seeing each other: an empty one never wins over a written one, otherwise both texts stay. From
    /// an older version (no counters): the newer one, as before. The same on both computers, whichever merges.
    /// </summary>
    public static DayNote Merge(DayNote a, DayNote b)
    {
        static int Cmp(DayNote x, DayNote y)
        {
            int c = x.Modified.CompareTo(y.Modified);
            if (c == 0) c = string.CompareOrdinal(x.By ?? "", y.By ?? "");
            return c != 0 ? c : string.CompareOrdinal(x.Text, y.Text);
        }
        var newer = Cmp(b, a) > 0 ? b : a;
        var older = ReferenceEquals(newer, a) ? b : a;
        if (!a.Counted || !b.Counted) return newer;
        bool aSeen = b.Versions!.All(kv => a.Versions!.GetValueOrDefault(kv.Key) >= kv.Value);
        bool bSeen = a.Versions!.All(kv => b.Versions!.GetValueOrDefault(kv.Key) >= kv.Value);
        if (aSeen && !bSeen) return a;
        if (bSeen && !aSeen) return b;
        if (a.Text == b.Text || (aSeen && bSeen)) return newer;
        // written without seeing each other
        var v = new Dictionary<string, long>(a.Versions!);
        foreach (var kv in b.Versions!) v[kv.Key] = Math.Max(v.GetValueOrDefault(kv.Key), kv.Value);
        string text;
        if (older.Text.Trim().Length == 0) text = newer.Text;
        else if (newer.Text.Trim().Length == 0) text = older.Text;
        else if (newer.Text.Contains(older.Text.Trim(), StringComparison.Ordinal)) text = newer.Text;
        else if (older.Text.Contains(newer.Text.Trim(), StringComparison.Ordinal)) text = older.Text;
        else text = Join(newer.Text, older.Text);
        var at = newer.Modified.AddTicks(1);
        return new DayNote { Text = text, Modified = at, By = newer.By, Versions = v, VersionsAt = at, Extra = newer.Extra };
    }
}

/// <summary>Legacy (v1–v3 trash); converted to archived tasks on load.</summary>
public sealed class TrashEntry
{
    public TaskItem Task { get; set; } = new();
    public DateTime Deleted { get; set; } = DateTime.UtcNow;
    /// <summary>"Opróżnij kosz": hidden, kept until 30 days after <see cref="Deleted"/> so other computers don't bring it back.</summary>
    public bool Purged { get; set; }
}

public sealed class BoardData
{
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    public int Version { get; set; } = 3;
    public List<TaskItem> Tasks { get; set; } = new();
    /// <summary>Tombstones: task id -> deletion time (UTC). Needed so deletions survive merging.</summary>
    public Dictionary<string, DateTime> Deleted { get; set; } = new();
    /// <summary>
    /// Task id → the <see cref="TaskItem.Modified"/> of the version that was deleted: a copy edited elsewhere after that
    /// (without seeing the deletion) goes to the bin instead of being dropped. Null in files of versions before 0.56.
    /// </summary>
    public Dictionary<string, DateTime>? DeletedFrom { get; set; }
    /// <summary>yyyy-MM-dd -> day marks.</summary>
    public Dictionary<string, DayInfo> Days { get; set; } = new();
    public List<RecurringRule> Rules { get; set; } = new();
    /// <summary>Predefined categories ([ART], [Meeting] …) with colours; null = defaults not created yet.</summary>
    public List<Category>? Categories { get; set; }
    public DateTime CategoriesModified { get; set; }
    public List<Alarm> Alarms { get; set; } = new();
    /// <summary>Kinds of day marks of this account; null = defaults not created yet.</summary>
    public List<MarkType>? Marks { get; set; }
    public DateTime MarksModified { get; set; }
    /// <summary>Which one-time update of the day marks this board has had (1 = 0.29: BŚU blue with 27 days, sick leave ZL).</summary>
    public int MarkSet { get; set; }
    /// <summary>Repeating day marks ("HO every Friday", "Urlop 3–14 Aug"); Text = mark code.</summary>
    public List<RecurringRule> MarkRules { get; set; } = new();
    public List<TrashEntry>? Trash { get; set; }
    /// <summary>Deleted tasks, restorable for 30 days (the task itself is gone from <see cref="Tasks"/> with a tombstone).</summary>
    public List<TrashEntry>? Bin { get; set; }
    /// <summary>yyyy-MM-dd → the day's notes.</summary>
    public Dictionary<string, DayNote>? Notes { get; set; }
    /// <summary>yyyy-MM-dd → a day off set by the company ("Wolne za 15 sierpnia"); an empty label = removed.</summary>
    public Dictionary<string, CompanyDay>? CompanyDays { get; set; }
}

/// <summary>A day off the company gives (an event, a holiday that fell on a Saturday …), named by the user.</summary>
public sealed class CompanyDay
{
    public string Label { get; set; } = "";
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
}

/// <summary>A category = a "[Name]" prefix with a colour.</summary>
public sealed class Category
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#6EA0FF";

    public string Key => Name.Trim().ToUpperInvariant();

    public static readonly string[] Palette =
    {
        "#8C9BFF", "#6EA0FF", "#4CC3D4", "#5CCB92", "#A6CF5A", "#D4C25E",
        "#F2A65A", "#EE6E6E", "#F07AAE", "#C58BFF", "#A08BFF", "#9AA1B2",
    };

    public static List<Category> DefaultsFor(string layer) => layer == "private"
        ? new() { new() { Name = "Dom", Color = "#5CCB92" }, new() { Name = "Zakupy", Color = "#F2A65A" }, new() { Name = "Zdrowie", Color = "#EE6E6E" }, new() { Name = "Rodzina", Color = "#F07AAE" }, new() { Name = "Hobby", Color = "#4CC3D4" } }
        : new() { new() { Name = "Meeting", Color = "#8C9BFF" }, new() { Name = "ART", Color = "#F07AAE" }, new() { Name = "VFX", Color = "#4CC3D4" }, new() { Name = "Review", Color = "#F2A65A" }, new() { Name = "Bug", Color = "#EE6E6E" } };
}

/// <summary>A kind of day mark (ZD, UW, L4; older boards HO, BŚU …) – a list per account, editable in the settings.</summary>
public sealed class MarkType
{
    public string Code { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "#3BB8C9";
    /// <summary>"ring" = only a coloured frame (the day keeps showing its tasks), "fill" = coloured day; null = HO ring, others fill.</summary>
    public string? Style { get; set; }
    [JsonIgnore] public bool Ring => Style == null ? Code is "HO" or "ZD" : Style == "ring";
    /// <summary>Fields of a newer version, kept as they are.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    /// <summary>A copy for editing (every field: the days a year, a newer version's fields).</summary>
    public MarkType Clone() => (MarkType)MemberwiseClone();
    /// <summary>Days of this kind available in a year (BŚU 27, sick leave 33 …); null = not counted.</summary>
    public int? Allowance { get; set; }
    /// <summary>Days left from earlier years at the start of <see cref="CarryYear"/> (what the company says is still to take); later years carry the rest on by themselves.</summary>
    public int? CarryOver { get; set; }
    public int? CarryYear { get; set; }

    /// <summary>The colours of the default marks: apart from the board's own (green done, orange accent, violet review / meetings, teal HO and tests).</summary>
    public const string LeaveBlue = "#4F7DE3", SickPink = "#D46BB0";

    public static List<MarkType> DefaultsFor(string layer) => layer == "private"
        ? new()
        : new()
        {
            new() { Code = "ZD", Label = "Praca zdalna", Color = "#3BB8C9" },
            new() { Code = "UW", Label = "Urlop", Color = LeaveBlue, Allowance = 26 },
            new() { Code = "L4", Label = "Zwolnienie lekarskie", Color = SickPink, Allowance = null },
        };

    /// <summary>The mark's short name as shown: in English BŚU = PTO (paid time off), ZL = SL (sick leave).</summary>
    public static string Show(string? code) => code == null ? "" : !L.En ? code : code switch { "BŚU" => "PTO", "ZL" => "SL", "ZD" => "Remote", "UW" => "PTO", "L4" => "Sick leave", _ => code };

    public static string ShowLabel(string code, string label) => !L.En ? label : code switch { "BŚU" => "Paid time off", "ZL" => "Sick leave", "ZD" => "Remote work", "UW" => "Paid time off", "L4" => "Sick leave", _ => label };
}

/// <summary>An iCal (.ics) feed, e.g. Google Calendar's "secret address in iCal format".</summary>
public sealed class CalendarFeed
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>"events" (meetings) or "holidays".</summary>
    public string Kind { get; set; } = "events";
    /// <summary>"" = both layers, "work" or "private".</summary>
    public string Layer { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public const string PolishHolidaysUrl = "https://calendar.google.com/calendar/ical/pl.polish%23holiday%40group.v.calendar.google.com/public/basic.ics";
}

/// <summary>
/// An account (Praca / Prywatne): its own data folder (board.json with tasks, categories, archive) and its own
/// Google calendars, e.g. a company calendar for Praca and a private Gmail calendar for Prywatne.
/// </summary>
public sealed class Account
{
    /// <summary>"work" or "private" (fixed ids; the name is free).</summary>
    public string Id { get; set; } = "work";
    public string Name { get; set; } = "Praca";
    public string Folder { get; set; } = "";
    public List<CalendarFeed> Calendars { get; set; } = new();
    /// <summary>The first Notion database; it also holds the token and the sync options shared by all of them.</summary>
    public NotionLink Notion { get; set; } = new();
    /// <summary>More databases of this account (e.g. a second project), read with the same token.</summary>
    public List<NotionLink> NotionMore { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<NotionLink> NotionSources => new[] { Notion }.Concat(NotionMore).Where(l => l.Database.Length > 0);
    /// <summary>Projects of the account: every named database, also one without a Notion link yet (only a mark for own tasks).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<NotionLink> Projects => new[] { Notion }.Concat(NotionMore).Where(l => l.Name.Length > 0);
}

/// <summary>Automatic read-only sync of one Notion database into the account's backlog (personal access token).</summary>
public sealed class NotionLink
{
    /// <summary>Short name shown on its tasks ("FoA", "Tuathan"); empty = no mark.</summary>
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#8A94A6";
    /// <summary>Link to the database (or its id).</summary>
    public string Database { get; set; } = "";
    /// <summary>The token, encrypted for this Windows user (DPAPI) – never stored in plain text or in the cloud folder.</summary>
    public string? TokenProtected { get; set; }
    public bool Auto { get; set; } = true;
    public int Minutes { get; set; } = 60;
    /// <summary>Only pages where a person property contains me.</summary>
    public bool OnlyMine { get; set; }
    /// <summary>Use the filter and sorts of the view from the link ("Copy link to view": …?v=…).</summary>
    public bool UseViewFilter { get; set; } = true;
    /// <summary>Safety limit: a sync that would bring more pages is refused (a whole team database).</summary>
    public int MaxPages { get; set; } = 500;
    public string? ViewName { get; set; }
    /// <summary>Statuses that are not imported (still updated when already on the board).</summary>
    public List<string>? SkipStatuses { get; set; }
    /// <summary>Only these statuses are read (like the status filter of a Notion view); null = all but <see cref="SkipStatuses"/>.</summary>
    public List<string>? ReadStatuses { get; set; }
    /// <summary>Extra conditions, one per line: "Dział != PM", "Projekt = Mnich DLC" (any of the property's values).</summary>
    public List<string>? Conditions { get; set; }
    /// <summary>Columns of the database seen at the last sync ("Dział: multi_select") – a hint for the conditions.</summary>
    public List<string>? KnownColumns { get; set; }
    /// <summary>A page done in Notion ticks its task off.</summary>
    public bool SyncDone { get; set; } = true;
    public DateTime? LastSync { get; set; }
    public string? LastResult { get; set; }
    /// <summary>Statuses seen in the database at the last sync (for the settings).</summary>
    public List<string>? KnownStatuses { get; set; }
    /// <summary>The status options' Notion ids at the last sync (id → name): a status renamed in Notion stays chosen under its new name.</summary>
    public Dictionary<string, string>? StatusIds { get; set; }
    /// <summary>Notion's group of each status (0 to-do, 1 in progress, 2 complete): what a status means when its name doesn't say it.</summary>
    public Dictionary<string, int>? StatusGroups { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool Configured => Database.Length > 0 && TokenProtected != null;
}

/// <summary>
/// A program pinned to the dock: its group key (the AppUserModelID or the program's path, as running windows are grouped), how to
/// start it (the file with arguments, or a Store app by its id) and its name.
/// </summary>
public sealed class DockPin
{
    public string Key { get; set; } = "";
    public string? Exe { get; set; }
    public string? Args { get; set; }
    public string? AppId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>A stack (Key "stack:…"): the programs and nested stacks its island shows; null for a program.</summary>
    public List<DockPin>? Items { get; set; }
    /// <summary>A stack's icon: null = its first programs in a grid; "item:&lt;key&gt;" = one of its programs' icons; "glyph:&lt;hex&gt;" = a symbol on <see cref="IconColor"/>.</summary>
    public string? Icon { get; set; }
    public string? IconColor { get; set; }
}

/// <summary>Per-computer settings (stored locally, not in the cloud folder).</summary>
public sealed class AppSettings
{
    public int SettingsVersion { get; set; }
    /// <summary>Folder of the "Praca" layer.</summary>
    public string DataFolder { get; set; } = "";
    /// <summary>Folder of the "Prywatne" layer.</summary>
    public string PrivateFolder { get; set; } = "";
    /// <summary>"work" or "private".</summary>
    public string Layer { get; set; } = "work";
    /// <summary>"week1", "week2", "month" or "year" – restored on start.</summary>
    public string View { get; set; } = "week2";
    /// <summary>The view the board opens on: "last" (the one used last, <see cref="View"/>), "week1", "week2", "month" or "day".</summary>
    public string StartView { get; set; } = "last";
    /// <summary>The level of the TYGODNIE view used last: "week1", "week2" or "month" (it opens on it).</summary>
    public string WeeksZoom { get; set; } = "week2";
    /// <summary>Screen device name (\\.\DISPLAY2); empty = primary.</summary>
    public string Monitor { get; set; } = "";

    public bool StartWithWindows { get; set; }
    public bool Use24h { get; set; } = true;
    /// <summary>The top bar: the clock and date (the calendar under them), the weather now, the computer's load.</summary>
    public bool ShowClock { get; set; } = true;
    /// <summary>
    /// The bar across the whole screen instead of the top bar over the board: registered with Windows like the taskbar
    /// (its strip reserved – maximised windows stop at it). Off by default, always a choice.
    /// </summary>
    public bool AppBar { get; set; }
    /// <summary>That bar at the top of the screen (false: at the bottom).</summary>
    public bool AppBarTop { get; set; } = true;
    /// <summary>With the full-width bar on: the Windows taskbar is hidden (auto-hide + hidden windows), back when the bar goes.</summary>
    public bool HideTaskbar { get; set; } = true;
    /// <summary>With the full-width bar on: a bar of its own on every other monitor, its dock showing the windows of that monitor only.</summary>
    public bool BarAllMonitors { get; set; }
    /// <summary>The full-width bar's height: "large", "medium" or "small" (a little taller than a load ring).</summary>
    public string BarSize { get; set; } = "medium";
    /// <summary>The full-width bar's glass: as wide as the board ("board", its edges in line with the board's) or the whole screen ("screen"). The strip reserved is the screen's width either way.</summary>
    public string BarWidth { get; set; } = "board";
    /// <summary>Rounded corners on the board, the bars and the panels (off: square everywhere).</summary>
    public bool RoundCorners { get; set; } = true;
    /// <summary>The load rings in their own colours "always", or only "high" (80 % and more; quiet grey below).</summary>
    public string MeterColors { get; set; } = "high";
    /// <summary>What the bar's search field opens, by its shortcut: "Win+Alt+Space" (PowerToys Command Palette), "Alt+Space" (PowerToys Run), "Win+S" (Windows search).</summary>
    public string SearchKeys { get; set; } = "TaskWall";
    /// <summary>The dock in the full-width bar's middle: pinned and running programs (off by default).</summary>
    public bool Dock { get; set; }
    /// <summary>The dock's magnification under the pointer: "off", "subtle" (1.25×) or "full" (1.55×).</summary>
    public string DockMagnify { get; set; } = "full";
    /// <summary>Smaller dock icons while a window is maximised on the screen, full again when the pointer comes to the bar.</summary>
    public bool DockThin { get; set; } = false;
    /// <summary>A red counter on a dock icon: the notifications the program has waiting (Windows' notification centre, its badge, its title).</summary>
    public bool DockBadges { get; set; } = true;
    /// <summary>Pinned programs that aren't running drawn in greyscale (they take their colour as they start).</summary>
    public bool DockGrayIdle { get; set; } = true;
    /// <summary>Win+1…9 (0) bring up or start the n-th dock icon, Shift+Win+n opens a new window of it – like on the Windows taskbar.</summary>
    public bool DockWinKeys { get; set; } = true;
    /// <summary>When each program's notifications were last seen (its window brought to the front; program id → FILETIME UTC): older ones don't count.</summary>
    public Dictionary<string, long> DockSeen { get; set; } = new();
    /// <summary>A stack's island opens when the pointer rests on its tile (0.4 s) and closes when it leaves the tile and the island.</summary>
    public bool StackHover { get; set; } = true;
    /// <summary>The programs pinned to the dock, in order.</summary>
    public List<DockPin> DockPins { get; set; } = new();
    /// <summary>Per account: the cloud drive account its folder was first seen on (DriveCheck warns when it changes). Per computer.</summary>
    public Dictionary<string, string>? DriveAccounts { get; set; }
    /// <summary>The weather now on the left of the top bar (needs a place in Settings → Pogoda).</summary>
    public bool BarWeather { get; set; } = true;
    /// <summary>The top bar's load rings on the right, in order: cpu, gpu, ram, disk, net (empty = none).</summary>
    public string Meters { get; set; } = "cpu,gpu,ram,disk,net";
    /// <summary>The task state's mark: "bar" (a thin bar that fills up) or "circle" (a round icon like Linear / Jira).</summary>
    public string StateIcon { get; set; } = "bar";
    /// <summary>A lunch break on every working day ("12:00-12:30"; empty = none): a day can move or remove its own.</summary>
    public string Lunch { get; set; } = "";
    /// <summary>A soft light in the accent at the top of the board and the bottom of the top bar.</summary>
    public bool Glow { get; set; } = true;
    /// <summary>The report view's task list: "date", "category", "priority" or "name"; "all", "done" or "open"; grouped by project.</summary>
    public string ReportSort { get; set; } = "date";
    public string ReportFilter { get; set; } = "all";
    public bool ReportGroup { get; set; } = true;
    /// <summary>The board fills the whole screen under the top bar (the button next to "hide").</summary>
    public bool BoardMax { get; set; }
    /// <summary>A second board on another screen (its device name; empty = none) and the view it shows.</summary>
    public string SecondMonitor { get; set; } = "";
    public string SecondView { get; set; } = "timeline";
    /// <summary>Legacy (v1–v5): replaced by View.</summary>
    public bool ShowNextWeek { get; set; } = true;
    public bool ShowWeekends { get; set; } = true;
    public bool ShowYearButton { get; set; } = true;
    /// <summary>"drawer" (slides out on click), "pinned" (always visible column).</summary>
    public string BacklogMode { get; set; } = "drawer";
    public bool OpenNotionInApp { get; set; }
    public bool AutoRollover { get; set; }
    /// <summary>Tasks in progress / in review carry on to the next working days by themselves (until done).</summary>
    public bool StretchActive { get; set; } = true;
    public bool AlarmSound { get; set; } = true;
    /// <summary>Minutes before a task with planned hours starts to remind (-1 = off).</summary>
    public int TaskReminder { get; set; } = -1; // off: hours on tasks plan the day, they don't ring (alarms and meetings do)
    public bool BoardHidden { get; set; }
    /// <summary>Captions next to the top-bar icons.</summary>
    public bool BarCaptions { get; set; }
    /// <summary>The first-run guide was shown (or skipped, or the board already had tasks): not shown at start again.</summary>
    public bool WelcomeShown { get; set; }
    /// <summary>The command palette's last used actions (their keys), newest first – first in the empty palette.</summary>
    public List<string>? PaletteRecent { get; set; }
    /// <summary>Settings window: also show the rarely changed ("advanced") rows (a search shows them anyway).</summary>
    public bool ShowAdvancedSettings { get; set; }
    /// <summary>The backlog / archive drawer stays open while dragging and clicking elsewhere.</summary>
    public bool DrawerLocked { get; set; }
    /// <summary>Done tasks of a day folded into one line.</summary>
    public bool CollapseDone { get; set; }
    /// <summary>Done tasks folded on past days only (with <see cref="CollapseDone"/> off).</summary>
    public bool FoldPastDone { get; set; }
    /// <summary>On the first start of a week: the summary of the week before.</summary>
    public bool WeeklySummary { get; set; } = true;
    public string? LastWeekSummary { get; set; }
    /// <summary>"dark", "light" or "auto" (from the wallpaper brightness).</summary>
    public string Theme { get; set; } = "dark";
    /// <summary>Default working hours (the day view's timeline; a day can have its own).</summary>
    public string WorkStart { get; set; } = "09:00";
    public string WorkEnd { get; set; } = "17:00";
    /// <summary>The day view: the notebook on the left, the line of hours on the right.</summary>
    public bool DayNotesLeft { get; set; }
    /// <summary>The day view: the notebook's part of the width (dragged by the line between; 0.5 = half and half).</summary>
    public double DayNotesShare { get; set; } = 0.5;
    /// <summary>The day view's line of hours: the whole 24 hours fit the height (false: the working hours do, the rest scrolls).</summary>
    public bool DayViewFullDay { get; set; }
    /// <summary>The notebook shows the Markdown source instead of the formatted text.</summary>
    public bool NotesSource { get; set; }
    /// <summary>The notebook's line numbers in a gutter on the left (its "#" button).</summary>
    public bool NotesLineNumbers { get; set; }
    /// <summary>No glass at all: the board, the clock and the panels on a solid background.</summary>
    public bool Opaque { get; set; }
    /// <summary>A fine pattern over the board's background: "none", "fabric", "dots" or "grid".</summary>
    public string Pattern { get; set; } = "none";
    /// <summary>How visible the pattern is (1 = as designed, 0..3) and how big (1 = as designed, 0.25..4).</summary>
    public double PatternVisibility { get; set; } = 1;
    public double PatternScale { get; set; } = 1;
    public WeatherSettings Weather { get; set; } = new();
    public TimelineSettings Timeline { get; set; } = new();
    /// <summary>Update the user said "no" to (not offered again; Settings → Info can still install it).</summary>
    public string? SkippedUpdate { get; set; }
    /// <summary>"pl" or "en".</summary>
    public string Language { get; set; } = "pl";
    /// <summary>"Ctrl+Shift+Space", "Ctrl+Alt+D", "Ctrl+Alt+T", "Win+Shift+D" or "" (off).</summary>
    public string Hotkey { get; set; } = "Ctrl+Shift+Space";
    /// <summary>The user chose the shortcut in Settings: a taken one stays (with a warning) instead of the first free one being used.</summary>
    public bool HotkeyPicked { get; set; }
    /// <summary>Last version of the shared settings (taskwall-settings.json in the work folder) this computer has – UTC.</summary>
    public DateTime? SharedModified { get; set; }
    public string? SharedHash { get; set; }
    /// <summary>The shared file those came from, and its settings at that sync (to tell what changed here since).</summary>
    public string? SharedPath { get; set; }
    public string? SharedBaseline { get; set; }
    /// <summary>When each shared setting last changed (on whichever computer): per setting the newest value wins.</summary>
    public Dictionary<string, DateTime>? SharedStamps { get; set; }

    /// <summary>"#RRGGBB" or "auto" (picked from the wallpaper).</summary>
    public string Accent { get; set; } = "auto";
    public bool Blur { get; set; } = true;
    public double BlurStrength { get; set; } = 60;
    public double TintOpacity { get; set; } = 0.42;
    public bool Animations { get; set; } = true;

    public double UiScale { get; set; } = 1.35;
    /// <summary>The gap (DIP) under the top bar, above the taskbar, at the sides of a whole-screen board and around the second one.</summary>
    public double Gap { get; set; } = 6;
    public double WidthPercent { get; set; } = 90;
    public double VerticalPercent { get; set; } = 50;
    /// <summary>One week row as % of the screen's work-area height.</summary>
    public double WeekHeightPercent { get; set; } = 20;
    public double FontSize { get; set; } = 12.5;
    /// <summary>Pinned backlog only; the drawer is as wide as Saturday + Sunday.</summary>
    public double BacklogWidth { get; set; } = 320;

    /// <summary>Legacy (≤ v6): moved into Accounts.</summary>
    public List<CalendarFeed> Calendars { get; set; } = new();

    public List<Account> Accounts { get; set; } = new();

    public Account AccountFor(string id)
    {
        var a = Accounts.FirstOrDefault(x => x.Id == id);
        if (a == null) Accounts.Add(a = new Account { Id = id, Name = id == "private" ? "Prywatne" : "Praca" });
        return a;
    }
}

/// <summary>
/// Days off for "skip days off" (alarms, meetings, repeating tasks): public holidays and days marked with a filled mark
/// such as BŚU or leave (a frame mark like HO is a working day). The marks come from the open accounts (set by App).
/// </summary>
static class DaysOff
{
    public static Func<DateTime, bool>? Leave;
    /// <summary>A day off the company gives, with its name (from the open accounts; set by App).</summary>
    public static Func<DateTime, string?>? Company;

    /// <summary>The name of a day off – a public holiday or one the company gives ("Wolne za …"); null on a working day.</summary>
    public static string? Name(DateTime d) => PolishHolidays.DayOff(d) ?? Company?.Invoke(d.Date);
    [ThreadStatic] static bool _inside; // a repeating mark rule asks too – no endless loop through the marks

    public static bool Is(DateTime d)
    {
        if (Name(d) != null) return true;
        if (_inside || Leave == null) return false;
        _inside = true;
        try { return Leave(d); }
        finally { _inside = false; }
    }
}

/// <summary>Day keys ("yyyy-MM-dd", the same on every computer whatever its language or calendar) in one place.</summary>
static class Days
{
    public static string Key(DateTime d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static bool TryParse(string? key, out DateTime day) =>
        DateTime.TryParseExact(key, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out day);

    public static DateTime? Parse(string? key) => TryParse(key, out var d) ? d : null;
}
