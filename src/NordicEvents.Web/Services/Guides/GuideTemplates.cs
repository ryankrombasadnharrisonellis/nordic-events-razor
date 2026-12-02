using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Services.Guides;

// The starting text for a new guide: the Copenhagen 2026 delegate guide and staff handbook, with the people's
// names taken out and the city-specific bits left as [To confirm] chips. {event}, {city} and {venue} fill themselves in.
// Each event then edits its own copy.
public static class GuideTemplates
{
    public static GuideContent Create(string kind, Event e)
    {
        var c = kind == GuideKinds.Staff ? Staff() : Delegate();
        var days = GuideBuilder.ProgrammeDays(e, kind);
        // Times to remember: the first item of each day, ready to edit
        foreach (var day in days.Where(d => d.Sessions.Count > 0).Take(5))
            c.KeyTimes.Add(new() { D = day.Name, T = day.Sessions[0].Time, S = day.Sessions[0].Title });
        // Notes for the first and last day of the programme
        var conference = days.Where(d => !d.SetupDay).ToList();
        if (conference.Count > 0)
        {
            c.Days.Add(new() { Date = conference[0].Date, Notes = FirstDayNotes(kind) });
            if (conference.Count > 1) c.Days.Add(new() { Date = conference[^1].Date, Notes = LastDayNotes(kind) });
        }
        if (kind == GuideKinds.Delegate && e.Venue is { } v)
            c.Hotels.Add(new() { Who = "The conference venue", Name = v.Name, Address = Address(v), Note = "[How far it is from the station, and anything delegates should know]" });
        return c;
    }

    public static string? Address(Venue v) =>
        string.Join(", ", new[] { v.Address, string.Join(" ", new[] { v.Postcode, v.City }.Where(s => !string.IsNullOrWhiteSpace(s))) }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } a ? a : null;

    private static List<GuideNote> FirstDayNotes(string kind) => kind == GuideKinds.Staff
        ? [new() { H = "Staff briefing", B = "All staff at the venue by [07:45] for the briefing at [08:00].", Hot = true },
           new() { H = "Evening", B = "Sales reps take their practitioners and contacts out for dinner." }]
        : [new() { H = "Join us for drinks", B = "After the last session, stay on for a drinks reception at the venue. It's a relaxed chance to meet the speakers, our team and fellow practitioners." }];

    private static List<GuideNote> LastDayNotes(string kind) => kind == GuideKinds.Staff
        ? [new() { H = "Before you arrive", B = "Check out of your hotel by [12:00] and bring your luggage to the venue." },
           new() { H = "All hands for pack-down", B = "Everyone helps pack down until the venue is cleared. Wait for clear instructions so things go back in the right order.", Hot = true }]
        : [new() { H = "Checking out", B = "Check out of your hotel in the morning and bring your luggage with you. [Luggage storage at the venue]" },
           new() { H = "Flying home", B = "Allow plenty of time to get back to the airport. The route is on the Travel & map tab." }];

    private static GuideContent Delegate() => new()
    {
        Welcome = "We're delighted you're joining us at {event}. This guide covers how to get to the venue, the full programme, and what to expect while you're here.",
        WelcomeContact = "Any questions before you travel? Contact our Events Team at events@nordicgroup.eu.",
        CountdownLabel = "registration opens on the first morning",
        Glance =
        [
            new() { K = "Exhibition", V = "[Where the stands are]", S = "Stands, breaks and lunch" },
            new() { K = "Included", V = "Lunch & breaks", S = "Drinks and snacks will be provided, as well as lunch. There will be one break in the morning and one in the afternoon each day." },
        ],
        TravelIntro = "The easiest way from the airport is the train to the central station, then a short walk to your hotel. [Door-to-door time]",
        Journey =
        [
            new() { Label = "Airport", Detail = "[Terminal]" },
            new() { Label = "Train", Detail = "[Minutes · fare]", Leg = true },
            new() { Label = "Central Station", Detail = "{city}" },
            new() { Label = "Walk", Detail = "[Minutes]", Leg = true },
            new() { Label = "{venue}", Detail = "The venue" },
        ],
        FromAirport =
        [
            "Follow the train signs to the station at the airport.",
            "Buy a ticket at the machines or in the local transport app. [Fare and which app]",
            "Take a train to the central station. [How long and how often]",
            "Walk to your hotel. See the options below.",
        ],
        GoingHome =
        [
            "Walk to the central station.",
            "Buy a ticket to the airport.",
            "Take a train to the airport. [How long and how often]",
            "Allow about an hour from the venue to the terminal, plus check-in.",
        ],
        PracticalIntro = "A few things worth knowing before you arrive.",
        Practical =
        [
            new() { H = "Registration", B = "Collect your name badge at the registration desk when you arrive. Please wear it on every day of the conference." },
            new() { H = "Food and drink", B = "Lunch, coffee breaks and our Nordic Smoothie are included every day." },
            new() { H = "Exhibition", B = "Visit the stands during every break. Our team is on hand for questions about testing and supplements." },
            new() { H = "Weather", B = "[Typical weather for the dates, and what to bring]" },
            new() { H = "Paying and getting around", B = "[Cash or card, and the local transport app]" },
        ],
        Contacts =
        [
            new() { Name = "Events Team", Role = "Questions before or during the conference", Lines = ["events@nordicgroup.eu"] },
        ],
        EmergencyNumber = "112",
        EmergencyNote = "Free from any phone in the EU. In the UK, call 999.",
        ResourcesIntro = "Extra materials for the conference. Tap a file to open or download it. More will be added as they become available.",
        Footer = "{event} · Delegate guide · Questions: events@nordicgroup.eu",
    };

