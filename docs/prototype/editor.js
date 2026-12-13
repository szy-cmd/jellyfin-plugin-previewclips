// Preview Clips: per-movie editor prototype.
// Everything here runs client-side on window.PC_DATA. In the plugin, "Re-pick", "Save" and
// "Render" call the plugin API instead of the local stand-ins marked API below.

const D = window.PC_DATA;
const $ = (id) => document.getElementById(id);

const state = {
  mode: D.override?.mode ?? 'auto',              // auto | custom | excluded
  clipLength: D.settings.clipLength,
  segmentCount: D.settings.segments,
  spoilerPct: D.settings.spoilerPct,
  segments: structuredClone(D.autoSegments),
  active: 0,
  zoom: 1,
  dirty: false,
};

// ---------------------------------------------------------------- helpers
const fmt = (s) => {
  s = Math.max(0, Math.round(s));
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60;
  return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(sec).padStart(2, '0');
};
const parseTime = (txt) => {
  const p = txt.trim().split(':').map(Number);
  if (p.some(Number.isNaN)) return null;
  return p.reduce((a, v) => a * 60 + v, 0);
};
const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
const segLen = () => state.clipLength / state.segmentCount;
const skipEnd = () => Math.max(D.settings.skipStart, D.introEnd ? D.introEnd + 5 : 0);
const spoilerAt = () => D.durationSec * state.spoilerPct / 100;
const allowedEnd = () => Math.min(spoilerAt(), D.creditsStart ? D.creditsStart - 10 : D.durationSec * 0.92);

/** CSS background for the trickplay thumbnail at time t (seconds). */
function thumbBg(t) {
  const th = D.thumb;
  const idx = clamp(Math.floor(t / th.interval), 0, th.count - 1);
  const perSheet = th.tilesX * th.tilesY;
  const sheet = Math.floor(idx / perSheet), within = idx % perSheet;
  const col = within % th.tilesX, row = Math.floor(within / th.tilesX);
  return {
    backgroundImage: `url("${th.tileUrl.replace('{i}', sheet)}")`,
    backgroundSize: `${th.tilesX * 100}% ${th.tilesY * 100}%`,
    backgroundPosition: `${(col / (th.tilesX - 1)) * 100}% ${(row / (th.tilesY - 1)) * 100}%`,
  };
}
const applyBg = (el, t) => Object.assign(el.style, thumbBg(t));

/** Mean score of a window from the coarse score curve (one value per D.scoreStep s). */
function windowScore(start, len) {
  const a = Math.floor(start / D.scoreStep), b = Math.max(a + 1, Math.ceil((start + len) / D.scoreStep));
  let sum = 0;
  for (let i = a; i < b; i++) sum += D.score[Math.min(i, D.score.length - 1)] ?? 0;
  return sum / (b - a);
}

/** API stand-in: same zone algorithm as SegmentPlanner.cs, on the coarse score curve. */
function autoPick() {
  const len = segLen(), n = state.segmentCount, gap = D.settings.minGap;
  const a = skipEnd(), b = allowedEnd(), zone = (b - a) / n;
  const out = [];
  for (let k = 0; k < n; k++) {
    const zs = a + k * zone + (k ? gap / 2 : 0);
    const ze = Math.max(zs, a + (k + 1) * zone - (k < n - 1 ? gap / 2 : 0) - len);
    let best = zs, bestV = -1;
    for (let s = zs; s <= ze; s += 1) { const v = windowScore(s, len); if (v > bestV) { bestV = v; best = s; } }
    out.push({ start: best, length: len, score: bestV });
  }
  return out;
}

// ---------------------------------------------------------------- layout
const timeline = $('pcTimeline'), scroll = $('pcScroll');
/** Zoom at which the visible width shows the opening up to just past the spoiler limit. */
const safeZoom = () => Math.max(1, D.durationSec / (allowedEnd() * 1.08));
const pxPerSec = () => timeline.clientWidth / D.durationSec;
const xOf = (t) => (t / D.durationSec) * 100 + '%';

