using System.Globalization;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Lib;

// A month of events drawn as week rows (Monday first) with one bar per event, for the Dashboard calendar.
// Each event's days are its own local dates (its time zone); a bar that runs into the next week carries on there.
public static class EventCalendar
{
    // IsThis: the event to pick out (the Dashboard's next event), filled teal
    public sealed record Item(string Id, string Name, DateOnly Start, DateOnly End, EventStatus Status, string Accent, string Where, bool IsThis)
    {
        public bool Overlaps(DateOnly from, DateOnly to) => Start <= to && End >= from;
    }

    public sealed record Bar(Item Event, int Column, int Span, int Lane, bool FromBefore, bool ToAfter);
    public sealed record Day(DateOnly Date, bool InMonth, bool IsToday, bool IsThis);
    public sealed record Week(IReadOnlyList<Day> Days, IReadOnlyList<Bar> Bars, int Lanes);

    public sealed record Month(DateOnly First, IReadOnlyList<Week> Weeks, IReadOnlyList<Item> Events)
    {
        public string Label => First.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("en-GB"));
        public string Key => Code(First);
        public string Prev => Code(First.AddMonths(-1));
        public string Next => Code(First.AddMonths(1));
    }

    public static readonly string[] Weekdays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    public static string Code(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // "2026-12" → 1 Dec 2026; anything else → null
    public static DateOnly? ParseMonth(string? value) =>
        DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static DateOnly FirstOfMonth(DateOnly d) => new(d.Year, d.Month, 1);

    public static DateOnly LocalDay(DateTime utc, string? zone) => DateOnly.FromDateTime(Tz.Local(utc, zone));

    public static Item ToItem(Event e, string thisId)
    {
        var start = LocalDay(e.StartDate, e.Timezone);
        var end = LocalDay(e.EndDate, e.Timezone);
        return new(e.Id, e.Name, start, end < start ? start : end, e.Status, EventView.Accent(e), EventView.Where(e), e.Id == thisId);
    }

    // Monday on or before the 1st → Sunday on or after the last day
    public static (DateOnly From, DateOnly To) Window(DateOnly first)
    {
        var last = first.AddMonths(1).AddDays(-1);
        return (first.AddDays(-Column(first)), last.AddDays(6 - Column(last)));
    }

    private static int Column(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;

    public static Month Build(DateOnly first, IEnumerable<Item> items, DateOnly today)
    {
        first = FirstOfMonth(first);
        var (from, to) = Window(first);
        var all = items.Where(i => i.Overlaps(from, to)).ToList();
        var thisEvent = all.FirstOrDefault(i => i.IsThis);
        var weeks = new List<Week>();
        for (var monday = from; monday <= to; monday = monday.AddDays(7))
        {
            var sunday = monday.AddDays(6);
            var days = Enumerable.Range(0, 7).Select(i => monday.AddDays(i))
                .Select(d => new Day(d, d.Month == first.Month, d == today, thisEvent is not null && thisEvent.Overlaps(d, d))).ToList();

            // This event on the top lane, then by start date, longer bars first; each bar takes the first lane it fits in
            var lanes = new List<bool[]>();
            var bars = new List<Bar>();
            foreach (var e in all.Where(i => i.Overlaps(monday, sunday))
                         .OrderByDescending(i => i.IsThis).ThenBy(i => i.Start).ThenByDescending(i => i.End).ThenBy(i => i.Name))
            {
                var startCol = e.Start < monday ? 0 : Column(e.Start);
                var endCol = e.End > sunday ? 6 : Column(e.End);
                var lane = lanes.FindIndex(l => !l[startCol..(endCol + 1)].Any(taken => taken));
                if (lane < 0) { lanes.Add(new bool[7]); lane = lanes.Count - 1; }
                for (var c = startCol; c <= endCol; c++) lanes[lane][c] = true;
                bars.Add(new Bar(e, startCol + 1, endCol - startCol + 1, lane, e.Start < monday, e.End > sunday));
            }
            weeks.Add(new Week(days, bars, lanes.Count));
        }
        var inMonth = all.Where(i => i.Overlaps(first, first.AddMonths(1).AddDays(-1))).OrderBy(i => i.Start).ThenBy(i => i.Name).ToList();
        return new Month(first, weeks, inMonth);
    }
}
