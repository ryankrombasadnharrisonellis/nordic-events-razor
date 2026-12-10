using NordicEvents.Web.Data;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Lib;

// Where a task gets done (Ryan, 10 Dec): clicking a task opens the place in the event where its work happens - "Book
// the venue" opens the Venue tab, "Book hotel rooms" the Hotel nights view, "Print badges" the badge sheet - instead
// of the task's own form. A link to a tab carries ?task=, so the tab shows the task with Mark done at the top.
// Specific jobs are recognised by the words in the title, everything else by the task's Area. Only places this
// person can see; null = nowhere in particular (e.g. Comms), so the task's own form opens.
public static class TaskWork
{
    public sealed record Place(string Href, string Label);

    public static Place? For(EventTask t, bool isVirtual, EventRights r, string? from = null)
    {
        var ev = t.EventId;
        var area = (t.Category ?? "").Trim().ToLowerInvariant();
        bool Has(params string[] words) => words.Any(w => t.Title.Contains(w, StringComparison.OrdinalIgnoreCase));

        Place? Tab(string tab, string label, string? view = null, string? anchor = null)
        {
            if (!r.Sees(tab) || (tab == "budget" && !r.Money) || (tab == "venue" && isVirtual)) return null;
            var href = $"/events/{ev}?tab={tab}{(view is null ? "" : "&view=" + view)}&task={t.Id}{(from is null ? "" : "&from=" + from)}{(anchor is null ? "" : "#" + anchor)}";
            return new(href, label);
        }
        Place? Page(string href, string label, bool allowed) => allowed ? new(href, label) : null;

        // Jobs with a page of their own
        if (Has("badge")) return Page($"/events/{ev}/badges", "Name badges", r.Sees("attendees"));
        if (Has("joining instructions", "joining link")) return Page($"/events/{ev}/guides", "Delegate guide", r.Sees("agenda"));
        if (Has("brief the team")) return Page($"/events/{ev}/guides", "Staff handbook", r.Sees("agenda"));
        if (Has("design request")) return Page($"/design?eventId={ev}", "Design requests", r.Sees("kit"));
        // Jobs with a place on a tab
        if (Has("final numbers")) return Tab("venue", "Final numbers", anchor: "venue-numbers") ?? Tab("attendees", "Attendees");
        if (Has("hotel")) return Tab("staff", "Hotel nights", "nights");
        if (Has("flight", "train")) return Tab("staff", "Flights & trains", "flights");
        if (Has("shipping")) return Has("return", "back in") ? Tab("kit", "Dispatch & returns", "boxes") : Tab("kit", "Boxes", "assets");
        if (area is "post-event" or "follow-up" && Has("follow up", "follow-up")) return Tab("post", "Sales follow-ups", anchor: "leads");

        return area switch
        {
            "venue" => Tab("venue", "Venue"),
            "hotel" => Tab("staff", "Hotel nights", "nights"),
            "travel" => Tab("staff", "Flights & trains", "flights"),
            "people" => Tab("staff", "Staff"),
            "speakers" => Tab("agenda", "Speakers", anchor: "speakers"),
            "catering" => Tab("food", "Food"),
            "production" or "kit" or "design" => Tab("kit", "Event materials"),
            "budget" or "finance" => Tab("budget", "Budget"),
            "delegates" => Tab("attendees", "Attendees"),
            "exhibitors" => Tab("sales", "Stands", anchor: "stands"),
            "pricing" or "sales" => Tab("sales", "Pricing & orders"),
            "post-event" or "follow-up" or "reporting" => Tab("post", "Post-event"),
            _ => null,
        };
    }
}
