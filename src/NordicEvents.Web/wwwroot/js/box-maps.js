import { geoArea, geoCentroid, geoDistance, geoEqualEarth, geoGraticule10, geoOrthographic, geoPath } from '../lib/d3-globe.js';
import geo from './box-outlines.js';
import { declutter, europeXY, mapCountry, worldXY } from './box-projections.js';

const root = document.querySelector('[data-box-maps]');
const { rows, region } = JSON.parse(document.getElementById('box-map-data').textContent);
const get = (selector) => root.querySelector(selector);
const layout = get('.kit-map-layout');
const globe = get('.kit-globe');
const drawing = get('[data-globe-drawing]');
const close = get('[data-map-close]');
const inventory = [...document.querySelectorAll('[data-box-place]')];
const hasPoint = ({ lat, lng }) => Number.isFinite(lat) && Number.isFinite(lng) && Math.abs(lat) <= 90 && Math.abs(lng) <= 180;
const inEurope = ({ lat, lng }) => lat >= 34 && lat <= 73 && lng >= -26 && lng <= 45;
const inMiddleEast = ({ lat, lng }) => lat >= 12 && lat <= 42 && lng >= 32 && lng <= 63;
const regionOf = (p) => {
  if (inEurope(p)) return 'Europe';
  if (p.lng < -30) return 'Americas';
  if (inMiddleEast(p)) return 'Middle East';
  if (p.lat < 37 && p.lng < 55) return 'Africa';
  if (p.lat < 0 && p.lng >= 110) return 'Oceania';
  return 'Asia';
};
function groupBy(items, key) {
  const groups = new Map();
  for (const item of items) {
    const name = key(item);
    if (!groups.has(name)) groups.set(name, []);
    groups.get(name).push(item);
  }
  return groups;
}
const places = [...groupBy(rows, (row) => row.name)].map(([name, boxes]) => {
  const point = boxes.find(hasPoint) || boxes[0];
  return { ...point, name, country: mapCountry(point.country), count: boxes.length, statuses: groupBy(boxes, (row) => row.status) };
});
const plotted = places.filter(hasPoint);
const regions = groupBy(plotted, regionOf);
const markers = [...regions].map(([name, points]) => ({
  name,
  coordinates: geoCentroid({ type: 'MultiPoint', coordinates: points.map((p) => [p.lng, p.lat]) }),
  count: points.reduce((sum, p) => sum + p.count, 0)
}));
const routes = new Map();
for (const from of rows) {
  if (!from.destination || !hasPoint(from) || from.destination.locationName === from.name) continue;
  const to = hasPoint(from.destination) ? from.destination : plotted.find((p) => p.name === from.destination.locationName);
  if (!to) continue;
  const key = from.name + ' → ' + from.destination.locationName;
  routes.set(key, { key, from, to, attention: from.attention || routes.get(key)?.attention });
}

// Reproject the original Equal Earth outlines back to longitude and latitude for the globe.
const outlineProjection = geoEqualEarth().rotate([-11, 0]).scale(184.73).translate([500, 243.4]);
const world = {
  type: 'MultiPolygon',
  coordinates: geo.world.flatMap(({ d }) => {
    const polygons = [];
    for (const ring of d.match(/M[^Z]+Z/g) || []) {
      const coordinates = Array.from(ring.matchAll(/(-?[\d.]+),(-?[\d.]+)/g), ([, x, y]) => outlineProjection.invert([Number(x), Number(y)]));
      if (coordinates.length < 3) continue;
      coordinates.push(coordinates[0]);
      if (geoArea({ type: 'Polygon', coordinates: [coordinates] }) > Math.PI * 2) {
        if (polygons.length) polygons.at(-1).push(coordinates);
      } else {
        polygons.push([coordinates]);
      }
    }
    return polygons;
  })
};
const grid = geoGraticule10();
const defaultCenter = [12, 29];
// Close-ups you can pick. Europe is the standard one (fitted to its boxes); the Americas and the Middle East always
// show the whole area ([south, west, north, east]), boxes or not. Any other area with boxes is added after them.
const VIEWS = [
  { name: 'Europe' },
  { name: 'Americas', box: [-56, -168, 72, -34] },
  { name: 'Middle East', box: [12, 32, 40, 62] }
];
const views = [...VIEWS, ...[...regions.keys()].filter((name) => !VIEWS.some((v) => v.name === name)).map((name) => ({ name }))];
const viewOf = (name) => views.find((v) => v.name === name);
const OLD_NAMES = { 'North America': 'Americas', 'Latin America': 'Americas' };
let active = viewOf(OLD_NAMES[region] || region)?.name || 'Europe';
const activeCenter = () => {
  const marker = markers.find((m) => m.name === active);
  if (marker) return marker.coordinates;
  const box = viewOf(active)?.box;
  return box ? [(box[1] + box[3]) / 2, (box[0] + box[2]) / 2] : defaultCenter;
};
let center = activeCenter();
let zoom = 1;
let closeFrame;
let closeZoom = 1;
let place = null;
let drag;
let frameRequest;
let flight;
const MAX_ZOOM = 24;
const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;
const clamp = (n, low, high) => Math.max(low, Math.min(high, n));
const wrapLng = (lng) => ((lng + 180) % 360 + 360) % 360 - 180;
const globeProjection = (c, z) => geoOrthographic().scale(154 * z).translate([180, 180]).rotate([-c[0], -c[1]]).clipAngle(90).precision(.65);