function renderStrip() {
  timeline.style.width = state.zoom * 100 + '%';
  const strip = $('pcStrip');
  strip.textContent = '';
  const n = Math.max(8, Math.floor(timeline.clientWidth / 92));
  for (let i = 0; i < n; i++) {
    const d = document.createElement('div');
    d.className = 'th';
    applyBg(d, ((i + 0.5) / n) * D.durationSec);
    strip.appendChild(d);
  }
  renderRuler();
  $('pcZoomLabel').textContent = state.zoom === 1 ? 'Whole film' : Math.abs(state.zoom - safeZoom()) < 0.01 ? 'Spoiler-safe part' : `${+state.zoom.toFixed(1)}× zoom`;
}

function renderScore() {
  const svg = $('pcScore'), n = D.score.length;
  svg.setAttribute('viewBox', `0 0 ${n} 1`);
  let line = '';
  D.score.forEach((v, i) => { line += `${i ? 'L' : 'M'}${i} ${(1 - v).toFixed(3)} `; });
  svg.innerHTML = `<path class="area" d="${line} L${n - 1} 1 L0 1 Z"/><path class="line" d="${line}"/>`;
}

function renderRuler() {
  const r = $('pcRuler');
  r.textContent = '';
  const target = timeline.clientWidth / 110;                       // ~one label per 110 px
  const steps = [60, 120, 300, 600, 900, 1200, 1800];
  const step = steps.find((s) => D.durationSec / s <= target) ?? 3600;
  for (let t = 0; t <= D.durationSec; t += step) {
    const tick = document.createElement('div');
    tick.className = 'tick';
    tick.style.left = xOf(t);
    tick.innerHTML = `<span>${fmt(t)}</span>`;
    r.appendChild(tick);
  }
}

function renderZones() {
  const z = $('pcZones');
  const zones = [
    ['skip', 0, skipEnd(), 'Opening'],
    ['spoiler', spoilerAt(), D.creditsStart ?? D.durationSec, 'After spoiler limit'],
  ];
  if (D.creditsStart) zones.push(['credits', D.creditsStart, D.durationSec, 'Credits']);
  z.innerHTML = zones
    .filter(([, a, b]) => b > a)
    .map(([cls, a, b, label]) => `<div class="pc-zone ${cls}" style="left:${xOf(a)};width:${((b - a) / D.durationSec) * 100}%"><label>${label}</label></div>`)
    .join('');
  const h = $('pcSpoiler');
  h.style.left = xOf(spoilerAt());
  h.querySelector('span').textContent = `Spoiler limit ${Math.round(state.spoilerPct)}%`;
  h.setAttribute('aria-valuenow', Math.round(state.spoilerPct));
}

function isUnsafe(s) { return s.start < skipEnd() || s.start + s.length > allowedEnd(); }

function renderSegments() {
  const layer = $('pcSegLayer');
  layer.textContent = '';
  state.segments.forEach((s, i) => {
    const el = document.createElement('div');
    el.className = 'pc-seg' + (i === state.active ? ' active' : '') + (isUnsafe(s) ? ' warn' : '');
    el.style.left = xOf(s.start);
    el.style.width = (s.length / D.durationSec) * 100 + '%';
    el.dataset.i = i;
    el.title = `Segment ${i + 1}: ${fmt(s.start)} – ${fmt(s.start + s.length)}`;
    el.innerHTML = `<span class="num">${i + 1}</span><span class="grip l" data-edge="l"></span><span class="grip r" data-edge="r"></span>`;
    layer.appendChild(el);
  });
  renderList();
  renderFooter();
}

