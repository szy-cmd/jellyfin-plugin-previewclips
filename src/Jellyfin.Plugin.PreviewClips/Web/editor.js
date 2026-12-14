// Preview Clips: per-movie editor (Dashboard → Plugins → Preview Clips → Movies → Edit).
// Interaction model:
//   • Segments are fixed-length markers (default 10 s). Dragging a marker only MOVES it.
//   • Select a marker, then click anywhere on the filmstrip to move it there (one click).
//   • Changing a single segment's length is an advanced option on its card.

/** PascalCase API responses → camelCase (dictionary keys such as "cuts" are already lower-case). */
function camel(v) {
  if (Array.isArray(v)) return v.map(camel);
  if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).map(([k, x]) => [k.charAt(0).toLowerCase() + k.slice(1), camel(x)]));
  return v;
}

/** Authenticated URL usable in <img>/<video>/fetch (those can't send the auth header). */
function url(path, params = {}) {
  return ApiClient.getUrl(path, { ...params, ApiKey: ApiClient.accessToken() });
}

function queryId() {
  const q = window.location.hash.split('?')[1] ?? window.location.search.slice(1);
  return new URLSearchParams(q).get('id');
}

export default function (view) {
  let teardown = null;
  view.addEventListener('viewshow', async () => {
    teardown?.();
    const root = view.querySelector('.pcx');
    const empty = root.querySelector('#pcEmpty');
    const page = root.querySelector('.pc-page');
    const id = queryId();
    page.hidden = true;
    empty.hidden = false;
    empty.textContent = 'Loading…';
    try {
      const D = camel(await ApiClient.getJSON(ApiClient.getUrl(`PreviewClips/Movies/${id}`)));
      if (!D.ready) {
        empty.textContent = D.reason ?? 'This movie has not been analysed yet. Run "Make preview clips" or press Start on the Movies page.';
        return;
      }
      D.thumb.tileUrl = url(`PreviewClips/Movies/${id}/Tile/{i}`).replace('%7Bi%7D', '{i}');
      D.override = { mode: D.mode };
      empty.hidden = true;
      page.hidden = false;
      teardown = mount(root, D, id);
    } catch (e) {
      empty.textContent = 'Could not load this movie.';
    }
  });
  view.addEventListener('viewhide', () => { teardown?.(); teardown = null; });
}