function svg(tag, attributes = {}, text) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, value);
  if (text !== undefined) node.textContent = text;
  return node;
}

function button(label, className, pressed, action) {
  const node = document.createElement('button');
  node.type = 'button';
  node.className = className;
  node.textContent = label;
  node.setAttribute('aria-pressed', pressed);
  node.addEventListener('click', action);
  return node;
}

function pin({ name, count, statuses }, x, y, radius, label, selected, action) {
  const g = svg('g', { class: 'kit-map-pin' + (selected ? ' active' : ''), tabindex: 0, role: 'button',
    'aria-label': name + ', ' + count + ' items', 'aria-pressed': selected, 'data-map-pin': '' });
  const breakdown = statuses ? [...statuses.values()].map((items) => items.length + ' ' + items[0].statusLabel.toLowerCase()) : [];
  g.append(svg('title', {}, [name, count + ' items', ...breakdown].join(' · ')));
  g.append(svg('circle', { cx: x, cy: y, r: radius }));
  let offset = 0;
  const circumference = 2 * Math.PI * radius;
  for (const [status, items] of statuses || []) {
    const segment = items.length / count * circumference;
    g.append(svg('circle', { cx: x, cy: y, r: radius, class: 'kit-status-ring kit-status-' + status,
      'stroke-dasharray': segment + ' ' + circumference, 'stroke-dashoffset': -offset, transform: 'rotate(-90 ' + x + ' ' + y + ')' }));
    offset += segment;
  }
  g.append(svg('text', { x, y, dy: '.35em', 'font-size': radius * .9 }, count));
  if (label) g.append(svg('text', { x, y: y + radius * 2.05, 'font-size': radius * .94, class: 'kit-pin-label' }, label));
  g.addEventListener('click', action);
  g.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); event.stopPropagation(); action(); }
  });
  return g;
}