    private static GuideContent Staff() => new()
    {
        Welcome = "This handbook has everything you need to plan your trip, know what to expect, and know what you are responsible for during {event}. Please read it all before you travel.",
        WelcomeContact = "Questions? Contact the event leads (see Contacts).",
        CountdownLabel = "the staff briefing at the venue",
        SetupIntro = "The event leads will contact you if you are needed for setting up before the doors open.",
        SetupNotes =
        [
            new() { H = "Staff dinner", B = "After set-up, please join us for dinner at [time and place].", Hot = true },
        ],
        RolesIntro = "Everyone needs to be clear on their role every day. If you see a stand or a colleague needs a hand, step in.",
        Duties =
        [
            new() { What = "Presentation laptop", Where = "Stage" },
            new() { What = "Videography", Where = "Main room" },
            new() { What = "Name badges and lanyards", Where = "Registration desk" },
            new() { What = "Daily delegate handouts", Where = "Registration desk" },
            new() { What = "Smoothies (fresh ingredients delivered daily)", Where = "Exhibition" },
            new() { What = "Test kits", Where = "Exhibition" },
            new() { What = "Nordic and other supplier supplements", Where = "Exhibition" },
            new() { What = "Banner rotation", Where = "Main room" },
            new() { What = "Timekeeping", Where = "Main room" },
            new() { What = "Bell ringer at the end of each break", Where = "Exhibition", Who = "Anyone" },
        ],
        Expect =
        [
            new() { H = "Practitioner networking", B = "Engage actively with your practitioners and contacts, build those relationships, and meet new people." },
            new() { H = "At lunch", B = "No big groups of staff at one table: sit with delegates. If it feels daunting, two of you can join a table of delegates together. If you see a delegate sitting alone, ask if you can join them." },
            new() { H = "During breaks", B = "Help on the product stands: purchases, clinical questions, ginger shots and smoothies." },
            new() { H = "Product sales", B = "The event leads will brief everyone on the supplement and test sales process before the event." },
            new() { H = "Social media", B = "Like and share our posts. Tag @Nordiclaboratories and @dnalifelabs on Instagram and LinkedIn." },
        ],
        TravelIntro = "All staff must take the train from the airport.",
        Journey =
        [
            new() { Label = "Airport", Detail = "[Terminal]" },
            new() { Label = "Train", Detail = "[Minutes]", Leg = true },
            new() { Label = "Central Station", Detail = "{city}" },
            new() { Label = "Walk", Detail = "[Minutes]", Leg = true },
            new() { Label = "Staff hotel", Detail = "See below" },
            new() { Label = "Walk", Detail = "[Minutes]", Leg = true },
            new() { Label = "{venue}", Detail = "The venue" },
        ],
        FromAirport =
        [
            "Follow the train signs to the station at the airport.",
            "Buy a ticket at the machines or in the local transport app. [Fare and which app]",
            "Take a train to the central station. [How long and how often]",
            "Walk to the staff hotel. [Minutes]",
        ],
        GoingHome =
        [
            "Walk to the central station.",
            "Buy a ticket to the airport.",
            "Take a train to the airport. [How long]",
            "Allow about an hour from the venue to the terminal, plus check-in.",
        ],
        HotelNote = "Your room is booked and paid for by Nordic Group, breakfast included. Show a card at check-in to cover any extras. Check out on the last day and bring your luggage to the venue.",
        PracticalIntro = "Breakfast and lunch are provided, travel is by train or on foot, and please bring your laptop.",
        Practical =
        [
            new() { H = "Expenses", B = "Breakfast is included with your hotel room and lunch is provided at the venue each day. Dinner is the only meal that can be claimed as an expense. All other approved expenses go through the usual process." },
            new() { H = "Getting around", B = "Public transport or on foot, no taxis. [Local transport app]" },
            new() { H = "What to bring", B = "Your laptop, chargers, a notebook and a pen." },
            new() { H = "Weather", B = "[Typical weather for the dates, and what to bring]" },
        ],
        EmergencyNumber = "112",
        EmergencyNote = "Free from any phone in the EU. In the UK, call 999. Then call an event lead.",
        ResourcesIntro = "Files for the team.",
        Footer = "{event} · Staff handbook · Staff only, please do not forward to delegates",
    };
}
