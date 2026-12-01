// Saves the Node app's plan for each demo event, with the exact event data it was worked out from, as test
// fixtures for the C# PlanCalculator (tests/NordicEvents.Tests/PlanParityTests.cs).
//   DATABASE_URL=<nordic_events_razor url> NODE_APP=~/Projects/nordic-events node tools/parity/plan-fixtures.mjs
// Only fictional demo events are saved. "today" is fixed so days-to-go and overdue counts are repeatable.
import { writeFileSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { homedir } from 'node:os';

const NODE_APP = process.env.NODE_APP || join(homedir(), 'Projects', 'nordic-events');
const TODAY = new Date('2026-12-01T12:00:00.000Z');
const SLUGS = ['nordic-conference-copenhagen-2027', 'pracs-2027', 'nc-practitioner-day-cph', 'dnalife-masterclass-dublin', 'fm-expo-amsterdam-2027', 'sn-wellness-summit-2026', 'manchester-roadshow-nov-2026'];
const out = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'tests', 'NordicEvents.Tests', 'Fixtures');

const { prisma } = await import(join(NODE_APP, 'server/lib/prisma.js'));
const { detailInclude } = await import(join(NODE_APP, 'server/routes/events.js'));
const { computePlan } = await import(join(NODE_APP, 'server/lib/calc/plan.js'));

for (const slug of SLUGS) {
  const event = await prisma.event.findUnique({ where: { slug }, include: detailInclude });
  if (!event) { console.log(`skip ${slug} (not in this database)`); continue; }
  const plan = computePlan(event, TODAY);
  const fixture = JSON.parse(JSON.stringify({ today: TODAY, event, plan }));
  writeFileSync(join(out, `${slug}.json`), JSON.stringify(fixture));
  console.log(`${slug}: ${plan.budget.lines.length} budget lines, ${plan.warnings.length} warnings`);
}
await prisma.$disconnect();
process.exit(0);