function mount(root, D, id) {
  const ac = new AbortController();
  const on = (target, ev, fn, opts = {}) => target.addEventListener(ev, fn, { ...opts, signal: ac.signal });
  const $ = (elId) => root.querySelector('#' + elId);
  const MAX = D.settings.maxSegments ?? 8;

  const state = {
    mode: D.override?.mode ?? 'auto',              // auto | custom | excluded
    clipLength: D.settings.clipLength,
    segmentCount: D.settings.segments,
    spoilerPct: D.settings.spoilerPct,
    segments: structuredClone(D.customSegments ?? D.autoSegments),
    active: 0,
    zoom: 1,
    dirty: false,
    curves: new Set(),                             // extra curves shown: 'pace', 'sound'
  };

  // ---------------------------------------------------------------- helpers
  const fmt = (s) => {
    s = Math.max(0, Math.round(s));
    const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60;
    return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(sec).padStart(2, '0');
  };
  const parseTime = (txt) => {
    const p = txt.trim().split(':').map(Number);
    return p.some(Number.isNaN) ? null : p.reduce((a, v) => a * 60 + v, 0);
  };
  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  const segLen = () => state.clipLength / state.segmentCount;
  const skipEnd = () => Math.max(D.settings.skipStart, D.introEnd ? D.introEnd + 5 : 0);
  const spoilerAt = () => D.durationSec * state.spoilerPct / 100;
  const allowedEnd = () => Math.min(spoilerAt(), D.creditsStart ? D.creditsStart - 10 : D.durationSec * 0.92);
  const totalLen = () => state.segments.reduce((a, s) => a + s.length, 0);

  /** Pace curve = cut density and visual motion, weighted as in SegmentPlanner.cs. */
  const C = D.components ?? {};
  const pace = (C.cuts && C.motion) ? C.cuts.map((v, i) => (v * 0.35 + C.motion[i] * 0.30) / 0.65) : (C.motion ?? C.cuts ?? null);
  const curveAt = (arr, t) => arr ? arr[clamp(Math.floor(t / D.scoreStep), 0, arr.length - 1)] : null;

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

  /** Mean liveliness (0..1) of a window. */
  function windowScore(start, len, arr = D.score) {
    const a = Math.floor(start / D.scoreStep), b = Math.max(a + 1, Math.ceil((start + len) / D.scoreStep));
    let sum = 0;
    for (let i = a; i < b; i++) sum += arr[Math.min(i, arr.length - 1)] ?? 0;
    return sum / (b - a);
  }

  /** API stand-in: the zone algorithm of SegmentPlanner.cs on the coarse score curve. */
  function autoPick() {
    const len = segLen(), n = state.segmentCount;
    const a = skipEnd(), b = allowedEnd(), zone = (b - a) / n;
    const gap = Math.max(D.settings.minGap, Math.min(zone * 0.25, zone - len));   // same rule as SegmentPlanner.cs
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

  // ---------------------------------------------------------------- rendering
  const timeline = $('pcTimeline'), scroll = $('pcScroll');
  const pxPerSec = () => timeline.clientWidth / D.durationSec;
  const xOf = (t) => (t / D.durationSec) * 100 + '%';
  const timeAt = (clientX) => clamp((clientX - timeline.getBoundingClientRect().left) / pxPerSec(), 0, D.durationSec);

  function renderStrip() {
    timeline.style.width = state.zoom * 100 + '%';
    const strip = $('pcStrip');
    strip.textContent = '';
    // Cells keep the thumbnails' real 16:9 shape, so nothing is squashed.
    const cellW = strip.clientHeight * 16 / 9;
    const n = Math.ceil(timeline.clientWidth / cellW);
    for (let i = 0; i < n; i++) {
      const d = document.createElement('div');
      d.className = 'th';
      d.style.width = cellW + 'px';
      applyBg(d, ((i + 0.5) * cellW) / pxPerSec());
      strip.appendChild(d);
    }
    renderRuler();
    $('pcZoomLabel').textContent = state.zoom === 1 ? 'Whole film' : Math.abs(state.zoom - safeZoom()) < 0.01 ? 'Spoiler-safe part' : `${+state.zoom.toFixed(1)}× zoom`;
  }

  function pathOf(arr) {
    let d = '';
    arr.forEach((v, i) => { d += `${i ? 'L' : 'M'}${i} ${(1 - v).toFixed(3)} `; });
    return d;
  }
  function renderScore() {
    const svg = $('pcScore'), n = D.score.length;
    svg.setAttribute('viewBox', `0 0 ${n} 1`);
    const line = pathOf(D.score);
    let html = `<path class="area" d="${line} L${n - 1} 1 L0 1 Z"/><path class="line" d="${line}"/>`;
    if (state.curves.has('pace') && pace) html += `<path class="pace" d="${pathOf(pace)}"/>`;
    if (state.curves.has('sound') && C.sound) html += `<path class="sound" d="${pathOf(C.sound)}"/>`;
    svg.innerHTML = html;
    root.querySelectorAll('#pcCurveLegend button').forEach((b) => {
      const has = b.dataset.curve === 'pace' ? !!pace : !!C.sound;
      b.disabled = !has;
      b.title = has ? '' : b.dataset.curve === 'sound' ? 'Sound is only measured at the candidate moments, so there is no sound line for the whole film.' : 'Not available for this film.';
      b.setAttribute('aria-pressed', String(state.curves.has(b.dataset.curve)));
    });
    $('pcCurveHelp').textContent = 'Higher = busier. Pace = scene cuts + motion.' + (pace ? ' Tap Pace' + (C.sound ? ' or Sound to see them' : ' to see it') + ' separately.' : '')
      + (C.sound ? '' : ' Sound is only measured at the picked moments.');
  }

  function renderRuler() {
    const r = $('pcRuler');
    r.textContent = '';
    const target = timeline.clientWidth / 110;
    const steps = [30, 60, 120, 300, 600, 900, 1200, 1800];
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
    const zones = [
      ['skip', 0, skipEnd(), 'Opening'],
      ['spoiler', spoilerAt(), D.creditsStart ?? D.durationSec, 'After spoiler limit'],
    ];
    if (D.creditsStart) zones.push(['credits', D.creditsStart, D.durationSec, 'Credits']);
    $('pcZones').innerHTML = zones
      .filter(([, a, b]) => b > a)
      .map(([cls, a, b, label]) => `<div class="pc-zone ${cls}" style="left:${xOf(a)};width:${((b - a) / D.durationSec) * 100}%"><label>${label}</label></div>`)
      .join('');
    const h = $('pcSpoiler');
    h.style.left = xOf(spoilerAt());
    h.querySelector('span').textContent = `Spoiler limit ${Math.round(state.spoilerPct)}%`;
    h.setAttribute('aria-valuenow', Math.round(state.spoilerPct));
  }

  const isUnsafe = (s) => s.start < skipEnd() || s.start + s.length > allowedEnd();

  function renderSegments() {
    const layer = $('pcSegLayer');
    layer.textContent = '';
    state.segments.forEach((s, i) => {
      const el = document.createElement('div');
      el.className = 'pc-seg' + (i === state.active ? ' active' : '') + (isUnsafe(s) ? ' warn' : '');
      el.style.left = xOf(s.start);
      el.style.width = (s.length / D.durationSec) * 100 + '%';
      el.dataset.i = i;
      el.title = `Segment ${i + 1}: ${fmt(s.start)} – ${fmt(s.start + s.length)}. Drag to move.`;
      el.innerHTML = `<span class="num">${i + 1}</span>`;
      layer.appendChild(el);
    });
    renderList();
    renderFooter();
    renderHint();
    renderStage();
    if (!drag) prefetchAll();
  }

  function renderHint() {
    const s = state.segments[state.active];
    $('pcHint').innerHTML = state.mode === 'excluded'
      ? 'This movie will not get a preview clip.'
      : s
        ? `<b>Segment ${state.active + 1}</b> is selected. Click anywhere on the filmstrip to move it there, or drag it. Use ← → to nudge it 1 s (Shift = 10 s).`
        : 'Select a segment marker, then click on the filmstrip to move it.';
  }

  function renderList() {
    const list = $('pcSegList');
    list.textContent = '';
    state.segments.forEach((s, i) => {
      const card = document.createElement('article');
      card.className = 'pc-seg-card' + (i === state.active ? ' active' : '');
      const score = windowScore(s.start, s.length);
      const unsafe = isUnsafe(s);
      const custom = Math.abs(s.length - segLen()) > 0.05;
      card.innerHTML = `
        <header>
          <span class="badge">${i + 1}</span>
          <span class="time">Starts at <input value="${fmt(s.start)}" aria-label="Start of segment ${i + 1}" title="Type a time like 12:30 or 1:02:15"></span>
          <button class="pc-icon-btn" data-del title="Remove this segment" aria-label="Remove segment ${i + 1}">&times;</button>
        </header>
        <div class="frames"><div></div><div></div><div></div></div>
        <div class="meter" title="How lively this moment is compared with the rest of the film"><i style="width:${Math.round(score * 100)}%"></i></div>
        <div class="meta"><span>${unsafe ? '<span class="warn">⚠ Outside the spoiler-safe part</span>' : 'Liveliness ' + Math.round(score * 100)}</span><span>${fmt(s.start)} – ${fmt(s.start + s.length)}</span></div>
        <details ${custom ? 'open' : ''}>
          <summary>Length: ${s.length.toFixed(1)} s${custom ? ' (custom)' : ''}</summary>
          <span class="pc-stepper-box">
            <button data-len="-1" aria-label="Shorter">&minus;</button>
            <output>${s.length.toFixed(0)} s</output>
            <button data-len="1" aria-label="Longer">+</button>
          </span>
        </details>`;
      const frames = card.querySelectorAll('.frames div');
      [0.1, 0.5, 0.9].forEach((f, k) => applyBg(frames[k], s.start + s.length * f));
      card.addEventListener('click', (e) => { if (!e.target.closest('input,button,details')) select(i, true); });
      card.querySelector('input').addEventListener('change', (e) => {
        const t = parseTime(e.target.value);
        if (t == null) { e.target.value = fmt(s.start); return; }
        s.start = clamp(t, 0, D.durationSec - s.length);
        state.active = i; touch();
      });
      card.querySelector('[data-del]').addEventListener('click', () => removeSeg(i));
      card.querySelectorAll('[data-len]').forEach((b) => b.addEventListener('click', () => {
        s.length = clamp(Math.round(s.length) + Number(b.dataset.len), 3, 20);
        s.start = clamp(s.start, 0, D.durationSec - s.length);
        state.clipLength = Math.round(totalLen());
        state.active = i; touch();
      }));
      list.appendChild(card);
    });
    const add = document.createElement('button');
    add.className = 'pc-add-card';
    add.disabled = state.segments.length >= MAX;
    add.innerHTML = add.disabled ? `Maximum of ${MAX} segments` : '+ Add segment<br><small>at the liveliest free spot</small>';
    add.addEventListener('click', () => addSegAt(bestFreeSpot()));
    list.appendChild(add);
  }

  function renderFooter() {
    const total = totalLen();
    const mbps = { 480: 0.12, 720: 0.22, 1080: 0.40 }[D.settings.height ?? 720] ?? 0.22;     // MB per second, measured
    $('pcEstimate').textContent = state.mode === 'excluded'
      ? 'No clip will be kept for this movie'
      : `${state.segments.length} segments · ${total.toFixed(0)} s clip · ≈ ${(total * mbps).toFixed(1)} MB · renders in ≈ ${Math.max(5, Math.round(total / 2))} s`;
    $('pcDirty').textContent = state.dirty ? '● Unsaved changes' : '';
    $('pcLen').textContent = `${state.clipLength} s`;
    $('pcSeg').textContent = state.segmentCount;
    const off = state.mode === 'excluded';
    $('pcEnabled').checked = !off;
    root.querySelector('.pc-page').classList.toggle('pc-off', off);
    $('pcSegHint').textContent = `${state.segmentCount} × ${segLen().toFixed(segLen() % 1 ? 1 : 0)} s each`;
    const src = $('pcSource');
    src.className = 'pc-source ' + (off ? 'off' : state.mode);
    src.innerHTML = off
      ? '<span class="dot"></span><span>No clip. Any clip this plugin made for this movie will be removed.</span>'
      : state.mode === 'auto'
        ? '<span class="dot"></span><span>Moments are picked automatically.</span>'
        : '<span class="dot"></span><span>You have adjusted the moments by hand.</span><button id="pcBackAuto">Back to automatic</button>';
    $('pcBackAuto')?.addEventListener('click', backToAuto);
  }

  function renderAll() { renderZones(); renderSegments(); }

  // ---------------------------------------------------------------- stage (big preview)
  // API: in the plugin these are GET /PreviewClips/Movies/{id}/Frame?t= and /Moment?start=&length=.
  const API = {
    frame: (t) => url(`PreviewClips/Movies/${id}/Frame`, { t: t.toFixed(1) }),
    moment: (start, len) => url(`PreviewClips/Movies/${id}/Moment`, { start: start.toFixed(1), length: len.toFixed(1) }),
  };
  let stageKey = '';
  let stageShown = 0;

  /** Frame times for the context strip: one before, four inside, one after the segment. */
  function contextTimes(s) {
    return [
      { t: s.start - 10, inside: false, label: '−10 s' },
      { t: s.start + 0.5, inside: true },
      { t: s.start + s.length * 0.35, inside: true },
      { t: s.start + s.length * 0.65, inside: true },
      { t: s.start + s.length - 0.5, inside: true },
      { t: s.start + s.length + 10, inside: false, label: '+10 s' },
    ].map((f) => ({ ...f, t: clamp(f.t, 0, D.durationSec - 0.5) }));
  }

  function showFrame(t, sharp = true) {
    stopMoment();
    applyBg($('pcStageFrame'), t);
    const img = $('pcStageSharp');
    if (sharp) {
      const src = API.frame(t);
      if (!img.src.endsWith(src)) { img.classList.remove('loaded'); $('pcStageFrame').classList.remove('sharp'); img.src = src; }
    } else {
      img.classList.remove('loaded'); $('pcStageFrame').classList.remove('sharp');
    }
    $('pcStageTime').textContent = fmt(t);
    stageShown = t;
    root.querySelectorAll('#pcContext .cf').forEach((el) => el.classList.toggle('shown', Math.abs(Number(el.dataset.t) - t) < 0.01));
  }

  function renderStage(force = false) {
    const i = state.active, s = state.segments[i];
    $('pcPrevSeg').disabled = i <= 0;
    $('pcNextSeg').disabled = i >= state.segments.length - 1;
    if (!s) { $('pcStageTitle').textContent = ''; $('pcContext').textContent = ''; return; }
    $('pcStageTitle').textContent = `Segment ${i + 1} of ${state.segments.length} · ${fmt(s.start)} – ${fmt(s.start + s.length)}`;
    const key = `${i}:${s.start.toFixed(2)}:${s.length}`;
    if (key === stageKey && !force) return;
    stageKey = key;

    const frames = contextTimes(s);
    const ctx = $('pcContext');
    ctx.textContent = '';
    frames.forEach((f) => {
      const el = document.createElement('div');
      el.className = 'cf ' + (f.inside ? 'in' : 'out');
      el.dataset.t = f.t;
      const before = f.t < s.start;
      el.title = f.inside ? `${fmt(f.t)}: click to start the segment here` : `Click to move the segment 10 s ${before ? 'earlier' : 'later'}`;
      el.tabIndex = 0;
      el.setAttribute('role', 'button');
      applyBg(el, f.t);
      el.innerHTML = f.inside ? `<span>${fmt(f.t)}</span>` : `<span>${f.label}</span><b class="nudge">${before ? '&#8249;' : '&#8250;'}</b>`;
      el.addEventListener('mouseenter', () => showFrame(f.t));
      const act = () => {
        const seg = state.segments[state.active]; if (!seg) return;
        const start = f.inside ? f.t : seg.start + (before ? -10 : 10);
        seg.start = clamp(start, 0, D.durationSec - seg.length);
        touch();
      };
      el.addEventListener('click', act);
      el.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { act(); e.preventDefault(); } });
      ctx.appendChild(el);
    });
    showFrame(frames[2].t);

    const parts = [`Liveliness <b>${Math.round(windowScore(s.start, s.length) * 100)}</b>`];
    if (pace) parts.push(`Pace <b>${Math.round(windowScore(s.start, s.length, pace) * 100)}</b>`);
    if (C.sound) parts.push(`Sound <b>${Math.round(windowScore(s.start, s.length, C.sound) * 100)}</b>`);
    $('pcStageMeta').innerHTML = `<span>${parts.join(' · ')}</span><span>Hover a frame to look closer, click it to start the segment there · ‹ › move 10 s · ▶ plays it with sound</span>`;
  }

  // Prefetch: only the selected segment's frames and playable preview. A preview that is no longer
  // needed (marker moved, other segment selected, page left) is aborted, so the server stops encoding it.
  const ready = new Map();            // moment URL -> { ac, promise<blob URL> }
  let prefetchTimer;
  function momentUrl() { const s = state.segments[state.active]; return s ? API.moment(s.start, s.length) : null; }
  function dropMoment(url) {
    const r = ready.get(url); if (!r) return;
    r.ac.abort();
    r.promise.then((b) => URL.revokeObjectURL(b), () => {});
    ready.delete(url);
  }
  function getMoment(url) {
    if (ready.has(url)) return ready.get(url).promise;
    const ac = new AbortController();
    const promise = fetch(url, { signal: ac.signal })
      .then((r) => (r.ok ? r.blob() : Promise.reject(r.status)))
      .then((b) => URL.createObjectURL(b));
    ready.set(url, { ac, promise });
    promise.then(() => renderPlayLabel(), () => { if (ready.get(url)?.promise === promise) ready.delete(url); });
    return promise;
  }
  function prefetchAll() {
    clearTimeout(prefetchTimer);
    prefetchTimer = setTimeout(() => {
      const s = state.segments[state.active]; if (!s) return;
      const keep = momentUrl();
      [...ready.keys()].forEach((u) => { if (u !== keep) dropMoment(u); });
      contextTimes(s).filter((f) => f.inside).forEach((f) => { new Image().src = API.frame(f.t); });
      getMoment(keep);
    }, 350);
  }
  function renderPlayLabel() {
    const url = momentUrl(); if (!url) return;
    const label = $('pcPlayMoment').querySelector('em');
    label.textContent = 'Play this moment';
    $('pcPlayMoment').classList.remove('ready');
    ready.get(url)?.promise.then(() => $('pcPlayMoment').classList.add('ready'), () => {});
  }

  let playToken = 0;
  function playMoment() {
    const url = momentUrl(); if (!url) return;
    const v = $('pcStageVideo'), busy = $('pcStageBusy'), stage = $('pcStage');
    const token = ++playToken;
    let shown = false;
    const fail = () => {
      if (token !== playToken) return;
      clearTimeout(spin); clearTimeout(slow);
      busy.hidden = true; stage.classList.remove('loading');
      dropMoment(url);
      toast('Could not prepare this preview. Press play to try again.');
    };
    const spin = setTimeout(() => { if (!shown) { busy.hidden = false; stage.classList.add('loading'); } }, 150);
    const slow = setTimeout(() => { if (!shown) fail(); }, 30000);
    v.hidden = true;
    getMoment(url).then((blobUrl) => {
      if (token !== playToken) return;
      shown = true; clearTimeout(spin); clearTimeout(slow);
      v.src = blobUrl;
      v.oncanplay = () => { busy.hidden = true; stage.classList.remove('loading'); v.hidden = false; stage.classList.add('playing'); v.play(); v.oncanplay = null; };
    }, fail);
    v.onended = () => stopMoment();
    v.onerror = () => { if (v.getAttribute('src')) fail(); };
  }
  function stopMoment() {
    playToken++;
    const v = $('pcStageVideo');
    $('pcStageBusy').hidden = true;
    $('pcStage').classList.remove('loading', 'playing');
    if (!v.getAttribute('src')) return;
    v.pause(); v.removeAttribute('src'); v.load(); v.hidden = true;
  }

  function setTab(tab) {
    const seg = tab === 'seg';
    $('pcTabSeg').setAttribute('aria-selected', String(seg));
    $('pcTabClip').setAttribute('aria-selected', String(!seg));
    ['pcStage', 'pcContext', 'pcStageMeta'].forEach((id) => { $(id).hidden = !seg; });
    $('pcClipPane').hidden = seg;
    $('pcStageTitle').hidden = !seg;
    if (seg) $('pcPlayer').pause(); else stopMoment();
  }

  // ---------------------------------------------------------------- edits
  function touch(toCustom = true) {
    if (toCustom && state.mode === 'auto') state.mode = 'custom';
    const activeSeg = state.segments[state.active];
    state.segments.sort((a, b) => a.start - b.start);
    state.active = Math.max(0, state.segments.indexOf(activeSeg));
    state.dirty = true;
    renderAll();
  }
  function select(i, scrollIntoView = false) {
    state.active = i;
    setTab('seg');
    renderSegments();
    const s = state.segments[i];
    if (scrollIntoView && s) scroll.scrollTo({ left: s.start * pxPerSec() - scroll.clientWidth / 2, behavior: 'smooth' });
  }
  function removeSeg(i) {
    state.segments.splice(i, 1);
    state.segmentCount = Math.max(1, state.segments.length);
    state.clipLength = Math.round(totalLen());
    state.active = clamp(state.active, 0, state.segments.length - 1);
    touch();
  }
  function addSegAt(t) {
    if (state.segments.length >= MAX) return;
    const len = 10;
    state.segments.push({ start: clamp(t - len / 2, 0, D.durationSec - len), length: len });
    state.segmentCount = state.segments.length;
    state.clipLength = Math.round(totalLen());
    state.active = state.segments.length - 1;
    touch();
  }
  function bestFreeSpot() {
    const len = 10; let best = skipEnd(), bestV = -1;
    for (let s = skipEnd(); s < allowedEnd() - len; s += 5) {
      if (state.segments.some((x) => s < x.start + x.length + 30 && s + len > x.start - 30)) continue;
      const v = windowScore(s, len); if (v > bestV) { bestV = v; best = s; }
    }
    return best + len / 2;
  }
  function moveActiveTo(t) {
    const s = state.segments[state.active]; if (!s) return;
    s.start = clamp(t - s.length / 2, 0, D.durationSec - s.length);
    touch();
  }

  // drag = move only. A press without movement just selects.
  let drag = null;
  let suppressClick = false;
  $('pcSegLayer').addEventListener('pointerdown', (e) => {
    const el = e.target.closest('.pc-seg'); if (!el) return;
    const i = Number(el.dataset.i);
    drag = { i, x0: e.clientX, start0: state.segments[i].start, el, moved: false };
    el.setPointerCapture(e.pointerId);
    el.classList.add('dragging');
    if (state.active !== i) { state.active = i; root.querySelectorAll('.pc-seg').forEach((n) => n.classList.toggle('active', n === el)); renderList(); renderHint(); renderStage(); setTab('seg'); }
  });
  on(window, 'pointermove', (e) => {
    if (!drag) return;
    const dx = e.clientX - drag.x0;
    if (!drag.moved && Math.abs(dx) < 4) return;               // small jitter is still a click
    drag.moved = true;
    const s = state.segments[drag.i];
    s.start = clamp(drag.start0 + dx / pxPerSec(), 0, D.durationSec - s.length);
    drag.el.style.left = xOf(s.start);
    drag.el.classList.toggle('warn', isUnsafe(s));
    showHover(e.clientX, s.start + s.length / 2);
    showFrame(s.start + s.length * 0.35, false);           // instant trickplay frame while dragging
  });
  on(window, 'pointerup', () => {
    if (!drag) return;
    const moved = drag.moved;
    drag.el.classList.remove('dragging');
    drag = null; $('pcHover').hidden = true;
    suppressClick = true; setTimeout(() => { suppressClick = false; }, 0);
    if (moved) touch(); else renderSegments();
  });

  // spoiler handle
  let spoilerDrag = false;
  $('pcSpoiler').addEventListener('pointerdown', (e) => { spoilerDrag = true; e.target.setPointerCapture(e.pointerId); });
  on(window, 'pointermove', (e) => {
    if (!spoilerDrag) return;
    state.spoilerPct = clamp((timeAt(e.clientX) / D.durationSec) * 100, 10, 90);
    renderZones(); renderSegments();
  });
  on(window, 'pointerup', () => {
    if (!spoilerDrag) return;
    spoilerDrag = false; suppressClick = true; setTimeout(() => { suppressClick = false; }, 0);
    touch();
  });
  $('pcSpoiler').addEventListener('keydown', (e) => {
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') { state.spoilerPct = clamp(state.spoilerPct + (e.key === 'ArrowLeft' ? -1 : 1), 10, 90); touch(); e.preventDefault(); e.stopPropagation(); }
  });

  // hover preview with score breakdown; click on the filmstrip moves the selected segment
  function showHover(clientX, t) {
    const h = $('pcHover'), rect = timeline.getBoundingClientRect();
    h.hidden = false;
    h.style.left = clamp(clientX - rect.left, 125, rect.width - 125) + 'px';
    applyBg(h.querySelector('.pc-hover-img'), t);
    h.querySelector('.pc-hover-time').textContent = fmt(t);
    const parts = [`Liveliness ${Math.round(curveAt(D.score, t) * 100)}`];
    if (pace) parts.push(`Pace ${Math.round(curveAt(pace, t) * 100)}`);
    if (C.sound) parts.push(`Sound ${Math.round(curveAt(C.sound, t) * 100)}`);
    h.querySelector('.pc-hover-score').textContent = parts.join(' · ');
  }
  timeline.addEventListener('pointermove', (e) => {
    if (drag || spoilerDrag) return;
    showHover(e.clientX, timeAt(e.clientX));
    timeline.classList.toggle('placing', !e.target.closest('.pc-seg,.pc-spoiler-handle') && state.segments.length > 0);
  });
  timeline.addEventListener('pointerleave', () => { if (!drag) $('pcHover').hidden = true; });
  timeline.addEventListener('click', (e) => {
    if (suppressClick || e.target.closest('.pc-seg,.pc-spoiler-handle') || state.mode === 'excluded') return;
    moveActiveTo(timeAt(e.clientX));
  });

  // keyboard: nudge / delete selected segment
  on(window, 'keydown', (e) => {
    if (e.target.closest('input')) return;
    const s = state.segments[state.active]; if (!s) return;
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      s.start = clamp(s.start + (e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 10 : 1), 0, D.durationSec - s.length);
      touch(); e.preventDefault();
    } else if (e.key === 'Delete') removeSeg(state.active);
  });

  // controls
  function backToAuto() {
    state.mode = 'auto';
    state.clipLength = D.settings.clipLength; state.segmentCount = D.settings.segments; state.spoilerPct = D.settings.spoilerPct;
    state.segments = structuredClone(D.autoSegments); state.active = 0;
    touch(false);
  }
  $('pcEnabled').addEventListener('change', (e) => {
    if (e.target.checked) { state.mode = state.prevMode ?? 'auto'; } else { state.prevMode = state.mode; state.mode = 'excluded'; }
    touch(false);
  });
  root.querySelectorAll('[data-step]').forEach((b) => b.addEventListener('click', () => {
    const d = Number(b.dataset.d);
    if (b.dataset.step === 'len') state.clipLength = clamp(state.clipLength + d, 10, 120);
    else state.segmentCount = clamp(state.segmentCount + d, 1, MAX);
    state.segments = autoPick();                                  // API: GET /PreviewClips/Movies/{id}/Plan?length=&segments=
    state.active = 0;
    touch();
  }));
  root.querySelectorAll('#pcCurveLegend button').forEach((b) => b.addEventListener('click', () => {
    state.curves.has(b.dataset.curve) ? state.curves.delete(b.dataset.curve) : state.curves.add(b.dataset.curve);
    renderScore();
  }));
  $('pcRepick').addEventListener('click', async () => {
    try {
      const segs = await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Repick`), dataType: 'json' });
      D.autoSegments = camel(segs);
      backToAuto();
      toast('New moments picked. Nothing is rendered until you choose Save & render.');
    } catch { toast('Picking new moments failed.'); }
  });

  /** Zoom at which the view shows the opening up to just past the spoiler limit. */
  function safeZoom() { return Math.max(1, D.durationSec / (allowedEnd() * 1.08)); }
  function zoomTo(z) {
    const c = (scroll.scrollLeft + scroll.clientWidth / 2) / timeline.clientWidth;
    state.zoom = clamp(z, 1, 64); renderStrip(); renderZones(); renderSegments();
    scroll.scrollLeft = c * timeline.clientWidth - scroll.clientWidth / 2;
  }
  const zoomSteps = () => [1, safeZoom(), safeZoom() * 2, safeZoom() * 4, safeZoom() * 8].filter((z, i, a) => i === 0 || z > a[i - 1] + 0.05);
  $('pcZoomIn').addEventListener('click', () => zoomTo(zoomSteps().find((z) => z > state.zoom + 0.01) ?? state.zoom));
  $('pcZoomOut').addEventListener('click', () => zoomTo([...zoomSteps()].reverse().find((z) => z < state.zoom - 0.01) ?? 1));
  async function save() {
    const body = { Mode: state.mode, Segments: state.mode === 'custom' ? state.segments.map((s) => ({ Start: s.start, Length: s.length })) : null };
    await ApiClient.ajax({ type: 'PUT', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Override`), data: JSON.stringify(body), contentType: 'application/json' });
    // Off means no clip: remove the one this plugin made (only ever a file it made itself).
    if (state.mode === 'excluded' && D.hasClip) { await ApiClient.ajax({ type: 'DELETE', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Clip`) }); D.hasClip = false; }
    state.dirty = false; renderFooter();
  }
  $('pcSave').addEventListener('click', () => save().then(() => toast(state.mode === 'excluded' ? 'Saved. This movie won’t have a clip; any clip this plugin made was removed.' : 'Saved. The clip is made on the next run, or choose Save & render.'), () => toast('Saving failed.')));
  $('pcRender').addEventListener('click', async () => {
    try {
      await save();
      if (state.mode === 'excluded') {
        toast('Saved. Any clip this plugin made for this movie was removed.');
      } else {
        await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Render`) });
        setTab('clip');
        watchRender(true);
      }
    } catch { toast('Something went wrong. See the server log.'); }
  });

  $('pcPrevSeg').addEventListener('click', () => select(state.active - 1, true));
  $('pcNextSeg').addEventListener('click', () => select(state.active + 1, true));
  $('pcPlayMoment').addEventListener('click', playMoment);
  // Once the sharp frame is in, drop the stretched trickplay placeholder behind it (no doubled picture).
  $('pcStageSharp').addEventListener('load', (e) => { e.target.classList.add('loaded'); $('pcStageFrame').classList.add('sharp'); });
  $('pcStageSharp').addEventListener('error', (e) => { e.target.classList.remove('loaded'); $('pcStageFrame').classList.remove('sharp'); });   // keep the trickplay frame
  $('pcTabSeg').addEventListener('click', () => setTab('seg'));
  $('pcTabClip').addEventListener('click', () => setTab('clip'));

  // ---------------------------------------------------------------- render progress (Finished clip tab)
  let watchTimer = null, lastTicks = null, encStart = null;
  const fmtSecs = (x) => (x < 60 ? `${Math.max(1, Math.round(x))} s` : `${Math.floor(x / 60)} min ${String(Math.round(x % 60)).padStart(2, '0')} s`);
  function setStatusBadge(status) {
    const [t, c] = STATUS[status] ?? [status, 'excluded'];
    const b = $('pcStatus'); b.textContent = t; b.className = 'pc-status ' + c;
  }
  function showClip(ticks, sizeMb) {
    const v = $('pcPlayer');
    v.src = url(`PreviewClips/Movies/${id}/Clip`, { v: ticks ?? Date.now() });
    D.hasClip = true; D.clipSizeMb = sizeMb ?? D.clipSizeMb;
    $('pcPlayerCaption').textContent = `Current clip · ${D.clipSizeMb ?? '?'} MB`;
  }
  async function watchRender(justStarted = false) {
    clearTimeout(watchTimer);
    const box = $('pcRenderBox'), wrap = box.parentElement;
    let r;
    try { r = camel(await ApiClient.getJSON(ApiClient.getUrl(`PreviewClips/Movies/${id}/RenderState`))); } catch { watchTimer = setTimeout(watchRender, 3000); return; }
    if (justStarted) lastTicks = r.renderedTicks ?? null;
    setStatusBadge(r.status);
    const active = r.status === 'Queued' || r.status === 'Rendering';
    if (active) {
      box.hidden = false; wrap.classList.add('rendering');
      const st = r.settings;
      const info = `${st.height}p · ${st.quality} · ${st.gpu ? 'graphics card' : 'CPU'}` + (st.cropped ? ' · black bars removed' : '');
      if (r.status === 'Queued' || r.progress == null) {
        box.classList.add('waiting');
        $('pcRenderPct').textContent = 'Waiting';
        $('pcRenderPhase').textContent = r.ahead > 0 ? `${r.ahead} other movie${r.ahead === 1 ? ' is' : 's are'} being made first` : 'Starting…';
        $('pcRenderInfo').textContent = info;
      } else {
        box.classList.remove('waiting');
        const p = Math.min(1, r.progress);
        $('pcRing').style.strokeDashoffset = String(326.7 * (1 - p));
        $('pcRenderPct').textContent = `${Math.round(p * 100)} %`;
        // Time left from the encoding speed only (the black-bar check before it says nothing about it).
        if (r.phase !== 'Encoding' || !encStart) encStart = r.phase === 'Encoding' ? { t: performance.now(), p } : null;
        const ran = encStart ? (performance.now() - encStart.t) / 1000 : 0, gained = encStart ? p - encStart.p : 0;
        const left = gained > 0.04 && ran > 2 ? (ran * (1 - p)) / gained : null;
        $('pcRenderPhase').textContent = (r.phase ?? 'Encoding') + (r.phase === 'Encoding' && left != null ? ` · about ${fmtSecs(left)} left` : '');
        $('pcRenderInfo').textContent = info + (r.elapsedSec ? ` · ${fmtSecs(r.elapsedSec)} so far` : '');
      }
      watchTimer = setTimeout(watchRender, 1000);
      return;
    }
    box.hidden = true; wrap.classList.remove('rendering');
    if (r.status === 'Done' && r.renderedTicks && r.renderedTicks !== lastTicks) {
      lastTicks = r.renderedTicks;
      showClip(r.renderedTicks, r.clipSizeMb);
      if (!justStarted) { setTab('clip'); $('pcPlayer').play().catch(() => {}); toast('Your new clip is ready.'); }
    } else if (r.status === 'Failed') {
      toast('Rendering failed: ' + (r.error ?? 'see the server log.'));
    }
  }
  // Caption: clip length, and a note when the saved moments don't match the clip any more.
  $('pcPlayer').addEventListener('loadedmetadata', () => {
    const dur = $('pcPlayer').duration;
    if (!isFinite(dur)) return;
    const want = state.segments.reduce((a, s) => a + s.length, 0);
    let text = `Current clip · ${Math.round(dur)} s · ${D.clipSizeMb ?? '?'} MB`;
    if (Math.abs(want - dur) > 1.5 && state.mode !== 'excluded') text += ` · your changes (${Math.round(want)} s) aren't rendered yet`;
    $('pcPlayerCaption').textContent = text;
  });

  let toastTimer;
  function toast(msg) { const t = $('pcToast'); t.textContent = msg; t.hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => (t.hidden = true), 3500); }

  // ---------------------------------------------------------------- init
  $('pcTitle').textContent = `${D.title} (${D.year})`;
  $('pcChips').innerHTML = [
    `<span class="pc-chip">Runtime <b>${fmt(D.durationSec)}</b></span>`,
    `<span class="pc-chip">Trickplay <b>✓</b></span>`,
    D.creditsStart ? `<span class="pc-chip">Credits at <b>${fmt(D.creditsStart)}</b></span>` : `<span class="pc-chip">Credits <b>unknown</b></span>`,
    `<span class="pc-chip">Source <b>${D.source}</b></span>`,
    D.audio?.track ? `<span class="pc-chip" title="Audio track used in the clip">Audio <b>${(() => { try { return new Intl.DisplayNames(['en'], { type: 'language' }).of(D.audio.track); } catch { return D.audio.track; } })()}</b></span>` : '',
  ].join('');
  const STATUS = { Done: ['Clip ready', 'ready'], Planned: D.hasClip ? ['Clip out of date', 'outdated'] : ['No clip yet', 'excluded'], Queued: ['Waiting to render', 'outdated'], Rendering: ['Rendering…', 'outdated'], Skipped: ['No clip (skipped)', 'excluded'], Failed: ['Render failed', 'outdated'] };
  const st = $('pcStatus'); const [stText, stCls] = STATUS[D.status] ?? [D.status, 'excluded']; st.textContent = stText; st.className = 'pc-status ' + stCls;
  if (D.hasClip) { $('pcPlayer').src = url(`PreviewClips/Movies/${id}/Clip`) + '#t=8'; $('pcPlayerCaption').textContent = `Current clip · ${D.clipSizeMb ?? '?'} MB`; }
  else { $('pcPlayerCaption').textContent = 'No clip rendered yet. Choose Save & render.'; }
  if (D.status === 'Queued' || D.status === 'Rendering') watchRender(true);
  if (D.needsCheck) toast('The movie file changed since you picked these moments by hand. Check they still fit.');
  state.zoom = safeZoom();
  renderScore(); renderStrip(); renderAll();
  const ro = new ResizeObserver(() => { renderStrip(); renderAll(); });
  ro.observe(scroll);
  $('pcCrumb').textContent = D.title;
  // Leaving through the tabs with unsaved edits asks first.
  root.querySelectorAll('[data-leave]').forEach((a) => a.addEventListener('click', (e) => {
    if (state.dirty && !confirm('Leave without saving your changes?')) e.preventDefault();
  }));
  return () => { ac.abort(); ro.disconnect(); clearTimeout(watchTimer); stopMoment(); clearTimeout(prefetchTimer); [...ready.keys()].forEach(dropMoment); };
}
