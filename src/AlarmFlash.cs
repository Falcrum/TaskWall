using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// A ringing alarm / meeting reminder makes its item on screen (board row, day view block, "Dziś" card) pulse in its own
/// colour until the ring is acknowledged: the toast dismissed or snoozed, or the item opened. Capped: a plain alarm for
/// 10 minutes, a meeting until it ends (at least 10 minutes, at most 2 h). The state is kept by alarm id + day of the
/// occurrence, so rows rebuilt by the board pick it up again; nothing runs while nothing rings (the expiry timer is set
/// to the nearest end, and a row's pulse stops when it leaves the screen). Animations off: a steady highlight instead.
/// </summary>
static class AlarmFlash
{
    /// <summary>Ringing occurrences: alarm id → (its day, when the flashing stops by itself).</summary>
    static readonly Dictionary<string, (DateTime Day, DateTime Until)> Ringing = new();
    /// <summary>Items on screen that belong to an alarm (registered while loaded).</summary>
    static readonly List<Hook> Hooks = new();
    static readonly DispatcherTimer Expiry = new();

    static AlarmFlash() => Expiry.Tick += (_, _) => Apply(DateTime.Now);

    sealed class Hook(FrameworkElement el, string id, DateTime day, Color color)
    {
        public readonly FrameworkElement El = el;
        public readonly string Id = id;
        public readonly DateTime Day = day;
        public readonly Color Color = color;
        public bool On;
        public object? Background, Effect, Opacity; // local values to restore
    }

    /// <summary>The occurrence's day and the end of its flashing for a ring of <paramref name="a"/> at <paramref name="at"/>.</summary>
    public static (DateTime Day, DateTime Until) Plan(Alarm a, DateTime at, DateTime now)
    {
        if (!a.IsMeeting) return (at.Date, now.AddMinutes(10));
        var start = a.At(at.AddMinutes(a.Remind ?? 0).Date); // the reminder may fall on the evening before
        var end = a.EndAt(start);
        var min = now.AddMinutes(10);
        var max = now.AddHours(2);
        return (start.Date, end < min ? min : end > max ? max : end);
    }

    /// <summary>Is the occurrence of <paramref name="id"/> on <paramref name="day"/> flashing?</summary>
    public static bool IsOn(string id, DateTime day, DateTime now) =>
        Ringing.TryGetValue(id, out var r) && r.Day == day.Date && r.Until > now;

    /// <summary>The alarm just rang (toast shown).</summary>
    public static void Start(Alarm a, DateTime at, DateTime? now = null)
    {
        if (a.Kind == "task") return; // task reminders: the task row isn't flashed
        var n = now ?? DateTime.Now;
        Ringing[a.Id] = Plan(a, at, n);
        Apply(n);
    }

    /// <summary>The ring was acknowledged (toast closed / snoozed, the item opened).</summary>
    public static void Stop(string id)
    {
        if (Ringing.Remove(id)) Apply(DateTime.Now);
    }

    static void Expire(DateTime now)
    {
        foreach (var id in Ringing.Where(r => r.Value.Until <= now).Select(r => r.Key).ToList()) Ringing.Remove(id);
    }

    /// <summary>
    /// Marks <paramref name="el"/> as the item of <paramref name="a"/>'s occurrence on <paramref name="day"/>: while that
    /// occurrence rings it pulses in <paramref name="color"/>. Safe to call on every row (only handlers until it rings).
    /// </summary>
    public static void Attach(FrameworkElement el, Alarm a, DateTime day, Color color)
    {
        var h = new Hook(el, a.Id, day.Date, color);
        // re-loaded when it only moves in the tree: registered again
        el.Loaded += (_, _) => { if (!Hooks.Contains(h)) Hooks.Add(h); Set(h, IsOn(h.Id, h.Day, DateTime.Now)); };
        el.Unloaded += (_, _) => { Hooks.Remove(h); Set(h, false); };
        if (el.IsLoaded) { Hooks.Add(h); Set(h, IsOn(h.Id, h.Day, DateTime.Now)); }
    }

