# CLAUDE.md - Nordic Events (Razor Pages version)

Read this first. This repo is the ASP.NET Core Razor Pages rebuild of **Nordic Events**, the Nordic Group events
team's event management system. The behaviour to copy lives in the Node app at `~/Projects/nordic-events` (read its
CLAUDE.md for the product, design rules and branding - they all apply here). Progress and order: [PORTING.md](PORTING.md).

**Separate projects:** this is not the Nordic Health supplements website or its Razor port
(`~/Projects/nordic-health-site`, `~/Projects/nordic-health-razor`). Never read from, write to or share code with them.

**Design & Marketing Hub:** the design team's hub (`NordicDesign2/design-marketing-hub`, Gabby's; read-only copy at
`~/Projects/design-marketing-hub`) owns design requests, catalogue items and codes, stock counts and stock takes,
packing checklists and warehouse packing / dispatch. Don't rebuild those here, and never change the hub's code.
Our catalogue is **pulled** from the hub (`Services/DesignHub`, env `DESIGN_HUB_URL`, `DESIGN_HUB_EMAIL`, `DESIGN_HUB_PASSWORD`):
don't edit catalogue items, codes, pictures or stock counts here - the next pull puts the hub's values back.

## Rules
- Port whole screens, one increment at a time; update PORTING.md (status + what was verified) after each.
- Same rules on the server as the Node app, except access: who sees what is one table by login type in
  `Security/Access.cs` (`WhoSeesWhat`, shown on `/access`; no per-event or per-person set-ups since 10 Dec - change a role there only),
  money hidden when budget is hidden, refused actions → 403, every write logs an `Activity` row, conditional updates
  where two people may act at once.
- Branding: only the tokens in `wwwroot/css/tokens.css` / `brand-tokens.css`; additions in `razor.css`. Colours from
  the database (avatar, event accent) only as `#hex` (checked).
- Plain English labels, every list searchable and filterable, every number links to its rows, no dead buttons
  (unported screens are marked "coming next").
- Records inside an event (people, tasks, delegates, cost lines, sessions, materials…) are described once in
  `Records/Kinds*.cs` (fields, who may change what, checks) and saved by `RecordService`; one form page
  (`/events/{id}/records/{kind}`) and one-field changes on the tabs (`OnPostSet`) both use them. Add a new kind there.
- Catalogue stock is booked by date: anything that adds, moves or re-dates catalogue materials runs inside
  `MaterialBookings.ProtectAsync` (in a transaction).
- Times: stored UTC, shown in the event's `Timezone` (`Lib/Fmt.cs` → `Tz`). Money: `Fmt.Money` (same output as the Node app).
- Database: never point `.env` at the live demo database. `nordic_events_razor` on the dev server is this app's own.
  The schema is the Node app's Prisma schema; don't add EF migrations until schema ownership moves here.
- Check every increment: `dotnet build` (no warnings), `dotnet test`, then the browser + parity script described
  in PORTING.md. Commit with clear messages. Push verified increments to `main` to deploy the Events Razor service on Railway. Verify the deployment and live health after each push.