function renderGlobe() {
  frameRequest = undefined;
  const radius = 154 * zoom;
  const projection = globeProjection(center, zoom);
  const path = geoPath(projection);
  const drawingParts = [svg('circle', { class: 'globe-rim', cx: 180, cy: 180, r: radius }),
    svg('path', { class: 'globe-grid', d: path(grid) }), svg('path', { class: 'globe-land', d: path(world) })];
  const detailed = zoom >= 1.5;
  for (const { from, to, attention } of routes.values()) {
    if (!detailed && regionOf(from) === regionOf(to)) continue;
    const d = path({ type: 'LineString', coordinates: [[from.lng, from.lat], [to.lng, to.lat]] });
    if (d) drawingParts.push(svg('path', { class: 'bx-arc' + (attention ? ' problem' : ''), d }));
  }
  const visible = (detailed ? plotted : markers).map((marker) => {
    const coordinates = detailed ? [marker.lng, marker.lat] : marker.coordinates;
    return { ...marker, coordinates };
  }).filter((marker) => geoDistance(center, marker.coordinates) < Math.PI / 2 - .055).map((marker) => {
    const [x, y] = projection(marker.coordinates);
    return { ...marker, x, y };
  }).filter(({ x, y }) => x > 12 && x < 348 && y > 12 && y < 332);
  const focused = document.activeElement?.closest('[data-map-pin]')?.getAttribute('aria-label');
  const positions = declutter(visible, detailed ? 38 : 39);
  for (const marker of positions) {
    const x = Math.max(14, Math.min(346, marker.bx));
    const y = Math.max(14, Math.min(330, marker.by));
    if (Math.hypot(x - marker.x, y - marker.y) > 1)
      drawingParts.push(svg('line', { x1: marker.x, y1: marker.y, x2: x, y2: y, class: 'bx-lead' }));
    const label = detailed && marker.city && visible.filter((p) => p.city === marker.city).length === 1 ? marker.city : null;
    const selected = detailed ? marker.name === place : marker.name === active;
    const node = pin(marker, x, y, detailed ? 10 : 13, label, selected,
      () => detailed ? zoomToPlace(marker) : zoomToRegion(marker));
    if (detailed) node.dataset.placeName = marker.name;
    drawingParts.push(node);
  }
  drawing.replaceChildren(...drawingParts);
  if (focused && document.activeElement === document.body)
    ([...drawing.querySelectorAll('[data-map-pin]')].find((node) => node.getAttribute('aria-label') === focused) || globe).focus();
  get('[data-globe-zoom]').textContent = Math.round(zoom * 10) / 10 + '×';
  get('[data-map-action="out"]').disabled = zoom <= 1;
  get('[data-map-action="in"]').disabled = zoom >= MAX_ZOOM;
}

function redraw() {
  if (frameRequest === undefined) frameRequest = requestAnimationFrame(renderGlobe);
}

// Every close-up has the Europe map's shape, so the panel keeps its size when you switch area
const CLOSE_RATIO = 640 / 495;
function fit(points, width, height, minWidth, padX = 85, padY = 75, centred = false) {
  const xs = points.map(({ x }) => x), ys = points.map(({ y }) => y);
  const left = Math.min(...xs), right = Math.max(...xs), top = Math.min(...ys), bottom = Math.max(...ys);
  const ratio = CLOSE_RATIO;
  const w = Math.min(width, height * ratio, Math.max(minWidth, right - left + padX, (bottom - top + padY) * ratio));
  const h = w / ratio;
  // A whole area stays centred (sea past the map's edge); a fit to boxes stays on the map
  if (centred) return [(left + right - w) / 2, (top + bottom - h) / 2, w, h];
  return [Math.max(0, Math.min(width - w, (left + right - w) / 2)), Math.max(0, Math.min(height - h, (top + bottom - h) / 2)), w, h];
}

const inventorySection = document.getElementById('box-inventory');
const inventoryTitle = inventorySection.querySelector('[data-box-inventory-title]');
const clearPlace = inventorySection.querySelector('[data-box-clear-place]');
const inventoryHeading = inventoryTitle.textContent;

function selectPlace(name, jump = false) {
  place = jump ? name : place === name ? null : name;
  for (const row of inventory) row.hidden = place !== null && row.dataset.boxPlace !== place;
  get('[data-map-inventory]').hidden = place === null;
  clearPlace.hidden = place === null;
  inventoryTitle.textContent = place ? 'Boxes at ' + place : inventoryHeading;
  if (jump && place !== null) {
    inventoryTitle.focus({ preventScroll: true });
    inventorySection.scrollIntoView({ block: 'start' });
  }
  for (const control of root.querySelectorAll('[data-place-name]')) {
    const selected = control.dataset.placeName === place;
    control.classList.toggle('active', selected);
    control.setAttribute('aria-pressed', selected);
  }
}

function setCloseView(frame) {
  close.setAttribute('viewBox', frame.join(' '));
  get('[data-close-reset]').disabled = closeZoom === 1;
}

function magnifyClose(factor, event) {
  const nextZoom = Math.max(1, Math.min(4, closeZoom * factor));
  if (nextZoom === closeZoom) return;
  const { x, y, width, height } = close.viewBox.baseVal;
  const transform = close.getScreenCTM();
  const anchor = event && transform && Number.isFinite(event.clientX) && Number.isFinite(event.clientY)
    ? new DOMPoint(event.clientX, event.clientY).matrixTransform(transform.inverse())
    : new DOMPoint(x + width / 2, y + height / 2);
  const [left, top, fullWidth, fullHeight] = closeFrame;
  const nextWidth = fullWidth / nextZoom;
  const nextHeight = fullHeight / nextZoom;
  const nextX = anchor.x - (anchor.x - x) * nextWidth / width;
  const nextY = anchor.y - (anchor.y - y) * nextHeight / height;
  closeZoom = nextZoom;
  setCloseView([
    Math.max(left, Math.min(left + fullWidth - nextWidth, nextX)),
    Math.max(top, Math.min(top + fullHeight - nextHeight, nextY)),
    nextWidth,
    nextHeight
  ]);
}

