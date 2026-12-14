// Preview Clips: Movies page. One collapsible, grouped list of every covered movie.
// Before the first Start: Ready / Skipped / Needs attention. While rendering: Working on now / Up next / Done.

const fmt = (s) => { s = Math.round(s); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(x).padStart(2, '0'); };
const runtime = (s) => (s >= 3600 ? Math.floor(s / 3600) + ' h ' : '') + Math.round((s % 3600) / 60) + ' m';
const esc = (t) => String(t ?? '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const STATUS = { New: 'new', Planned: 'planned', Skipped: 'skipped', Attention: 'attention', Failed: 'failed', Queued: 'queued', Rendering: 'working', Done: 'done' };

function url(path, params = {}) {
  return ApiClient.getUrl(path, { ...params, ApiKey: ApiClient.accessToken() });
}

/**
 * Trickplay frame at time t. Jellyfin's sheets are huge (3200 px wide, 100 frames); drawing dozens of them as CSS
 * backgrounds made some browsers paint white boxes. So each frame is cut out once into a small JPEG and that is shown.
 * Returns attributes for an element; hydrateThumbs() fills it in.
 */
const thumbCache = new Map();      // key -> data URL
const sheetLoads = new Map();      // sheet URL -> Promise<HTMLImageElement> (dropped once used)
function tileStyle(m, t) {
  const th = m.thumb;
  if (!th) return '';
  const idx = Math.max(0, Math.floor(t / th.interval));
  const per = th.tilesX * th.tilesY, sheet = Math.floor(idx / per), within = idx % per;
  const col = within % th.tilesX, row = Math.floor(within / th.tilesX);
  const key = `${m.id}|${sheet}|${col}|${row}|${th.tilesX}|${th.tilesY}`;
  const hit = thumbCache.get(key);
  return `" data-tt="${key}" style="${hit ? `background-image:url(${hit});background-size:cover;background-position:center` : ''}`;
}
async function hydrateThumbs(rootEl) {
  const els = [...rootEl.querySelectorAll('[data-tt]')];
  if (rootEl.dataset?.tt) els.push(rootEl);
  for (const el of els) {
    const key = el.dataset.tt;
    if (thumbCache.has(key)) { setThumb(el, key); continue; }
    const [id, sheet, col, row, tx, ty] = key.split('|');
    const src = url(`PreviewClips/Movies/${id}/Tile/${sheet}`);
    if (!sheetLoads.has(src)) {
      const img = new Image();
      sheetLoads.set(src, img.decode ? (img.src = src, img.decode().then(() => img)) : new Promise((ok, no) => { img.onload = () => ok(img); img.onerror = no; img.src = src; }));
      setTimeout(() => sheetLoads.delete(src), 4000);   // let the big sheet be freed
    }
    sheetLoads.get(src).then((img) => {
      if (!thumbCache.has(key)) {
        const tw = img.naturalWidth / tx, tH = img.naturalHeight / ty;
        const c = document.createElement('canvas');
        c.width = 192; c.height = Math.round(192 * tH / tw);
        c.getContext('2d').drawImage(img, col * tw, row * tH, tw, tH, 0, 0, c.width, c.height);
        thumbCache.set(key, c.toDataURL('image/jpeg', 0.82));
      }
      if (el.dataset.tt === key) setThumb(el, key);
    }, () => {});
  }
}
function setThumb(el, key) {
  el.style.backgroundImage = `url(${thumbCache.get(key)})`;
  el.style.backgroundSize = 'cover';
  el.style.backgroundPosition = 'center';
}

function camel(v) {
  if (Array.isArray(v)) return v.map(camel);
  if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).map(([k, x]) => [k.charAt(0).toLowerCase() + k.slice(1), camel(x)]));
  return v;
}

