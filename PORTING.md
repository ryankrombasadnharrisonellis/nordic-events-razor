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
  (Event desk scanning and offline queue, globe, drag and drop) will be small scripts on those pages only.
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
| Event page: Overview | ✅ 1 Dec | Details in the event's time zone, Needs attention from the plan (links to the rows on ported tabs), result tile, venue contacts. Material-shortage warnings (added outside the plan in Node) not yet |
| Event page: Tasks | ✅ 1 Dec | Filters, search, tick, add / edit / delete, several owners, add a checklist's steps (steps already there skipped) |
| Event page: Attendees | ✅ 1 Dec | Filters, search, check-in, add / edit / remove delegates, walk-ins (staff), payment fields for finance, VMS order fields locked. Event desk (scan, badges, CPD, offline queue) next |
| Team access | ✅ 1 Dec | `/events/{id}/access` (presets, fine-tune per area, admin abilities, remove) and on the New event form. `Services/AccessWriter.cs`; conditional upsert, one Activity row per real change |
| Record engine | ✅ 1 Dec | `Records/` = records.js + recordForms.js: field types, required / create-only, role rules (all / own / add-only / some fields), per-event areas, money hidden, one form page `/events/{id}/records/{kind}/{rowId?}`. A new record takes the form's id, so sending it twice adds it once |
| Calc engine (`server/lib/calc/plan.js`) | ✅ 1 Dec | `Planning/PlanCalculator.cs`. Every field matches Node for 7 demo events (`PlanParityTests`, fixtures from `tools/parity/plan-fixtures.mjs`), plus a control test that a changed input is caught |
| Event page: Budget | ✅ 1 Dec | Summary, revenue, result, busiest day, venue check, cost lines by group, add / edit / remove cost lines (qty × unit price, VAT %, Approved / Paid for Finance only). Hidden without money access |
| Create / edit event, status | ✅ 1 Dec | `/events/new`, `/events/{id}/edit`: the wizard's four sections on one form; same validation messages, local times, new venue, lead brand, card colour (from the brand tokens), starting tasks from the checklist (late steps due today with a note), event lead on the guest list, open tasks move with the start. Status picker on the event page. Moving dates (or reopening) an event with catalogue stock booked is refused until the stock check is ported. Team access on create ✅. Checklist editing: next |
| Tasks page | ✅ 1 Dec | `/tasks`: every task you may see, views with counts (My tasks, All open, Coming up, Overdue, Due in 7 days, No owner, Done), search, event / owner / area filters, tick, delegate ticked tasks (add / only owner / take off / nobody), add a task to an event and come back. Counts and tick / delegate rights match Node's `/tasks` for 7 logins (`tools/parity/tasks.cjs`) |
| Staff, Speakers | ⏳ | |
| Event tabs: Staff & travel, Agenda & speakers, Food, Event materials, Budget, Pricing & orders, Post-event, Files & notes | ⏳ | |
| Event desk (Phase 2 in the Node app) | ⏳ | Same endpoint rules: device refs, earliest time wins, separate session attendance |
| Catalogue & warehouse, Box tracker, Shipping, Design requests | ⏳ | |
| Pricing, Suppliers & venues, Reports & ROI | ⏳ | |
| Deploy | ✅ 1 Dec | https://razor-production-ec491ace.up.railway.app - Railway project `nordic-events`, service `razor` (deploys every push to `main` of GitHub `nordic-events-razor`; `Dockerfile` runs the tests in the build; health check `/health`), database `Postgres-razor`, and `razor-db-setup` (runs the Node repo's prepare-db against Postgres-razor on each Node push, then stops - keeps the shared schema and demo data in step). Logins end when the service redeploys (sign-in keys are not kept between deploys yet) |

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
7. Plan parity: regenerate fixtures after changing the Node calculator or the demo data
   (`DATABASE_URL=<razor db> node tools/parity/plan-fixtures.mjs`), then `dotnet test`.

Last run 1 Dec 2026: all of the above passed, plus the Budget tab result and Needs attention list against the Node
API for Copenhagen 2027, PRACS and the Manchester roadshow; no server errors in the log.