function renderList() {
  const list = $('pcSegList');
  list.textContent = '';
  state.segments.forEach((s, i) => {
    const card = document.createElement('article');
    card.className = 'pc-seg-card' + (i === state.active ? ' active' : '');
    const score = windowScore(s.start, s.length);
    const unsafe = isUnsafe(s);
    card.innerHTML = `
      <header>
        <span class="badge">${i + 1}</span>
        <span class="time"><input value="${fmt(s.start)}" aria-label="Start of segment ${i + 1}"> · ${s.length.toFixed(1)} s</span>
        <button class="pc-icon-btn" data-del="${i}" title="Remove segment" aria-label="Remove segment ${i + 1}">&times;</button>
      </header>
      <div class="frames"><div></div><div></div><div></div></div>
      <div class="meter" title="How lively this moment is (sound, cuts, motion, colour)"><i style="width:${Math.round(score * 100)}%"></i></div>
      <div class="meta"><span>${unsafe ? '<span class="warn">⚠ Outside the spoiler-safe range</span>' : 'Liveliness ' + Math.round(score * 100)}</span><span>${fmt(s.start)} – ${fmt(s.start + s.length)}</span></div>`;
    const frames = card.querySelectorAll('.frames div');
    [0.1, 0.5, 0.9].forEach((f, k) => applyBg(frames[k], s.start + s.length * f));
    card.addEventListener('click', (e) => { if (!e.target.closest('input,button')) select(i, true); });
    card.querySelector('input').addEventListener('change', (e) => {
      const t = parseTime(e.target.value);
      if (t == null) { e.target.value = fmt(s.start); return; }
      s.start = clamp(t, 0, D.durationSec - s.length);
      touch();
    });
    card.querySelector('[data-del]').addEventListener('click', () => removeSeg(i));
    list.appendChild(card);
  });
  const add = document.createElement('button');
  add.className = 'pc-add-card';
  add.innerHTML = '+ Add segment';
  add.addEventListener('click', () => addSegAt(bestFreeSpot()));
  list.appendChild(add);
}

function renderFooter() {
  const total = state.segments.reduce((a, s) => a + s.length, 0);
  const mbps = { 480: 0.10, 720: 0.17, 1080: 0.32 }[D.settings.height] ?? 0.17;     // MB per second, measured
  $('pcEstimate').textContent = state.mode === 'excluded'
    ? 'No clip will be kept for this movie'
    : `${state.segments.length} segments · ${total.toFixed(0)} s · ≈ ${(total * mbps).toFixed(1)} MB · renders in ≈ ${Math.max(3, Math.round(total / 3))} s`;
  $('pcDirty').textContent = state.dirty ? '● Unsaved changes' : '';
  $('pcLen').textContent = `${state.clipLength} s`;
  $('pcSeg').textContent = state.segmentCount;
  document.querySelectorAll('#pcMode button').forEach((b) => b.setAttribute('aria-checked', String(b.dataset.mode === state.mode)));
  document.querySelector('.pc-page').classList.toggle('pc-excluded', state.mode === 'excluded');
  $('pcModeHelp').textContent = {
    auto: 'Segments are picked automatically with the global settings. Any change here switches to Custom.',
    custom: 'This movie keeps its own segments and length, even when the global settings change.',
    excluded: 'No preview clip is made, and any clip made by this plugin is removed.',
  }[state.mode];
}

function renderAll() { renderZones(); renderSegments(); }

// ---------------------------------------------------------------- edits
function touch(toCustom = true) {
  if (toCustom && state.mode === 'auto') state.mode = 'custom';
  state.segments.sort((a, b) => a.start - b.start);
  state.dirty = true;
  renderAll();
}
function select(i, scrollIntoView = false) {
  state.active = i;
  renderSegments();
  if (scrollIntoView && state.zoom > 1) {
    const s = state.segments[i];
    scroll.scrollTo({ left: s.start * pxPerSec() - scroll.clientWidth / 2, behavior: 'smooth' });
  }
}
function removeSeg(i) {
  state.segments.splice(i, 1);
  state.segmentCount = Math.max(1, state.segments.length);
  state.active = clamp(state.active, 0, state.segments.length - 1);
  touch();
}
function addSegAt(t) {
  const len = segLen();
  state.segments.push({ start: clamp(t - len / 2, 0, D.durationSec - len), length: len });
  state.segmentCount = state.segments.length;
  state.clipLength = Math.round(state.segments.reduce((a, s) => a + s.length, 0));
  touch();
  state.active = state.segments.findIndex((s) => Math.abs(s.start - clamp(t - len / 2, 0, D.durationSec - len)) < 0.01);
  renderSegments();
}
function bestFreeSpot() {
  // Liveliest window in the safe range that does not overlap an existing segment.
  const len = segLen(); let best = skipEnd(), bestV = -1;
  for (let s = skipEnd(); s < allowedEnd() - len; s += 5) {
    if (state.segments.some((x) => s < x.start + x.length + 20 && s + len > x.start - 20)) continue;
    const v = windowScore(s, len); if (v > bestV) { bestV = v; best = s; }
  }
  return best + len / 2;
}

