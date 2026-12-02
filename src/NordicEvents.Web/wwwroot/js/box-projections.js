// Map projections that match the country outlines in assets/worldMap.js.
// World: Equal Earth centred on 11°E, viewBox 0 2 1000 435 (checked against Singapore and Hong Kong).
// Europe: Lambert azimuthal equal-area centred on 9°E 53°N, viewBox 0 0 640 495 (fitted to small countries, ~1 unit error).
const RAD = Math.PI / 180;
const A1 = 1.340264, A2 = -0.081106, A3 = 0.000893, A4 = 0.003796, M = Math.sqrt(3) / 2;

export function worldXY(lat, lng) {
  let l = lng - 11;
  if (l < -180) l += 360;
  if (l > 180) l -= 360;
  const lam = l * RAD;
  const t = Math.asin(M * Math.sin(lat * RAD));
  const t2 = t * t, t6 = t2 * t2 * t2;
  const x = (lam * Math.cos(t)) / (M * (A1 + 3 * A2 * t2 + t6 * (7 * A3 + 9 * A4 * t2)));
  const y = t * (A1 + A2 * t2 + t6 * (A3 + A4 * t2));
  const k = 184.73;
  return [500 + k * x, 243.4 - k * y];
}

const L0 = 9 * RAD, P0 = 53 * RAD;
export function europeXY(lat, lng) {
  const l = lng * RAD - L0, p = lat * RAD;
  const k = Math.sqrt(2 / (1 + Math.sin(P0) * Math.sin(p) + Math.cos(P0) * Math.cos(p) * Math.cos(l)));
  const x = k * Math.cos(p) * Math.sin(l);
  const y = k * (Math.cos(P0) * Math.sin(p) - Math.sin(P0) * Math.cos(p) * Math.cos(l));
  return [324.63 + 613.98 * x, 235.23 - 613.98 * y];
}

// Push badges apart so none overlap; each keeps a leader line back to its real spot.
export function declutter(items, gap) {
  const pts = items.map((it) => ({ ...it, bx: it.x, by: it.y }));
  for (let pass = 0; pass < 80; pass++) {
    let moved = false;
    for (let i = 0; i < pts.length; i++) {
      for (let j = i + 1; j < pts.length; j++) {
        const a = pts[i], b = pts[j];
        let dx = b.bx - a.bx, dy = b.by - a.by;
        let d = Math.hypot(dx, dy);
        if (d >= gap) continue;
        if (d < 0.01) { dx = Math.cos(i + j); dy = Math.sin(i + j); d = 1; }
        const push = (gap - d) / 2;
        a.bx -= (dx / d) * push; a.by -= (dy / d) * push;
        b.bx += (dx / d) * push; b.by += (dy / d) * push;
        moved = true;
      }
    }
    if (!moved) break;
  }
  return pts;
}

// Country names on the map differ a little from how people type them
const ALIASES = { UK: 'United Kingdom', 'Great Britain': 'United Kingdom', England: 'United Kingdom', Scotland: 'United Kingdom', Wales: 'United Kingdom', 'Northern Ireland': 'United Kingdom', US: 'USA', 'United States': 'USA', 'United States of America': 'USA', UAE: 'United Arab Emirates', Czechia: 'Czech Republic', Holland: 'Netherlands', 'The Netherlands': 'Netherlands' };
export const mapCountry = (c) => (c ? ALIASES[c.trim()] || c.trim() : null);
