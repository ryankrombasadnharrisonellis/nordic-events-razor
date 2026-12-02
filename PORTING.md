# Porting Nordic Events to Razor Pages

Source of truth for behaviour: the Node app in `~/Projects/nordic-events` (CLAUDE.md, docs/ROADMAP.md, docs/FEATURES.md).
Each increment ports whole screens, keeps the same rules on the server, and is checked against the Node app on the
same database (see "How parity is checked").

## Decisions
- **Same database schema** as the Node app (Prisma, `prisma/schema.prisma` in nordic-events). EF Core maps onto it:
  table = class name (`Task` for `EventTask`), column = camelCase, enums are Postgres enum types (`POST_EVENT` ↔
  `PostEvent` via `UpperSnakeNameTranslator`), times are `timestamp(3)` in UTC, ids are made by the app (cuid-style),
  `updatedAt` is set in `SaveChangesAsync`. When this version takes over, move schema ownership to EF migrations
  (baseline migration from the live schema) and retire Prisma.
- **Own database** for development (`nordic_events_razor`), loaded with the Node seed, so both apps can be compared on
  identical data without touching the Node dev data or the live demo.
- **Server-rendered**: Razor forms and links instead of the React SPA. Interactive pieces that need the browser
  (globe, drag and drop) will be small scripts on those pages only.
- **Access is decided on the server**: hidden tabs are not loaded, money is blanked, refused actions return 403.
- **Writes** are conditional where two people might act at once (tick a task, check someone in) so a second click
  or a second person changes nothing and adds no Activity row; every write logs to `Activity` like the Node app.
- Unported screens show as "coming next" in the sidebar and the event tabs - no dead links.