// drag / resize segments
let drag = null;
$('pcSegLayer').addEventListener('pointerdown', (e) => {
  const el = e.target.closest('.pc-seg'); if (!el) return;
  const i = Number(el.dataset.i), s = state.segments[i];
  drag = { i, edge: e.target.dataset.edge ?? null, x0: e.clientX, start0: s.start, len0: s.length, el };
  el.setPointerCapture(e.pointerId); el.classList.add('dragging');
  if (state.active !== i) { state.active = i; renderList(); document.querySelectorAll('.pc-seg').forEach((n) => n.classList.toggle('active', n === el)); }
});
window.addEventListener('pointermove', (e) => {
  if (!drag) return;
  const dt = (e.clientX - drag.x0) / pxPerSec(), s = state.segments[drag.i];
  if (drag.edge === 'l') { const end = drag.start0 + drag.len0; s.start = clamp(drag.start0 + dt, 0, end - 2); s.length = end - s.start; }
  else if (drag.edge === 'r') { s.length = clamp(drag.len0 + dt, 2, 30); }
  else { s.start = clamp(drag.start0 + dt, 0, D.durationSec - s.length); }
  drag.el.style.left = xOf(s.start); drag.el.style.width = (s.length / D.durationSec) * 100 + '%';
  drag.el.classList.toggle('warn', isUnsafe(s));
  showHover(e.clientX, s.start);
});
window.addEventListener('pointerup', () => {
  if (!drag) return;
  const moved = state.segments[drag.i].start !== drag.start0 || state.segments[drag.i].length !== drag.len0;
  drag = null; $('pcHover').hidden = true;
  if (moved) { state.clipLength = Math.round(state.segments.reduce((a, s) => a + s.length, 0)); touch(); } else renderSegments();
});

// spoiler handle
let spoilerDrag = false;
$('pcSpoiler').addEventListener('pointerdown', (e) => { spoilerDrag = true; e.target.setPointerCapture(e.pointerId); });
window.addEventListener('pointermove', (e) => {
  if (!spoilerDrag) return;
  const rect = timeline.getBoundingClientRect();
  state.spoilerPct = clamp(((e.clientX - rect.left) / rect.width) * 100, 10, 90);
  renderZones(); renderSegments();
});
window.addEventListener('pointerup', () => { if (spoilerDrag) { spoilerDrag = false; touch(); } });
$('pcSpoiler').addEventListener('keydown', (e) => {
  if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') { state.spoilerPct = clamp(state.spoilerPct + (e.key === 'ArrowLeft' ? -1 : 1), 10, 90); touch(); e.preventDefault(); }
});

// hover preview + double-click to add
function showHover(clientX, t) {
  const h = $('pcHover'), rect = timeline.getBoundingClientRect();
  h.hidden = false;
  h.style.left = clamp(clientX - rect.left, 125, rect.width - 125) + 'px';
  applyBg(h.querySelector('.pc-hover-img'), t);
  h.querySelector('.pc-hover-time').textContent = fmt(t);
}
timeline.addEventListener('pointermove', (e) => {
  if (drag || spoilerDrag) return;
  const rect = timeline.getBoundingClientRect();
  showHover(e.clientX, ((e.clientX - rect.left) / rect.width) * D.durationSec);
});
timeline.addEventListener('pointerleave', () => { if (!drag) $('pcHover').hidden = true; });
timeline.addEventListener('dblclick', (e) => {
  if (e.target.closest('.pc-seg')) return;
  const rect = timeline.getBoundingClientRect();
  addSegAt(((e.clientX - rect.left) / rect.width) * D.durationSec);
});