export default function (view) {
  const root = view.querySelector('.pcm');
  const $ = (id) => root.querySelector('#' + id);
  let movies = [], byId = new Map(), task = { state: 'Idle' }, firstBatch = false, librariesChosen = true;
  let query = '', poll = 0, ac = null, current = null, batch = null;
  const open = { new: true, ready: true, skipped: false, attention: false, working: true, queued: true, done: true };
  const groupEls = new Map(), rowEls = new Map();

  // Rendering = something is queued or being rendered. The task running with nothing queued is only analysing.
  // Rendering = the task is actually running. Movies left queued after a Stop or restart wait for Start.
  const running = () => (task.state === 'Running' || task.state === 'Cancelling') && movies.some((m) => m.status === 'queued' || m.status === 'working');
  // The task analyses during its first quarter; after that it is rendering or finishing up.
  const analysing = () => task.state === 'Running' && !running() && (task.progress ?? 0) < 25;

  async function load() {
    try {
      const data = camel(await ApiClient.getJSON(ApiClient.getUrl('PreviewClips/Movies')));
      movies = data.movies.map((m) => ({ ...m, status: STATUS[m.status] ?? 'planned', reason: m.status === 'Failed' ? 'Last render failed: ' + (m.error ?? 'unknown error') : m.reason }));
      byId = new Map(movies.map((m) => [m.id, m]));
      task = data.task; firstBatch = data.firstBatchStarted; librariesChosen = data.librariesChosen;
      current = data.current ?? null;
      if (current) { const w = byId.get(current.id); if (w) w.progress = current.progress; }
      render();
    } catch {
      $('mlSummaryText').textContent = 'Could not load the movie list.';
    }
    clearTimeout(poll);
    if (running() || analysing() || movies.some((m) => m.status === 'new')) poll = setTimeout(load, running() ? 1000 : analysing() ? 2500 : 6000);
  }

  // ------------------------------------------------------------------ groups
  function groups() {
    const has = (...s) => movies.filter((m) => s.includes(m.status));
    if (!running()) {
      return [
        { key: 'new', title: 'Being analysed', items: has('new'), note: 'Moments are picked in a few seconds per movie', hideEmpty: true },
        { key: 'ready', title: firstBatch ? 'No clip yet' : 'Ready to render', items: has('planned', 'queued'), note: 'Moments picked automatically', hideEmpty: firstBatch },
        { key: 'done', title: 'Done', items: has('done'), hideEmpty: true },
        { key: 'skipped', title: 'Skipped', items: has('skipped'), note: 'No clip will be made' },
        { key: 'attention', title: 'Needs attention', items: has('attention', 'failed'), note: 'Hover for the reason', cls: 'attention', hideEmpty: true },
      ];
    }
    return [
      { key: 'working', title: 'Working on now', items: has('working'), cls: 'working', empty: 'Analysing movies…' },
      { key: 'queued', title: 'Up next', items: has('queued'), hideEmpty: true },
      { key: 'done', title: 'Done', items: has('done') },
      { key: 'skipped', title: 'Skipped', items: has('skipped'), hideEmpty: true },
      { key: 'attention', title: 'Needs attention', items: has('attention', 'failed'), cls: 'attention', hideEmpty: true },
    ];
  }

  function groupEl(g) {
    let el = groupEls.get(g.key);
    if (!el) {
      el = document.createElement('section');
      el.innerHTML = `<button class="ml-group-head" aria-expanded="false"><span class="ml-caret">&#9656;</span>
        <span class="ml-group-title"></span><span class="ml-group-count"></span><span class="ml-group-note"></span></button>
        <div class="ml-group-body"><div class="ml-group-inner"></div></div>`;
      el.querySelector('.ml-group-head').addEventListener('click', () => { open[g.key] = !open[g.key]; render(); });
      groupEls.set(g.key, el);
    }
    el.className = 'ml-group ' + (g.cls || '');
    el.dataset.open = String(!!open[g.key]);
    el.querySelector('.ml-group-head').setAttribute('aria-expanded', String(!!open[g.key]));
    el.querySelector('.ml-group-title').textContent = g.title;
    el.querySelector('.ml-group-count').textContent = g.items.length;
    el.querySelector('.ml-group-note').textContent = g.note || '';
    return el;
  }

  function rowEl(m) {
    let el = rowEls.get(m.id);
    if (!el) {
      el = document.createElement('div');
      el.className = 'ml-row';
      el.tabIndex = 0;
      el.addEventListener('mouseenter', () => hoverIn(m.id, el));
      el.addEventListener('mouseleave', hoverOut);
      el.addEventListener('click', (e) => { if (!e.target.closest('button, a')) togglePin(m.id, el); });
      el.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); togglePin(m.id, el); } });
      rowEls.set(m.id, el);
    }
    m = byId.get(m.id);
    const key = [m.status, m.segments.map((s) => s.start).join(','), m.clipSizeMb, m.reason, m.hasClip, running()].join('|');
    if (el.dataset.key !== key) {
      el.dataset.key = key;
      el.classList.toggle('working', m.status === 'working');
      const thumbs = m.thumb ? m.segments.map((s) => `<div class="th${tileStyle(m, s.start + s.length / 2)}"></div>`).join('') : '';
      const sub = m.status === 'attention' || m.status === 'failed' ? esc(m.reason)
        : m.status === 'new' ? 'Picking moments…'
        : m.status === 'done' ? `Clip ready &middot; ${m.segments.length} moments &middot; ${m.clipSizeMb ?? '?'} MB${m.custom ? ' &middot; picked by hand' : ''}`
        : m.status === 'working' ? 'Making the clip&hellip;'
        : m.status === 'planned' && m.hasClip ? `Clip out of date (new settings) &middot; the old one plays until it is re-made`
        : `${runtime(m.runtime)} &middot; moments at ${m.segments.map((s) => fmt(s.start)).join(', ')}${m.custom ? ' (by hand)' : ''}`;
      const edit = `<a is="emby-linkbutton" class="ml-link" href="#/configurationpage?name=PreviewClipsEditor&id=${m.id}">Edit</a>`;
      let actions = '';
      if (m.status === 'planned') actions = `<button class="ml-link" data-act="skip">Skip</button>${edit}`;
      else if (m.status === 'skipped') actions = `<button class="ml-link" data-act="unskip">Undo skip</button>`;
      else if (m.status === 'queued') actions = running() ? '<span class="ml-badge queued">Waiting</span>' : `<span class="ml-badge queued">Paused</span>${edit}`;
      else if (m.status === 'done') actions = `<span class="ml-badge done">&#10003; Ready</span>${edit}`;
      else if (m.status === 'failed') actions = `<span class="ml-badge fail">Failed</span>${edit}`;
      const poster = ApiClient.getScaledImageUrl(m.id, { type: 'Primary', maxHeight: 108 });
      el.innerHTML = `<img class="ml-poster" src="${poster}" alt="" loading="lazy" onerror="this.style.visibility='hidden'">
        <div class="ml-name"><div class="ml-title">${esc(m.title)}<span class="ml-year">${m.year || ''}</span></div><div class="ml-sub">${sub}</div></div>
        <div class="ml-thumbs">${thumbs}</div>
        <div class="ml-row-actions">${actions}</div>
        ${m.status === 'working' ? '<div class="ml-progress"><span></span></div>' : ''}`;
      hydrateThumbs(el);
      el.querySelector('[data-act="skip"]')?.addEventListener('click', () => setSkip(m.id, true));
      el.querySelector('[data-act="unskip"]')?.addEventListener('click', () => setSkip(m.id, false));
    }
    const bar = el.querySelector('.ml-progress span');
    if (bar) bar.style.width = Math.round((m.progress ?? 0) * 100) + '%';
    el.hidden = !!query && !m.title.toLowerCase().includes(query);
    return el;
  }

  // ------------------------------------------------------------------ render (rows slide to their new place)
  function render() {
    if (!librariesChosen) {
      $('mlGroups').innerHTML = '<div class="ml-empty-state">No library chosen yet. Pick your movie libraries in <a is="emby-linkbutton" href="#/configurationpage?name=PreviewClips">Settings</a>, then come back here.</div>';
      groupEls.clear();
      summary();
      return;
    }

    const before = new Map();
    rowEls.forEach((el, id) => { const r = el.getBoundingClientRect(); if (r.height) before.set(id, r.top); });
    const host = $('mlGroups');
    if (host.querySelector('.ml-empty-state')) host.textContent = '';
    const wanted = [];
    for (const g of groups()) {
      if (g.hideEmpty && !g.items.length) continue;
      const gel = groupEl(g);
      wanted.push(gel);
      const inner = gel.querySelector('.ml-group-inner');
      const els = g.items.map(rowEl);
      inner.querySelectorAll('.ml-empty').forEach((e) => e.remove());
      els.forEach((el, i) => { if (inner.children[i] !== el) inner.insertBefore(el, inner.children[i] || null); });
      while (inner.children.length > els.length) inner.lastChild.remove();
      if (!g.items.length) {
        const e = document.createElement('div');
        e.className = 'ml-empty';
        e.textContent = g.empty || (g.key === 'skipped' ? 'Nothing skipped.' : 'Nothing here.');
        inner.appendChild(e);
      }
    }
    wanted.forEach((g, i) => { if (host.children[i] !== g) host.insertBefore(g, host.children[i] || null); });
    while (host.children.length > wanted.length) host.lastChild.remove();

    rowEls.forEach((el, id) => {
      const old = before.get(id);
      if (old === undefined || !el.isConnected) return;
      const now = el.getBoundingClientRect();
      if (!now.height || Math.abs(old - now.top) < 2) return;
      el.animate([{ transform: `translateY(${old - now.top}px)` }, { transform: 'none' }], { duration: 420, easing: 'cubic-bezier(.2,.8,.2,1)' });
    });
    summary();
  }

  function summary() {
    const n = (...s) => movies.filter((m) => s.includes(m.status)).length;
    const planned = n('planned'), skipped = n('skipped'), attention = n('attention', 'failed'), done = n('done'), fresh = n('new');
    const busy = running();
    const scanning = analysing();
    $('mlIntro').hidden = busy || scanning;
    $('mlOverall').hidden = !(busy || scanning);
    const startable = planned + n('failed', 'queued');
    $('mlStart').disabled = busy || analysing() || startable === 0;
    $('mlStart').textContent = busy ? 'Rendering…' : `Start (${startable})`;
    $('mlIntro').innerHTML = !librariesChosen ? 'Choose your libraries in Settings first.'
      : firstBatch ? 'New movies get clips automatically. Movies listed under <b>No clip yet</b> are rendered on the next run, or press <b>Start</b> to do it now.'
      : 'Each movie below already has its liveliest moments picked. Hover a title (or tap it) to see them. Skip any you don’t want, then press <b>Start</b>. Movies you add later get clips automatically.';
    if (scanning) {
      // Same coloured bar as rendering, filled by how many movies have been analysed.
      const total = movies.length, analysed = total - fresh;
      $('mlOverallFill').style.width = (total ? (analysed / total) * 100 : 0) + '%';
      $('mlSummaryText').innerHTML = `Picking the liveliest moments &middot; <b>${analysed}</b> of ${total} movies`;
      $('mlOverallText').textContent = `${planned} ready · ${attention} need attention · a few seconds per movie`;
      return;
    }
    if (!busy) {
      batch = null;   // a stopped batch must not count its pause as render time
      const prog = task.progress != null ? ` (${Math.min(100, Math.round(task.progress * 4))} %)` : '';
      $('mlSummaryText').innerHTML = !librariesChosen ? 'Preview Clips isn’t covering any library yet.'
        : analysing() ? `Picking moments…${prog} &middot; <b>${planned}</b> ready so far` + (fresh ? ` &middot; ${fresh} to go` : '')
        : `<b>${planned}</b> ready for a preview clip` + (done ? ` &middot; ${done} done` : '') + (skipped ? ` &middot; ${skipped} skipped` : '')
          + (fresh ? ` &middot; ${fresh} being analysed` : '') + (attention ? ` &middot; <span style="color:var(--warn)">${attention} need attention</span>` : '');
      return;
    }
    const total = done + n('queued', 'working');
    const mb = movies.reduce((a, m) => a + (m.status === 'done' ? m.clipSizeMb ?? 0 : 0), 0);
    const frac = movies.find((m) => m.status === 'working')?.progress ?? 0;
    $('mlOverallFill').style.width = (total ? ((done + frac) / total) * 100 : 0) + '%';
    $('mlSummaryText').innerHTML = `Making preview clips &middot; <b>${done}</b> of ${total} done`;
    // Time left from the speed seen so far in this batch (about 15 s a movie until there is something to measure).
    if (!batch || batch.total !== total) batch = { t0: performance.now(), done0: done + frac, total };
    const made = done + frac - batch.done0, secs = (performance.now() - batch.t0) / 1000;
    const per = made > 0.3 && secs > 5 ? secs / made : 15;
    const left = Math.max(0, (total - done - frac) * per);
    $('mlOverallText').textContent = `${done} of ${total} done · ${left < 60 ? 'less than a minute' : 'about ' + Math.round(left / 60) + ' min'} left · ${mb.toFixed(0)} MB so far`;
  }

  // ------------------------------------------------------------------ actions
  async function post(path) { await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl(path) }); }

  $('mlStart').addEventListener('click', async () => {
    hideCard(true);
    $('mlStart').disabled = true;
    try { await post('PreviewClips/Start'); } catch { Dashboard.alert('Could not start rendering.'); }
    open.working = open.queued = open.done = true;
    load();
  });
  $('mlPause').addEventListener('click', async () => {
    try { await post('PreviewClips/Stop'); } catch { /* the list refresh shows the real state */ }
    setTimeout(load, 800);
  });

  async function setSkip(id, skip) {
    try { await post(`PreviewClips/Movies/${id}/Skip?skip=${skip}`); } catch { Dashboard.alert('Could not change this movie.'); return; }
    const m = byId.get(id);
    m.status = skip ? 'skipped' : 'planned';
    if (skip) open.skipped = true;
    if (cardId === id) showCard(id, rowEls.get(id), cardPinned);
    render();
  }

  // ------------------------------------------------------------------ hover / tap card
  const card = $('mlCard');
  let cardId = null, cardPinned = false, hideTimer = 0, showTimer = 0, flip = 0, lastMove = 0;

  function hoverIn(id, el) {
    if (performance.now() - lastMove > 150) return; // a row slid under a still pointer
    if (cardPinned || matchMedia('(hover: none)').matches) return;
    clearTimeout(hideTimer); clearTimeout(showTimer);
    showTimer = setTimeout(() => showCard(id, el, false), cardId ? 0 : 140);
  }
  function hoverOut() {
    clearTimeout(showTimer);
    if (!cardPinned) hideTimer = setTimeout(() => hideCard(), 220);
  }
  card.addEventListener('mouseenter', () => clearTimeout(hideTimer));
  card.addEventListener('mouseleave', hoverOut);

  function togglePin(id, el) {
    if (cardPinned && cardId === id) { hideCard(true); return; }
    showCard(id, el, true);
  }

  function showCard(id, el, pin) {
    const m = byId.get(id);
    if (!m || !el) return;
    cardId = id; cardPinned = pin;
    rowEls.forEach((r) => r.classList.toggle('is-active', r === el));
    $('mlCardTitle').textContent = `${m.title}${m.year ? ' (' + m.year + ')' : ''}`;
    const problem = m.status === 'attention' || m.status === 'failed';
    $('mlCardMeta').textContent = problem ? 'No clip possible yet' : m.status === 'new' ? 'Moments are being picked'
      : `${runtime(m.runtime)} · ${m.segments.length} moments, ${m.custom ? 'picked by hand' : 'picked for liveliness'}`;
    $('mlCardReason').hidden = !problem;
    $('mlCardReason').textContent = m.reason || '';
    $('mlCardSegs').innerHTML = (m.thumb ? m.segments : []).map((s, i) => `<div class="ml-seg">
        <div class="ml-seg-img${tileStyle(m, s.start)}" data-i="${i}"></div>
        <div class="ml-seg-label"><span>Moment ${i + 1}</span><span>${fmt(s.start)}</span></div>
        <div class="ml-meter" title="Liveliness"><span style="width:${Math.round((s.score || 0) * 100)}%"></span></div></div>`).join('');
    hydrateThumbs($('mlCardSegs'));
    const skip = $('mlCardSkip');
    skip.hidden = !(m.status === 'planned' || m.status === 'skipped');
    skip.textContent = m.status === 'skipped' ? 'Undo skip' : 'Skip this movie';
    skip.onclick = () => setSkip(id, m.status !== 'skipped');
    const edit = $('mlCardEdit');
    edit.hidden = !(m.status === 'planned' || m.status === 'done' || m.status === 'failed');
    edit.setAttribute('href', `#/configurationpage?name=PreviewClipsEditor&id=${id}`);
    card.hidden = false;

    const r = el.getBoundingClientRect();
    const w = card.offsetWidth, h = card.offsetHeight;
    card.style.left = Math.min(window.innerWidth - w - 12, Math.max(12, r.right - w - 110)) + 'px';
    let top = r.bottom + 6;
    if (top + h > window.innerHeight - 12) top = Math.max(12, r.top - h - 6);
    card.style.top = top + 'px';

    // Flipbook: step through each moment (start → middle → end) so the card feels alive.
    clearInterval(flip);
    let k = 0;
    flip = setInterval(() => {
      k = (k + 1) % 3;
      card.querySelectorAll('.ml-seg-img').forEach((img) => {
        const s = m.segments[+img.dataset.i];
        const key = /data-tt="([^"]+)"/.exec(tileStyle(m, s.start + [0, s.length / 2, s.length - 0.5][k]))?.[1];
        if (key) { img.dataset.tt = key; hydrateThumbs(img); }
      });
    }, 600);
  }

  function hideCard(force) {
    if (cardPinned && !force) return;
    card.hidden = true; cardId = null; cardPinned = false;
    clearInterval(flip);
    rowEls.forEach((r) => r.classList.remove('is-active'));
  }
  $('mlCardClose').addEventListener('click', () => hideCard(true));
  $('mlSearch').addEventListener('input', (e) => { query = e.target.value.trim().toLowerCase(); render(); });

  view.addEventListener('viewshow', () => {
    ac = new AbortController();
    const sig = { signal: ac.signal };
    document.addEventListener('pointermove', () => { lastMove = performance.now(); }, { passive: true, ...sig });
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape') hideCard(true); }, sig);
    document.addEventListener('click', (e) => { if (cardPinned && !card.contains(e.target) && !e.target.closest('.ml-row')) hideCard(true); }, sig);
    window.addEventListener('scroll', () => { if (!cardPinned) hideCard(); }, { passive: true, ...sig });
    load();
  });
  view.addEventListener('viewhide', () => { clearTimeout(poll); hideCard(true); ac?.abort(); });
}