    /// <summary>The state to every item on screen, and the expiry timer to the nearest end (off when nothing rings).</summary>
    static void Apply(DateTime now)
    {
        Expire(now);
        foreach (var h in Hooks.ToList())
        {
            bool gone = PresentationSource.FromVisual(h.El) == null; // a closed window that never said Unloaded
            if (gone) Hooks.Remove(h);
            Set(h, !gone && IsOn(h.Id, h.Day, now));
        }
        Expiry.Stop();
        if (Ringing.Count == 0) return;
        var next = Ringing.Values.Min(r => r.Until) - now;
        Expiry.Interval = (next < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : next) + TimeSpan.FromMilliseconds(100); // the timer may come a few ms early
        Expiry.Start();
    }

    static DependencyProperty? BackgroundOf(FrameworkElement el) => el switch
    {
        Border => Border.BackgroundProperty,
        TextBlock => TextBlock.BackgroundProperty,
        Panel => Panel.BackgroundProperty,
        Control => Control.BackgroundProperty,
        _ => null,
    };

    static void Set(Hook h, bool on)
    {
        if (h.On == on) return;
        h.On = on;
        var el = h.El;
        var bg = BackgroundOf(el);
        if (!on)
        {
            if (bg != null) Restore(el, bg, h.Background);
            Restore(el, UIElement.EffectProperty, h.Effect);
            Restore(el, UIElement.OpacityProperty, h.Opacity);
            return;
        }
        h.Background = bg != null ? el.ReadLocalValue(bg) : null;
        h.Effect = el.ReadLocalValue(UIElement.EffectProperty);
        h.Opacity = el.ReadLocalValue(UIElement.OpacityProperty);
        el.Opacity = 1; // a just-rung alarm is "past" and dimmed: full strength while it rings
        var c = h.Color;
        var rest = bg != null && el.GetValue(bg) is SolidColorBrush { Color: var oc } ? oc : Color.FromArgb(0x10, c.R, c.G, c.B);
        var peak = Color.FromArgb((byte)Math.Max(0x66, Math.Min(0xA0, rest.A + 0x48)), c.R, c.G, c.B);
        if (!Anim.On)
        {
            // reduced motion: a steady highlight
            if (bg != null) el.SetValue(bg, new SolidColorBrush(peak));
            return;
        }
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var period = TimeSpan.FromMilliseconds(Anim.Slow * 2); // calm, about one pulse a second
        if (bg != null)
        {
            var brush = new SolidColorBrush(rest);
            el.SetValue(bg, brush);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(rest, peak, period)
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }
        if (!Th.Studio && !el.ClipToBounds) // the flat theme has no light; a clipped item (day view blocks) would cut its glow: the pulse alone
        {
            var fx = new DropShadowEffect { Color = c, ShadowDepth = 0, BlurRadius = 12, Opacity = 0 };
            el.Effect = fx;
            fx.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.1, 0.85, period)
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }
    }

    /// <summary>Back to the local value it had (the animated brush / effect is dropped with its clock).</summary>
    static void Restore(FrameworkElement el, DependencyProperty dp, object? local)
    {
        if (el.GetValue(dp) is Animatable a && !a.IsFrozen)
        {
            if (a is SolidColorBrush b) b.BeginAnimation(SolidColorBrush.ColorProperty, null);
            if (a is DropShadowEffect e) e.BeginAnimation(DropShadowEffect.OpacityProperty, null);
        }
        if (local == null || local == DependencyProperty.UnsetValue) el.ClearValue(dp);
        else el.SetValue(dp, local);
    }

    /// <summary>For --selftest: the ringing state alone (no items).</summary>
    public static void Reset() { Ringing.Clear(); Expiry.Stop(); }
}