clearPlace.addEventListener('click', () => {
  selectPlace(null);
  inventoryTitle.focus({ preventScroll: true });
});

// The edge of a [south, west, north, east] area on the world map
function edge([south, west, north, east]) {
  const out = [];
  for (let i = 0; i <= 12; i++) {
    const lat = south + (north - south) * i / 12, lng = west + (east - west) * i / 12;
    out.push(worldXY(lat, west), worldXY(lat, east), worldXY(south, lng), worldXY(north, lng));
  }
  return out.map(([x, y]) => ({ x, y }));
}

function renderRegion() {
  get('[data-map-region]').textContent = active + ' close-up';
  close.setAttribute('aria-label', active + ' kit locations');
  const regional = regions.get(active) || [];
  const view = viewOf(active) || { name: active };
  const europe = active === 'Europe';
  const project = europe ? europeXY : worldXY;
  const point = (p) => { const [x, y] = project(p.lat, p.lng); return { ...p, x, y }; };
  const points = regional.map(point);
  const localRoutes = [...routes.values()].filter(({ from, to }) => regionOf(from) === active && regionOf(to) === active)
    .map((route) => ({ ...route, from: point(route.from), to: point(route.to) }));
  {
    const spots = [...points, ...localRoutes.map((r) => r.to)];
    const frame = view.box ? fit([...edge(view.box), ...spots], 1000, 435, 0, 6, 6, true)
      : spots.length ? fit(spots, europe ? 640 : 1000, europe ? 495 : 435, europe ? 230 : 145)
      : [0, 0, 640, 495];
    const unit = frame[2] / 640;
    closeFrame = frame;
    closeZoom = 1;
    setCloseView(frame);
    const stocked = new Set(regional.map((p) => p.country));
    const children = (europe ? geo.europe : geo.world).map(({ n, d }) => svg('path', { d, class: 'kit-map-country' + (stocked.has(n) ? ' stocked' : '') }));
    for (const { key, from, to, attention } of localRoutes) {
      children.push(svg('path', { d: 'M' + from.x + ',' + from.y + ' Q' + (from.x + to.x) / 2 + ',' + ((from.y + to.y) / 2 - 24 * unit) + ' ' + to.x + ',' + to.y,
        class: 'bx-arc' + (attention ? ' problem' : '') }));
      const end = svg('circle', { cx: to.x, cy: to.y, r: 5 * unit, class: 'kit-route-end' });
      end.append(svg('title', {}, key));
      children.push(end);
    }
    for (const marker of declutter(points, 31 * unit)) {
      children.push(svg('line', { x1: marker.x, y1: marker.y, x2: marker.bx, y2: marker.by, class: 'bx-lead' }));
      const label = points.filter((p) => p.city === marker.city).length === 1 ? marker.city : null;
      const node = pin(marker, marker.bx, marker.by, 11 * unit, label, false, () => selectPlace(marker.name));
      node.dataset.placeName = marker.name;
      children.push(node);
    }
    close.replaceChildren(...children);
  }
  const list = [...regional, ...places.filter((p) => !hasPoint(p))].map((p) => {
    const node = button('', 'kit-place', false, () => selectPlace(p.name, true));
    node.dataset.placeName = p.name;
    const description = document.createElement('span');
    const name = document.createElement('strong');
    const detail = document.createElement('small');
    const count = document.createElement('b');
    name.textContent = p.name;
    detail.textContent = [p.city, p.country, !hasPoint(p) && 'No map pin'].filter(Boolean).join(' · ');
    count.textContent = p.count;
    description.append(name, detail);
    node.append(description, count);
    return node;
  });
  if (!list.length) {
    const none = document.createElement('p');
    none.className = 'muted small';
    none.textContent = 'No boxes in ' + (active === 'Americas' || active === 'Middle East' ? 'the ' : '') + active + ' match these filters.';
    list.push(none);
  }
  get('[data-map-places]').replaceChildren(...list);
  get('[data-map-routes]').hidden = !localRoutes.length && ![...routes.values()].some(({ from, to }) => regionOf(from) !== regionOf(to));
}