// keyboard: nudge / delete selected segment
window.addEventListener('keydown', (e) => {
  if (e.target.closest('input')) return;
  const s = state.segments[state.active]; if (!s) return;
  if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
    s.start = clamp(s.start + (e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 10 : 1), 0, D.durationSec - s.length);
    touch(); e.preventDefault();
  } else if (e.key === 'Delete') removeSeg(state.active);
});

// controls
document.querySelectorAll('#pcMode button').forEach((b) => b.addEventListener('click', () => {
  state.mode = b.dataset.mode;
  if (state.mode === 'auto') {
    state.clipLength = D.settings.clipLength; state.segmentCount = D.settings.segments; state.spoilerPct = D.settings.spoilerPct;
    state.segments = structuredClone(D.autoSegments);
  }
  touch(false);
}));
document.querySelectorAll('[data-step]').forEach((b) => b.addEventListener('click', () => {
  const d = Number(b.dataset.d);
  if (b.dataset.step === 'len') state.clipLength = clamp(state.clipLength + d, 10, 120);
  else state.segmentCount = clamp(state.segmentCount + d, 1, 10);
  state.segments = autoPick();                                  // API: GET /PreviewClips/Movies/{id}/Plan?length=&segments=
  touch();
}));
$('pcRepick').addEventListener('click', () => { state.segments = autoPick(); touch(); toast('Segments re-picked. Nothing is rendered until you choose Save & render.'); });
// Zoom steps: whole film → spoiler-safe part → 2×, 4×, 8× of that.
function zoomTo(z) {
  const c = (scroll.scrollLeft + scroll.clientWidth / 2) / timeline.clientWidth;
  state.zoom = clamp(z, 1, 64); renderStrip(); renderZones(); renderSegments();
  scroll.scrollLeft = c * timeline.clientWidth - scroll.clientWidth / 2;
}
const zoomSteps = () => [1, safeZoom(), safeZoom() * 2, safeZoom() * 4, safeZoom() * 8].filter((z, i, a) => i === 0 || z > a[i - 1] + 0.05);
$('pcZoomIn').addEventListener('click', () => zoomTo(zoomSteps().find((z) => z > state.zoom + 0.01) ?? state.zoom));
$('pcZoomOut').addEventListener('click', () => zoomTo([...zoomSteps()].reverse().find((z) => z < state.zoom - 0.01) ?? 1));
$('pcSave').addEventListener('click', () => { state.dirty = false; renderFooter(); toast('Saved. The clip will be re-rendered on the next scheduled run.'); });   // API: PUT /Override
$('pcRender').addEventListener('click', () => { state.dirty = false; renderFooter(); toast('Saved. Rendering…'); });                                             // API: POST /Render

let toastTimer;
function toast(msg) { const t = $('pcToast'); t.textContent = msg; t.hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => (t.hidden = true), 3500); }

// ---------------------------------------------------------------- init
$('pcTitle').textContent = `${D.title} (${D.year})`;
$('pcChips').innerHTML = [
  `<span class="pc-chip">Runtime <b>${fmt(D.durationSec)}</b></span>`,
  `<span class="pc-chip">Trickplay <b>✓</b></span>`,
  D.creditsStart ? `<span class="pc-chip">Credits at <b>${fmt(D.creditsStart)}</b></span>` : `<span class="pc-chip">Credits <b>unknown</b></span>`,
  `<span class="pc-chip">Source <b>${D.source}</b></span>`,
].join('');
const st = $('pcStatus'); st.textContent = D.status === 'ready' ? 'Clip ready' : D.status; st.className = 'pc-status ' + D.status;
if (D.clipUrl) { $('pcPlayer').src = D.clipUrl + '#t=8'; $('pcPlayerCaption').textContent = 'Current clip · ' + D.clipInfo; }
state.zoom = safeZoom();
renderScore(); renderStrip(); renderAll();
new ResizeObserver(() => renderStrip()).observe(scroll);
