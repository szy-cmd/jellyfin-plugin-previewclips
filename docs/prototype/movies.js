// Movies-list prototype: a collapsible, grouped list with hover previews and a simulated batch.
(() => {
  'use strict';
  const $ = (id) => document.getElementById(id);
  const movies = (window.PC_MOVIES || []).map((m) => ({ ...m, progress: 0, sizeMb: 0 }));
  const byId = new Map(movies.map((m) => [m.id, m]));

  const SIM_MS = 1500;          // simulated render time per movie
  const REAL_S = 15;            // typical real render time per movie, for the estimate shown
  let phase = 'idle';           // idle | running | paused | finished
  let query = '';
  const open = { ready: true, skipped: false, attention: false, working: true, queued: true, done: true };

  // ------------------------------------------------------------------ groups
  function groups() {
    const has = (s) => movies.filter((m) => m.status === s);
    if (phase === 'idle') {
      return [
        { key: 'ready', title: 'Ready to render', items: has('planned'), note: 'Moments picked automatically' },
        { key: 'skipped', title: 'Skipped', items: has('skipped'), note: 'No clip will be made' },
        { key: 'attention', title: 'Needs attention', items: has('attention'), note: 'Hover for the reason', cls: 'attention' },
      ];
    }
    return [
      { key: 'working', title: 'Working on now', items: has('working'), cls: 'working', hideEmpty: phase === 'finished', empty: phase === 'paused' ? 'Paused.' : 'Starting the next movie…' },
      { key: 'queued', title: 'Up next', items: has('queued'), hideEmpty: true },
      { key: 'done', title: 'Done', items: has('done').slice().reverse() },
      { key: 'skipped', title: 'Skipped', items: has('skipped'), hideEmpty: true },
      { key: 'attention', title: 'Needs attention', items: has('attention'), cls: 'attention', hideEmpty: true },
    ];
  }

  const groupEls = new Map();
  const rowEls = new Map();

  function groupEl(g) {
    let el = groupEls.get(g.key);
    if (!el) {
      el = document.createElement('section');
      el.className = 'ml-group';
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

  // ------------------------------------------------------------------ rows
  const fmt = (s) => { s = Math.round(s); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(x).padStart(2, '0'); };
  const runtime = (s) => (s >= 3600 ? Math.floor(s / 3600) + ' h ' : '') + Math.round((s % 3600) / 60) + ' m';
  const esc = (t) => String(t).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

  function rowEl(m) {
    let el = rowEls.get(m.id);
    if (!el) {
      el = document.createElement('div');
      el.className = 'ml-row';
      el.dataset.id = m.id;
      el.tabIndex = 0;
      el.addEventListener('mouseenter', () => hoverIn(m.id, el));
      el.addEventListener('mouseleave', hoverOut);
      el.addEventListener('click', (e) => { if (!e.target.closest('button, a')) togglePin(m.id, el); });
      el.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); togglePin(m.id, el); } });
      rowEls.set(m.id, el);
    }
    const key = m.status + '|' + phase;
    if (el.dataset.key !== key) {
      el.dataset.key = key;
      el.classList.toggle('working', m.status === 'working');
      const thumbs = m.segments.map((s) => `<img src="${s.frames[1]}" alt="" loading="lazy">`).join('');
      const sub = m.status === 'attention' ? esc(m.reason)
        : m.status === 'done' ? `Clip ready &middot; ${m.segments.length} &times; ${Math.round(m.segments[0].length)} s &middot; ${m.sizeMb.toFixed(1)} MB`
        : m.status === 'working' ? 'Rendering&hellip;'
        : `${runtime(m.runtime)} &middot; moments at ${m.segments.map((s) => fmt(s.start)).join(', ')}`;
      let actions = '';
      if (m.status === 'planned') actions = `<button class="ml-link" data-act="skip">Skip</button><a class="ml-link" href="editor.html?id=${m.id}">Edit</a>`;
      else if (m.status === 'skipped') actions = `<button class="ml-link" data-act="unskip">Undo skip</button>`;
      else if (m.status === 'queued') actions = `<span class="ml-badge queued">Waiting</span>`;
      else if (m.status === 'done') actions = `<span class="ml-badge done">&#10003; Ready</span><a class="ml-link" href="editor.html?id=${m.id}">Edit</a>`;
      el.innerHTML = `${m.poster ? `<img class="ml-poster" src="${m.poster}" alt="">` : '<div class="ml-poster"></div>'}
        <div class="ml-name"><div class="ml-title">${esc(m.title)}<span class="ml-year">${m.year || ''}</span></div><div class="ml-sub">${sub}</div></div>
        <div class="ml-thumbs">${m.status === 'attention' ? '' : thumbs}</div>
        <div class="ml-row-actions">${actions}</div>
        ${m.status === 'working' ? '<div class="ml-progress"><span></span></div>' : ''}`;
      el.querySelector('[data-act="skip"]')?.addEventListener('click', () => setSkip(m.id, true));
      el.querySelector('[data-act="unskip"]')?.addEventListener('click', () => setSkip(m.id, false));
    }
    const bar = el.querySelector('.ml-progress span');
    if (bar) bar.style.width = m.progress + '%';
    el.hidden = !!query && !m.title.toLowerCase().includes(query);
    return el;
  }

  // ------------------------------------------------------------------ render with FLIP animation
  function render() {
    const before = new Map();
    rowEls.forEach((el, id) => { const r = el.getBoundingClientRect(); if (r.height) before.set(id, r.top); });

    const host = $('mlGroups');
    const wanted = [];
    for (const g of groups()) {
      if (g.hideEmpty && !g.items.length) continue;
      const gel = groupEl(g);
      wanted.push(gel);
      const inner = gel.querySelector('.ml-group-inner');
      const els = g.items.map(rowEl);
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

    // FLIP: rows that moved slide from their old place to the new one.
    rowEls.forEach((el, id) => {
      const old = before.get(id);
      if (old === undefined || !el.isConnected) return;
      const now = el.getBoundingClientRect();
      if (!now.height) return;
      const dy = old - now.top;
      if (Math.abs(dy) < 2) return;
      el.animate([{ transform: `translateY(${dy}px)` }, { transform: 'none' }], { duration: 420, easing: 'cubic-bezier(.2,.8,.2,1)' });
    });
    summary();
  }

  // ------------------------------------------------------------------ summary + batch
  function summary() {
    const n = (s) => movies.filter((m) => m.status === s).length;
    const planned = n('planned'), skipped = n('skipped'), attention = n('attention'), done = n('done'), total = done + n('queued') + n('working');
    $('mlIntro').hidden = phase !== 'idle';
    $('mlOverall').hidden = phase === 'idle';
    $('mlStart').disabled = phase !== 'idle' || planned === 0;
    $('mlStart').textContent = phase === 'idle' ? `Start (${planned})` : phase === 'finished' ? 'Done' : 'Rendering…';
    if (phase === 'idle') {
      $('mlSummaryText').innerHTML = `<b>${planned}</b> movies ready for a preview clip` + (skipped ? ` &middot; ${skipped} skipped` : '') + (attention ? ` &middot; <span style="color:var(--warn)">${attention} need attention</span>` : '');
      return;
    }
    const left = total - done;
    $('mlOverallFill').style.width = (total ? (done + (movies.find((m) => m.status === 'working')?.progress || 0) / 100) / total * 100 : 0) + '%';
    const mb = movies.reduce((a, m) => a + m.sizeMb, 0);
    if (phase === 'finished') {
      $('mlSummaryText').innerHTML = `&#10003; All done: <b>${done}</b> preview clips made (${mb.toFixed(0)} MB). New movies will get clips automatically.`;
      $('mlOverallText').textContent = `${done} of ${total} done`;
      $('mlPause').hidden = true;
    } else {
      $('mlSummaryText').innerHTML = phase === 'paused' ? `Paused &middot; <b>${done}</b> of ${total} done` : `Making preview clips &middot; <b>${done}</b> of ${total} done`;
      $('mlOverallText').textContent = `${done} of ${total} done · about ${Math.max(1, Math.round(left * REAL_S / 60))} min left on a real server · ${mb.toFixed(0)} MB so far`;
      $('mlPause').textContent = phase === 'paused' ? 'Resume' : 'Pause';
    }
  }

  function start() {
    hideCard(true);
    movies.forEach((m) => { if (m.status === 'planned') m.status = 'queued'; });
    phase = 'running';
    open.working = open.queued = open.done = true;
    next();
  }

  function next() {
    if (phase !== 'running') return;
    const m = movies.find((x) => x.status === 'queued');
    if (!m) { phase = 'finished'; render(); return; }
    m.status = 'working';
    m.progress = 0;
    render();
    const t0 = performance.now();
    const tick = (t) => {
      if (phase === 'paused') { requestAnimationFrame((tt) => { if (phase === 'paused') { requestAnimationFrame(tick); } else { tick(tt); } }); return; }
      m.progress = Math.min(100, (t - t0) / SIM_MS * 100);
      const bar = rowEls.get(m.id)?.querySelector('.ml-progress span');
      if (bar) bar.style.width = m.progress + '%';
      summary();
      if (m.progress < 100) { requestAnimationFrame(tick); return; }
      m.status = 'done';
      m.sizeMb = 3.5 + ((m.runtime % 37) / 37) * 3.5;
      render();
      setTimeout(next, 250);
    };
    requestAnimationFrame(tick);
  }

  $('mlStart').addEventListener('click', start);
  $('mlPause').addEventListener('click', () => {
    if (phase === 'running') { phase = 'paused'; summary(); }
    else if (phase === 'paused') { phase = 'running'; summary(); }
  });

  function setSkip(id, skip) {
    const m = byId.get(id);
    m.status = skip ? 'skipped' : 'planned';
    if (skip && !open.skipped) open.skipped = true;
    if (cardId === id) showCard(id, rowEls.get(id), cardPinned);
    render();
  }

  // ------------------------------------------------------------------ hover / tap card
  const card = $('mlCard');
  let cardId = null, cardPinned = false, hideTimer = 0, showTimer = 0, flip = 0;

  let lastMove = 0;
  document.addEventListener('pointermove', () => { lastMove = performance.now(); }, { passive: true });

  function hoverIn(id, el) {
    if (performance.now() - lastMove > 150) return; // row slid under a still pointer
    if (cardPinned || matchMedia('(hover: none)').matches) return;
    clearTimeout(hideTimer);
    clearTimeout(showTimer);
    showTimer = setTimeout(() => showCard(id, el, false), cardId ? 0 : 140);
  }
  function hoverOut() {
    clearTimeout(showTimer);
    if (cardPinned) return;
    hideTimer = setTimeout(() => hideCard(), 220);
  }
  card.addEventListener('mouseenter', () => clearTimeout(hideTimer));
  card.addEventListener('mouseleave', hoverOut);

  function togglePin(id, el) {
    if (cardPinned && cardId === id) { hideCard(true); return; }
    showCard(id, el, true);
  }

  function showCard(id, el, pin) {
    const m = byId.get(id);
    cardId = id;
    cardPinned = pin;
    rowEls.forEach((r) => r.classList.toggle('is-active', r === el));
    $('mlCardTitle').textContent = `${m.title}${m.year ? ' (' + m.year + ')' : ''}`;
    $('mlCardMeta').textContent = m.status === 'attention' ? 'No clip possible yet'
      : `${runtime(m.runtime)} · ${m.segments.length} moments × ${Math.round(m.segments[0]?.length || 10)} s, picked for liveliness`;
    $('mlCardReason').hidden = m.status !== 'attention';
    $('mlCardReason').textContent = m.reason || '';
    $('mlCardSegs').innerHTML = m.segments.map((s, i) => `<div class="ml-seg">
        <img class="ml-seg-img" src="${s.frames[0]}" data-frames='${JSON.stringify(s.frames)}' alt="Moment ${i + 1}">
        <div class="ml-seg-label"><span>Moment ${i + 1}</span><span>${fmt(s.start)}</span></div>
        <div class="ml-meter" title="Liveliness"><span style="width:${Math.round((s.score || 0) * 100)}%"></span></div></div>`).join('');
    const skip = $('mlCardSkip');
    skip.hidden = !(m.status === 'planned' || m.status === 'skipped');
    skip.textContent = m.status === 'skipped' ? 'Undo skip' : 'Skip this movie';
    skip.onclick = () => setSkip(id, m.status !== 'skipped');
    $('mlCardEdit').hidden = m.status === 'attention' || m.status === 'working' || m.status === 'queued';
    $('mlCardEdit').href = `editor.html?id=${id}`;
    card.hidden = false;

    // Position: beside the row's thumbnails, flipping above when there is no room below.
    const r = el.getBoundingClientRect();
    const w = card.offsetWidth, h = card.offsetHeight;
    let left = Math.min(window.innerWidth - w - 12, Math.max(12, r.right - w - 110));
    let top = r.bottom + 6;
    if (top + h > window.innerHeight - 12) top = Math.max(12, r.top - h - 6);
    card.style.left = left + 'px';
    card.style.top = top + 'px';

    // Flipbook: step through each moment's frames so the card feels alive.
    clearInterval(flip);
    let k = 0;
    flip = setInterval(() => {
      k++;
      card.querySelectorAll('.ml-seg-img').forEach((img) => { const f = JSON.parse(img.dataset.frames); img.src = f[k % f.length]; });
    }, 600);
  }

  function hideCard(force) {
    if (cardPinned && !force) return;
    card.hidden = true;
    cardId = null;
    cardPinned = false;
    clearInterval(flip);
    rowEls.forEach((r) => r.classList.remove('is-active'));
  }
  $('mlCardClose').addEventListener('click', () => hideCard(true));
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') hideCard(true); });
  document.addEventListener('click', (e) => { if (cardPinned && !card.contains(e.target) && !e.target.closest('.ml-row')) hideCard(true); });
  window.addEventListener('scroll', () => { if (!cardPinned) hideCard(); }, { passive: true });

  $('mlSearch').addEventListener('input', (e) => { query = e.target.value.trim().toLowerCase(); render(); });

  if (!movies.length) {
    $('mlGroups').innerHTML = '<p class="ml-hint">No data. Run <code>python -I tools/make-movies-prototype.py --db &lt;copy of jellyfin.db&gt;</code> first.</p>';
    return;
  }
  render();
})();