function expand(value) {
  layout.classList.toggle('globe-expanded', value);
  const control = get('[data-map-action="expand"]');
  control.setAttribute('aria-expanded', value);
  control.textContent = value ? 'Shrink globe' : 'Expand globe';
}

function selectRegion(name, recenter = true) {
  selectPlace(null);
  active = name;
  if (recenter) center = activeCenter();
  expand(false);
  for (const control of get('[data-map-regions]').children) {
    const selected = control.dataset.region === active;
    control.classList.toggle('active', selected);
    control.setAttribute('aria-pressed', selected);
  }
  renderRegion();
  redraw();
}

function stopFlight() {
  if (flight !== undefined) cancelAnimationFrame(flight);
  flight = undefined;
}

function turn(x, y) {
  stopFlight();
  center = [wrapLng(center[0] + x), clamp(center[1] + y, -85, 85)];
  redraw();
}

// Where the pointer is, in the globe's own coordinates (null for buttons and keys)
function globePoint(event) {
  const matrix = globe.getScreenCTM();
  if (!event || !matrix || !Number.isFinite(event.clientX) || !Number.isFinite(event.clientY)) return null;
  const { x, y } = new DOMPoint(event.clientX, event.clientY).matrixTransform(matrix.inverse());
  return [x, y];
}

// Zoom in or out; with a pointer, the place under it stays under it (so you zoom towards what you point at)
function magnify(factor, event) {
  stopFlight();
  const next = clamp(zoom * factor, 1, MAX_ZOOM);
  if (next === zoom) return;
  const at = globePoint(event);
  const target = at && globeProjection(center, zoom).invert(at);
  if (target && target.every(Number.isFinite) && geoDistance(center, target) < Math.PI / 2) {
    let c = center;
    for (let i = 0; i < 4; i++) {
      const landed = globeProjection(c, next).invert(at);
      if (!landed || !landed.every(Number.isFinite)) break;
      c = [wrapLng(c[0] + wrapLng(target[0] - landed[0])), clamp(c[1] + target[1] - landed[1], -85, 85)];
    }
    center = c;
  }
  zoom = next;
  redraw();
}

// Glide the globe to a spot and zoom level
function flyTo(to, toZoom) {
  stopFlight();
  const from = center, fromZoom = zoom, end = clamp(toZoom, 1, MAX_ZOOM);
  const turnBy = wrapLng(to[0] - from[0]);
  if (reduceMotion) { center = [wrapLng(to[0]), to[1]]; zoom = end; redraw(); return; }
  const start = performance.now();
  const step = (now) => {
    const t = Math.min(1, (now - start) / 600);
    const e = t < .5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    center = [wrapLng(from[0] + turnBy * e), from[1] + (to[1] - from[1]) * e];
    zoom = fromZoom * Math.pow(end / fromZoom, e);
    renderGlobe();
    flight = t < 1 ? requestAnimationFrame(step) : undefined;
  };
  flight = requestAnimationFrame(step);
}

// A region's number: open its close-up and zoom the globe until its places fit
function zoomToRegion(marker) {
  const points = (regions.get(marker.name) || []).map((p) => [p.lng, p.lat]);
  const spread = Math.max(0, ...points.map((p) => geoDistance(marker.coordinates, p)));
  const fitZoom = spread < .005 ? 10 : 120 / (154 * Math.sin(Math.min(spread, 1.3)));
  selectRegion(marker.name, false);
  flyTo(marker.coordinates, clamp(fitZoom, 2, 12));
}

// A place's number: zoom in on it (overlapping numbers split apart) and show its boxes
function zoomToPlace(marker) {
  const wasPicked = place === marker.name;
  selectPlace(marker.name);
  if (!wasPicked) flyTo([marker.lng, marker.lat], Math.max(zoom * 2.5, 5));
}