## Status
| Area | Status | Notes |
|---|---|---|
| Shell, branding, login / logout, status pages | ✅ 30 Nov | Same CSS and logos; 404 / 403 / 400 pages keep their status code |
| Dashboard | ✅ 30 Nov | Next event, numbers (each opens its rows), schedule, task queue (Overdue / Coming up / Mine / All open), recent activity. Calendar view and materials card not yet |
| Events list | ✅ 30 Nov | Search, Current / Upcoming / All / by status with counts, budget blank when money hidden |
| Event page: Overview | ✅ 1 Dec | Details in the event's time zone, Needs attention from the plan (links to the rows on ported tabs), result tile, venue contacts. Material shortages (another event holds the same stock on overlapping dates) included 1 Dec - the list matches Node's text for text |
| Event page: Tasks | ✅ 1 Dec | Filters, search, tick, add / edit / delete, several owners, add a checklist's steps (steps already there skipped) |
| Event page: Attendees | ✅ 1 Dec | Filters, search, check-in, add / edit / remove delegates, walk-ins (staff), payment fields for finance, VMS order fields locked. Name badges at `/events/{id}/badges` |
| Team access | ✅ 1 Dec | `/events/{id}/access` (presets, fine-tune per area, admin abilities, remove) and on the New event form. `Services/AccessWriter.cs`; conditional upsert, one Activity row per real change |
| Record engine | ✅ 1 Dec | `Records/` = records.js + recordForms.js: field types, required / create-only, role rules (all / own / add-only / some fields), per-event areas, money hidden, one form page `/events/{id}/records/{kind}/{rowId?}`. A new record takes the form's id, so sending it twice adds it once |
| Calc engine (`server/lib/calc/plan.js`) | ✅ 1 Dec | `Planning/PlanCalculator.cs`. Every field matches Node for 7 demo events (`PlanParityTests`, fixtures from `tools/parity/plan-fixtures.mjs`), plus a control test that a changed input is caught |
| Event page: Budget | ✅ 1 Dec | Summary, revenue, result, busiest day, venue check, cost lines by group, add / edit / remove cost lines (qty × unit price, VAT %, Approved / Paid for Finance only). Hidden without money access |
| Create / edit event, status | ✅ 1 Dec | `/events/new`, `/events/{id}/edit`: the wizard's four sections on one form; same validation messages, local times, new venue, lead brand, card colour (from the brand tokens), starting tasks from the checklist (late steps due today with a note), event lead on the guest list, open tasks move with the start. Status picker on the event page. Moving dates or reopening an event runs the stock check (1 Dec; same outcome as Node, checked by event-form.cjs). Team access on create ✅. Checklist editing: next |
| Tasks page | ✅ 1 Dec | `/tasks`: every task you may see, views with counts (My tasks, All open, Coming up, Overdue, Due in 7 days, No owner, Done), search, event / owner / area filters, tick, delegate ticked tasks (add / only owner / take off / nobody), add a task to an event and come back. Counts and tick / delegate rights match Node's `/tasks` for 7 logins (`tools/parity/tasks.cjs`) |
| Staff | ✅ 1 Dec | `/staff`: the team directory with team & base, upcoming events (open their Staff & travel tab), dietary needs and what each login can do; search, team filter, "has an upcoming event". Same people and counts as Node (`tools/parity/directory.cjs`) |
| Speakers | ✅ 1 Dec | `/speakers`: directory with bio, topics, contacts and events; add / edit / remove (`/speakers/new`, `/speakers/{id}`); a speaker on an event can't be removed; viewers read only |
| Event page: Staff & travel | ✅ 1 Dec | Views People / Attendance & dinner / Hotels / Hotel nights / Flights & trains / Travel & fees, the three booking filters from Needs attention, search, group and status filters. Add / edit people (team member, directory speaker, new speaker, anyone), hotel stays, hotels, travel bookings; Yes / No / TBC cells change with a click (same rules as the form; staff change only their own row) |
| Event page: Agenda & speakers | ✅ 1 Dec | Run of show by day in the event's time zone, clash / no slides / no speaker filters, add / edit sessions with speakers, slides and recorded with a click, speaker checklist; searchable, printable team run sheet (attendee programme removed 2 Dec) |
| Event page: Food | ✅ 1 Dec | Catering orders (total = headcount × price per head unless typed), dietary needs of team and speakers |
| Event page: Event materials | ✅ 1 Dec | Materials list in sections (glance tiles, filters, packing zones, quantity / have / where / status changed in the list), "booked by another event" with who and how many are free, add from the catalogue (`/events/{id}/catalogue`, availability for the event's dates), free-text items, day boxes, dispatch and check-in (returned / damaged / missing, unused counted back, stock adjusted), supplements for sale with a pick list, boxes & shipments linked to the tracker, waybills and Send boxes. Catalogue stock is protected by `Services/MaterialBookings.cs` (port of material-bookings.js): a change that leaves any day short is refused; only the override login (`MATERIAL_CLASH_OVERRIDE_USERNAME`, default susy) can approve. "Start from another event's list": next |
| Event page: Pricing & orders | ✅ 1 Dec | Event offers (promo codes), orders taken (read-only, as in Node), stand grid and paying exhibitors; finance changes invoiced / paid / fee only |
| Event page: Post-event | ✅ 1 Dec | Lead tiles, leads (status changed in the list, follow-up overdue), lessons learned, venue and supplier ratings (rate another supplier) |
| Event page: Files & notes | ✅ 1 Dec | Shared document links with add and remove controls and activity entries. Team notes (a note sent twice is posted once). |
| Event settings | ✅ 1 Dec | `/events/{id}/settings` ("Settings" on the event, "VAT & rates" for finance): venue, packages, hotels & dinner, VAT & exchange rates, VMS ticket product, delivery, stock for sale. Finance changes only the rate fields; one activity line naming what changed; unchanged dates stay as stored. The budget follows (result checked against Node after a change, `tools/parity/settings.cjs`). Agenda "Mark as final" / "Unlock" |
| Checklists | ✅ 1 Dec | `/checklists` (from Tasks and the event's Tasks tab): the starting tasks per event type and the default list; managers add / copy / edit / delete checklists and steps (timing kept consistent with before / during / after) |
| Dashboard task numbers | ✅ 1 Dec | Open tasks / Overdue tasks open the Tasks page with that view, showing the same number |
| Event desk | Removed 2 Dec | Ryan's call: no badge-scanning desk, offline queue or session attendance (CPD). Check-in stays as the button on the Attendees tab; `/events/{id}/badges` still prints A6 badges and marks them printed. |
| Catalogue & warehouse | ✅ | Browse and edit catalogue items, count and move stock, create printable lists and open dispatch/returns directly from the warehouse queues. The catalogue groups search, filters, event planning and packing checklists in one panel. Picking keeps the destination and an exit above the cards. Add feedback appears on the item, and returning from item details keeps the original filters. Checked the controls and section links in Chrome at desktop and mobile widths. |
| Box tracker | ✅ | `/boxes` has searchable tags, event and status filters, the original interactive world globe beside the Europe close-up (pinch / scroll zooms towards the pointer up to 24×; clicking a number flies in on that region or place), place filters, shipment routes, origin and destination in the box list, linked movement history, box photos from the catalogue, and arrival confirmation with damage notes. |
| Shipping | ✅ | `/shipping` handles draft shipment → waybill and labels → collection and tracking → delivery. The sender and receiver use known locations and venue details. Individual arrivals work from either Shipping or Box tracker. Partial arrivals leave the shipment in transit. Courier booking remains a separate step. |
| Design requests | ✅ | `/design` groups requests by status, with event and catalogue links, search, picture uploads and downloads, and shortcuts from Event materials and catalogue items. Catalogue-driven requests are visible on the same board. |
| Suppliers & venues | ✅ 1 Dec | `/suppliers` (Suppliers / Venues, search, kind and country chips, preferred only), `/suppliers/{id}` (events used on, budget lines and catering orders, spend per currency only where the person sees that event's money, contact, reviews after events), `/venues/{id}` (events here with registrations and scorecard link, on-the-day details, map link). Add / edit / remove at `/suppliers/new`, `/suppliers/{id}/edit`, `/venues/new`, `/venues/{id}/edit` (`Pages/Suppliers/Edit`, fields in `SupplierDirectory`): suppliers for admins, event managers and finance, venues for admins and event managers; same checks as directory.js (email, website, 1-5 stars, coordinates); a venue events use can't be removed; a form sent twice adds once. Spend per supplier matches Node's `/suppliers` for finance |
| Pricing | ✅ | Pricing & print brings together price sheets and catalogue packing checklists. Event price sheets use compact A4-friendly rows, highlight event prices, and show an ordering QR when `Pricing__OrderUrls__<event-slug>` is set to the event’s HTTPS ordering link. |
| Reports & ROI | ✅ (admins only from 2 Dec) | `/reports` compares events and groups money by currency. Each scorecard uses the existing planning calculator and links to attendance, lessons learned, reviews and budget. Paid event orders use the event’s exchange rates, and event access applies to each section. |
| Attendee hub | Removed 2 Dec | Attendees use the existing delegates website. Hub code, ratings and the `/attendee` link are gone; the old `attendee_hub` tables are left in the database, unused. |
| Feedback | Removed 2 Dec | Delegate feedback is collected on paper sheets, so the Post-event Feedback list, ratings, NPS and the Reports rating column are gone. The `Feedback` table stays in the shared schema, unused. |
| Offer sheets | ✅ 2 Dec | Pricing & checklists → Offer sheets (`/pricing/offers`, also from the event's Pricing & orders tab). Supplement special offers ("View All Supplements", A4, flows onto more pages): every product in the event's Supplements at the event with manufacturer, size, RRP incl. VAT and event price (same maths as the event's stock), lead manufacturers first, footnote with the event's VAT and discount, order QR (sheet link or the event's ordering page); uses `wwwroot/brand/nordic-health.png` when that file is added. Plus two designs from the design team's sheets: Test package offers (A3 poster + A4 pricing & order form; buy 5 / buy 10 at a % off the practitioner price, worked out and rounded, with per-package overrides and add-ons such as Zonulin) and Genetic test special offers (A4 flyer + A4 order sheet; single tests, all-3 bundle with its saving, value add-ons, footnotes). Each event makes its own copy, edits it and prints (named print pages: A3 / A4). Package and test names are the real ones; prices in the templates are demo figures (project rule). Optional https payment link prints as a QR code. Seeing a sheet needs the event's money and Pricing & orders; editing needs to edit Pricing & orders. Own schema `offer_sheets` (`db/2026-12-02-offer-sheets.sql`). |
| View as an example account | ✅ 2 Dec | Account menu (top right) for admins: switch to any demo login (`@nordic.demo`, password `demo1234`) to show each level of access - Admin, Event manager, Staff, Staff with custom per-event access, Finance, Viewer - each with a one-line summary and their custom event access. A strip under the top bar says who you're viewing as, with "Back to …". Only admins (or a session an admin switched) can switch, only to active example accounts; every switch is in the activity log (`Security/ExampleAccounts.cs`, `/account/switch`). Real accounts are never offered; `NORDIC_EVENTS_EXAMPLE_ACCOUNTS=off` turns it off. |
| Shipping | Coming next (2 Dec) | Ryan's call: Shipping will be its own module. Sidebar shows "Shipping · coming next"; the Send boxes / Shipments buttons are hidden on the Box tracker and Event materials. The pages and data are kept for when the module is built. |
| Design requests (simplified) | ✅ 2 Dec | A request is a title, which event, notes and pictures (view / download); the design is done outside the system. The status board became a grid of cards; type, status, needed-by, markets, copies and designer are no longer shown or edited (old values are kept in the database). |
| Pricing & checklists | ✅ 2 Dec | Sidebar "Pricing & print" renamed; Packing checklists live there only (removed from the Catalogue tabs). |
| Delegate guide & staff handbook | ✅ 2 Dec | `/events/{id}/guides` (Event tools, and Agenda): the Copenhagen 2026 guides rebuilt in the system. Programme (with Now / Next in the event's time zone), speakers, dates, venue, staff hotels with who stays there, team with days and duties, event leads and venue contact come live from the event; the rest is text each event edits (`/events/{id}/guides/{kind}/edit`, started from `Services/Guides/GuideTemplates.cs`, names taken out, city-specific bits as [To confirm]). Each guide has its own secret link `/guide/{token}` (no login, off by default, can be turned off or replaced), `noindex`, and an open page offers a refresh when anything changes. Delegates see only sessions ticked "Show in the delegate guide" (never set-up / pack-down). Downloads are picked from Files & notes. Stored in its own schema `event_guides` (`db/2026-12-02-event-guides.sql`) so Prisma pushes never touch it. Saves are conditional (two editors → the second is told). Checked with `GuideTests` and a browser run: edit, conflict, link on / off, logged-out view, download. |
| Deploy | ✅ 1 Dec | https://razor-production-ec491ace.up.railway.app - Railway project `nordic-events`, service `razor` (deploys every push to `main` of GitHub `nordic-events-razor`; `Dockerfile` runs the tests in the build; health check `/health`), database `Postgres-razor`, and `razor-db-setup` (runs the Node repo's prepare-db against Postgres-razor on each Node push, then stops - keeps the shared schema and demo data in step). Logins end when the service redeploys (sign-in keys are not kept between deploys yet) |

## Staff profiles, travel quick edits and pricing

- Staff directory links to `/staff/{id}`; admins can add staff accounts. Admins and event managers can edit profiles. The person and those roles can see the planning notes. Photos can be uploaded or linked.
- Speakers have a separate read-only detail page with photo, biography and event links. Existing editors can upload or link a photo from the edit form.
- Speaker profiles store country, an optional default fee and its currency. Admins, event managers and Finance can see and edit the default fee. A new assignment carries the country and uses the default fee only if the event currency matches and no fee is entered. The assignment fee feeds the existing budget. Existing assignments keep their agreed fees.
- Event rosters show photos and let permitted users change attendance status, accommodation, hotel, travel mode and arrival from the list. Arrival and departure are editable in Travel & fees. All updates go through the existing record rules.
- The standalone Upcoming events dashboard shortcut has been removed. The filter remains on the Events page, and the staff assignment filter is grouped with staff search and team.
- The dashboard schedule and task section use colour from the brand tokens. Catalogue details show an explicit placeholder when the source image is missing or fails.
- Pricing is available at `/pricing`, with filterable saved lists and a print layout. The event sales tab links to the event price sheet, guarded by event access and money permissions.
- The shared Prisma schema adds optional `User.photoUrl`, `User.notes`, `Speaker.country`, `Speaker.defaultFee` and `Speaker.feeCurrency` columns. The Railway image applies [the additive database update](db/2026-12-01-staff-speaker-profiles.sql) before serving requests. On an existing local database, apply the same SQL before running the build. Keep new demo seed versions on local databases until a live demo refresh is explicitly scheduled.
- Verified on a disposable PostgreSQL seed. All 59 .NET tests passed. Chrome checked staff create/edit, uploads, the assignment filter, speaker details, mobile viewer access, roster hotel and arrival editing, global/event pricing, print action and the catalogue item route.

## How parity is checked
1. Load the Node seed into `nordic_events_razor` (README).
2. Run the Node API against the same database: `PORT=3002 DATABASE_URL=<razor db> node server/index.js` (from nordic-events).
3. Browser script `tools/parity/parity.cjs` (`cd tools/parity && npm install && npm run parity`; uses the installed Google Chrome) logs in to both and compares: dashboard numbers per login
   (demo, tom, niamh, viewer), event counts per filter and search, a task tick and a check-in done here and seen by
   the Node API, one Activity row per change even when the form is sent twice, custom access (niamh on PRACS:
   attendees and budget hidden), viewer refused with 403, phone width 390 px with no sideways scroll.
4. `dotnet test` for the pure rules (time zones incl. clock changes, access, enum names, money format, ids, login,
   anti-forgery).

5. `tools/parity/event-form.cjs`: create (new venue, Copenhagen time over the clock change, checklist), an online event with no starting tasks, the same event made by the Node API gets the same tasks and due dates, edit (tasks move with the start, activity text), status, the stock safeguard, and who may create / edit.
6. `tools/parity/records.cjs` (needs only the Razor app; reads the database through the Node repo's Prisma client): team access (add,
   fine-tune, the person's tabs follow, sent twice → one Activity row, remove), tasks (add with owners, staff edit their own, owners
   change, delete, checklist added once), delegates (email lower-cased and unique, finance payment-only, staff walk-ins), cost lines
   (qty × unit price, VAT %, Paid is Finance only), viewer refused, browser consoles clean.
7. `tools/parity/tabs.cjs` (Razor app only): Staff & travel (add a guest, one-click day, own-row rule, hotel nights, travel checks),
   agenda (local time → UTC, speakers, slides click), food (total worked out), stands and finance fields, offers, leads (status in
   the list), lessons, ratings, a note sent twice posted once, materials (free-text item, quantity in the list, a booking that
   would leave stock short refused, add from the catalogue, dispatch → check in with a damaged box taking stock down).
8. Plan parity: regenerate fixtures after changing the Node calculator or the demo data
   (`DATABASE_URL=<razor db> node tools/parity/plan-fixtures.mjs`), then `dotnet test`.

Last run 1 Dec 2026 (afternoon): every check above passed (parity, event-form, records, tasks, tabs, 53 unit tests), and every tab,
sub-view and add form of six events opened for five logins (demo, laura, niamh, grace, viewer: 1,080 pages, all 200 or 403, no
server errors, consoles clean).

Earlier run 1 Dec 2026: all of the above passed, plus the Budget tab result and Needs attention list against the Node
API for Copenhagen 2027, PRACS and the Manchester roadshow; no server errors in the log.
