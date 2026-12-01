# Nordic Events - ASP.NET Core Razor Pages version

The Nordic Group events team's event management system ("360 Brain"), rebuilt in **C# / ASP.NET Core Razor Pages**
from the working Node + React app in `~/Projects/nordic-events`. The Node app stays the live demo until this version
matches it; see [PORTING.md](PORTING.md) for what is ported and what comes next.

This is **not** the Nordic Health supplements order website (`~/Projects/nordic-health-site` / `nordic-health-razor`).
Nothing is shared with it.

## Stack
- .NET 10, ASP.NET Core Razor Pages (server-rendered; plain forms and links, one small script for the menus)
- EF Core 10 + Npgsql on PostgreSQL, mapped onto the existing Nordic Events schema (no migrations here yet)
- Cookie login (username or email + password, bcrypt - the same users as the Node app), login required on every page
- The same branding: `wwwroot/css/tokens.css`, `brand-tokens.css` and `app.css` are copied from the Node app,
  logos from `client/public/brand/`. `razor.css` holds the few additions. Never hard-code colours.

## Run it
```bash
cp .env.example .env    # DATABASE_URL = the dev server's nordic_events_razor database (never the live demo database)
dotnet build
dotnet test             # unit + app tests (no database needed)
cd src/NordicEvents.Web && dotnet run --urls http://localhost:5080
```
Log in with `demo` / `demo1234` (every demo user uses `demo1234`). `dotnet` lives in `~/.dotnet` on this Mac
(`export PATH="$HOME/.dotnet:$PATH"`).

## Database
`nordic_events_razor` on the `nordic-events-dev` Railway server: its own copy, so nothing here touches the Node app's
dev data or the live demo. The schema and fictional demo data come from the Node repo:
```bash
cd ~/Projects/nordic-events
DATABASE_URL=<nordic_events_razor url> npx prisma db push --skip-generate
DATABASE_URL=<nordic_events_razor url> node prisma/seed.js   # wipes and reloads this database only
```

## Layout
```
src/NordicEvents.Web/
  Program.cs            auth, database, status pages, /health
  Data/                 AppDb (naming rules, enums, UTC times), entities, Ids (cuid-style)
  Security/Access.cs    per-event access (hidden / view / edit per tab, money) - same rules as server/lib/access.js
  Lib/                  Fmt (labels, dates, money), Tz (event time zones), AppPage base class, EventView
  Records/              every record inside an event: fields, role / area rules and checks (Kinds*.cs), saving (RecordService)
  Services/             EventWriter, AccessWriter (team access), TaskService, MaterialBookings (stock by date), MaterialsService, DeskService
  Pages/                Login, Logout, Index (dashboard), Tasks, Checklists, Staff, Speakers, Events/Index, Events/Detail (+ Tabs/ partials),
                        Events/Record (add / edit form), Events/Access (team access), Events/Settings, Events/Catalogue (add materials),
                        Events/Desk (Event desk) and Events/Badges, Status, Error
  wwwroot/js/desk.js    the Event desk's scanning, lists and offline queue; wwwroot/lib/jsQR.js camera fallback (Apache-2.0)
  wwwroot/              css (brand tokens + app.css + razor.css), js/site.js, brand/ logos
tests/NordicEvents.Tests/  xUnit: time zones, access, naming, money, ids, login and anti-forgery
```