globe.addEventListener('pointerdown', (event) => {
  if (event.button !== 0 || drag || event.target.closest('[data-map-pin]')) return;
  stopFlight();
  drag = { id: event.pointerId, x: event.clientX, y: event.clientY, degrees: 175 / globe.getBoundingClientRect().width / zoom };
  globe.setPointerCapture(event.pointerId);
  globe.classList.add('dragging');
});
globe.addEventListener('pointermove', (event) => {
  if (event.pointerId !== drag?.id) return;
  turn((drag.x - event.clientX) * drag.degrees, (event.clientY - drag.y) * drag.degrees);
  drag.x = event.clientX;
  drag.y = event.clientY;
});
for (const type of ['pointerup', 'pointercancel', 'lostpointercapture']) {
  globe.addEventListener(type, (event) => {
    if (event.pointerId !== drag?.id) return;
    drag = undefined;
    globe.classList.remove('dragging');
  });
}
function bindMapZoom(surface, applyZoom) {
  let gestureScale;
  surface.addEventListener('wheel', (event) => {
    const mode = event.deltaMode;
    if (!event.deltaY) return;
    event.preventDefault();
    if (gestureScale !== undefined) return;
    const pixels = event.deltaY * (mode === 1 ? 16 : mode === 2 ? surface.clientHeight : 1);
    // Trackpads send many small steps (pinch arrives with ctrlKey); a mouse wheel sends big ones, so cap each step
    applyZoom(clamp(Math.exp(-pixels * (event.ctrlKey ? .05 : .014)), 1 / 1.7, 1.7), event);
  }, { passive: false });
  // Safari reports trackpad pinches as gesture events with a scale relative to the start.
  surface.addEventListener('gesturestart', (event) => {
    event.preventDefault();
    gestureScale = 1;
  }, { passive: false });
  surface.addEventListener('gesturechange', (event) => {
    event.preventDefault();
    if (!Number.isFinite(event.scale) || event.scale <= 0) return;
    applyZoom(Math.pow(event.scale / (gestureScale ?? 1), 4), event);
    gestureScale = event.scale;
  }, { passive: false });
  surface.addEventListener('gestureend', (event) => {
    event.preventDefault();
    gestureScale = undefined;
  }, { passive: false });
}

bindMapZoom(globe, magnify);
bindMapZoom(close, magnifyClose);
close.addEventListener('keydown', (event) => {
  if (['+', '='].includes(event.key)) magnifyClose(1.5);
  else if (['-', '_'].includes(event.key)) magnifyClose(1 / 1.5);
  else return;
  event.preventDefault();
});
get('[data-close-reset]').addEventListener('click', () => {
  close.focus();
  closeZoom = 1;
  setCloseView(closeFrame);
});
globe.addEventListener('keydown', (event) => {
  const offsets = { ArrowLeft: [-18, 0], ArrowRight: [18, 0], ArrowUp: [0, 14], ArrowDown: [0, -14] };
  if (['+', '='].includes(event.key)) magnify(2);
  else if (['-', '_'].includes(event.key)) magnify(1 / 2);
  else if (offsets[event.key]) turn(...offsets[event.key].map((d) => d / zoom));
  else return;
  event.preventDefault();
});
const actions = {
  expand: () => expand(!layout.classList.contains('globe-expanded')),
  west: () => turn(-35, 0),
  east: () => turn(35, 0),
  recenter: () => flyTo(activeCenter(), 1),
  in: () => magnify(2),
  out: () => magnify(1 / 2)
};
for (const control of root.querySelectorAll('[data-map-action]')) control.addEventListener('click', actions[control.dataset.mapAction]);
for (const view of views) {
  const selected = view.name === active;
  const count = markers.find((m) => m.name === view.name)?.count;
  const node = button(view.name + (count ? ' ' + count : ''), 'chip kit-region' + (selected ? ' active' : ''), selected, () => selectRegion(view.name));
  node.dataset.region = view.name;
  node.title = count ? count + ' boxes here' : 'No boxes here at the moment';
  get('[data-map-regions]').append(node);
}
for (const [status, boxes] of groupBy(rows, (row) => row.status)) {
  const item = document.createElement('span');
  const dot = document.createElement('i');
  dot.className = 'kit-status-' + status;
  dot.setAttribute('aria-hidden', 'true');
  item.append(dot, boxes[0].statusLabel);
  get('[data-map-legend]').append(item);
}
renderRegion();
renderGlobe();
layout.hidden = false;
