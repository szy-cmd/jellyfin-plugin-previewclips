"""One-off port of the editor prototype into the plugin's dashboard page (kept for reference).

Reads docs/prototype/editor.{html,js,css} and writes src/Jellyfin.Plugin.PreviewClips/Web/editor.{html,js}:
- CSS is scoped to .pcx so it can't affect the rest of Jellyfin's dashboard;
- the page reads its data from the plugin API and saves through it;
- window listeners are removed when the page is left.
"""
import os
import re

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROTO = os.path.join(REPO, "docs", "prototype")
WEB = os.path.join(REPO, "src", "Jellyfin.Plugin.PreviewClips", "Web")


def scope_css(css, scope):
    """Prefixes every selector with the scope class (handles @media blocks)."""
    css = re.sub(r"/\*.*?\*/", "", css, flags=re.S)
    css = css.replace("[hidden] { display: none !important; }", "")
    css = css.replace(":root {", scope + " {")
    css = re.sub(r"html, body \{", scope + " {", css)
    css = css.replace("* { box-sizing: border-box; }", f"{scope}, {scope} * {{ box-sizing: border-box; }}")
    out, i = [], 0
    for m in re.finditer(r"([^{}]+)\{([^{}]*)\}|(@media[^{]+)\{|(\})", css):
        sel, body, media, close = m.groups()
        if media:
            out.append(media.strip() + " {")
        elif close:
            out.append("}")
        else:
            sels = []
            for s in sel.split(","):
                s = s.strip()
                if not s or s.startswith("@") or s.startswith("from") or s.startswith("to") or s.endswith("%"):
                    sels.append(s)
                elif s.startswith(scope):
                    sels.append(s)
                else:
                    sels.append(f"{scope} {s}")
            out.append(", ".join(sels) + " {" + body + "}")
    return f"{scope} [hidden] {{ display: none !important; }}\n" + "\n".join(out)


def port_editor():
    html = open(os.path.join(PROTO, "editor.html"), encoding="utf-8").read()
    js = open(os.path.join(PROTO, "editor.js"), encoding="utf-8").read()
    css = open(os.path.join(PROTO, "editor.css"), encoding="utf-8").read()

    body = html[html.index('<div class="pc-page">'):html.index('<script src="data.js')]
    body = body.replace('<button class="pc-icon-btn" title="Back to Movies" aria-label="Back">', '<button class="pc-icon-btn" id="pcBack" title="Back to Movies" aria-label="Back">')
    body = body.replace("Defaults for all movies are in the <b>Settings</b> tab.", 'Defaults for all movies are in <a is="emby-linkbutton" class="pc-link" href="#/configurationpage?name=PreviewClips">Settings</a>.')
    page = f'''<!DOCTYPE html>
<html lang="en">
<head><meta charset="utf-8"><title>Preview Clips: edit moments</title></head>
<body>
<div id="previewClipsEditorPage" data-role="page" class="page type-interior pluginConfigurationPage" data-require="emby-button" data-controller="__plugin/PreviewClipsEditorJs">
<div data-role="content">
<div class="content-primary pcx">
<div class="pc-empty" id="pcEmpty" hidden></div>
{body}</div>
</div>
<style>
{scope_css(css, ".pcx")}
.pcx .pc-page {{ padding-top: 8px; }}
.pcx .pc-footer {{ position: sticky; left: auto; right: auto; bottom: 0; margin: 16px -4px 0; border-radius: 10px 10px 0 0; z-index: 10; }}
.pcx .pc-empty {{ padding: 40px; text-align: center; color: var(--muted); }}
.pcx .pc-link {{ color: var(--accent); padding: 0; }}
</style>
</div>
</body>
</html>
'''
    open(os.path.join(WEB, "editor.html"), "w", encoding="utf-8").write(page)

    # ---- JS: wrap the prototype in mount(root, D, id) and wire it to the API.
    start = js.index("const MAX")
    core = js[start:]
    core = core.replace("document.querySelectorAll", "root.querySelectorAll").replace("document.querySelector(", "root.querySelector(")
    core = core.replace("window.addEventListener(", "on(window, ")
    core = core.replace("""const API = {
  frame: (t) => `/api/frame?t=${t.toFixed(1)}`,
  moment: (start, len) => `/api/moment?start=${start.toFixed(1)}&length=${len.toFixed(1)}`,
};""", """const API = {
  frame: (t) => url(`PreviewClips/Movies/${id}/Frame`, { t: t.toFixed(1) }),
  moment: (start, len) => url(`PreviewClips/Movies/${id}/Moment`, { start: start.toFixed(1), length: len.toFixed(1) }),
};""")
    core = core.replace("""$('pcSave').addEventListener('click', () => { state.dirty = false; renderFooter(); toast('Saved. The clip will be re-rendered on the next scheduled run.'); });   // API: PUT /Override
$('pcRender').addEventListener('click', () => { state.dirty = false; renderFooter(); toast('Saved. Rendering…'); });                                             // API: POST /Render""",
"""async function save() {
  const body = { Mode: state.mode, Segments: state.mode === 'custom' ? state.segments.map((s) => ({ Start: s.start, Length: s.length })) : null };
  await ApiClient.ajax({ type: 'PUT', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Override`), data: JSON.stringify(body), contentType: 'application/json' });
  // Off means no clip: remove the one this plugin made (only ever a file it made itself).
  if (state.mode === 'excluded' && D.hasClip) { await ApiClient.ajax({ type: 'DELETE', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Clip`) }); D.hasClip = false; }
  state.dirty = false; renderFooter();
}
$('pcSave').addEventListener('click', () => save().then(() => toast(state.mode === 'excluded' ? 'Saved. This movie won\u2019t have a clip; any clip this plugin made was removed.' : 'Saved. The clip is made on the next run, or choose Save & render.'), () => toast('Saving failed.')));
$('pcRender').addEventListener('click', async () => {
  try {
    await save();
    if (state.mode === 'excluded') {
      toast('Saved. Any clip this plugin made for this movie was removed.');
    } else {
      await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Render`) });
      toast('Saved. Rendering has started; the clip appears under Finished clip when it is ready.');
    }
  } catch { toast('Something went wrong. See the server log.'); }
});""")
    core = core.replace("""$('pcRepick').addEventListener('click', () => { state.segments = autoPick(); state.active = 0; touch(); toast('New moments picked. Nothing is rendered until you choose Save & render.'); });""",
"""$('pcRepick').addEventListener('click', async () => {
  try {
    const segs = await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl(`PreviewClips/Movies/${id}/Repick`), dataType: 'json' });
    D.autoSegments = camel(segs);
    backToAuto();
    toast('New moments picked. Nothing is rendered until you choose Save & render.');
  } catch { toast('Picking new moments failed.'); }
});""")
    core = core.replace("""const st = $('pcStatus'); st.textContent = D.status === 'ready' ? 'Clip ready' : D.status; st.className = 'pc-status ' + D.status;
if (D.clipUrl) { $('pcPlayer').src = D.clipUrl + '#t=8'; $('pcPlayerCaption').textContent = 'Current clip · ' + D.clipInfo; }""",
"""const STATUS = { Done: ['Clip ready', 'ready'], Planned: D.hasClip ? ['Clip out of date', 'outdated'] : ['No clip yet', 'excluded'], Queued: ['Waiting to render', 'outdated'], Rendering: ['Rendering…', 'outdated'], Skipped: ['No clip (skipped)', 'excluded'], Failed: ['Render failed', 'outdated'] };
const st = $('pcStatus'); const [stText, stCls] = STATUS[D.status] ?? [D.status, 'excluded']; st.textContent = stText; st.className = 'pc-status ' + stCls;
if (D.hasClip) { $('pcPlayer').src = url(`PreviewClips/Movies/${id}/Clip`) + '#t=8'; $('pcPlayerCaption').textContent = `Current clip · ${D.clipSizeMb ?? '?'} MB`; }
else { $('pcPlayerCaption').textContent = 'No clip rendered yet. Choose Save & render.'; }
if (D.needsCheck) toast('The movie file changed since you picked these moments by hand. Check they still fit.');""")
    core = core.replace("new ResizeObserver(() => { renderStrip(); renderAll(); }).observe(scroll);", "const ro = new ResizeObserver(() => { renderStrip(); renderAll(); });\nro.observe(scroll);\n$('pcBack').addEventListener('click', () => Dashboard.navigate('configurationpage?name=PreviewClipsMovies'));\nreturn () => { ac.abort(); ro.disconnect(); stopMoment(); };")
    core = core.replace("const mbps = { 480: 0.12, 720: 0.22, 1080: 0.40 }[D.settings.height] ?? 0.22;", "const mbps = { 480: 0.12, 720: 0.22, 1080: 0.40 }[D.settings.height ?? 720] ?? 0.22;")
    core = core.replace("b.title = has ? '' : 'Not analysed yet: the full analysis adds sound.';", "b.title = has ? '' : 'Sound is only measured for the candidate moments, so there is no sound curve for the whole film.';")
    core = "\n".join("  " + l if l.strip() else l for l in core.splitlines())

    page_js = '''// Preview Clips: per-movie editor (Dashboard → Plugins → Preview Clips → Movies → Edit).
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
'''
    page_js += core.replace("  const state = {\n    mode: D.override?.mode ?? 'auto',", "  const state = {\n    mode: D.override?.mode ?? 'auto',")
    # Start from the user's hand-picked moments when there are some.
    page_js = page_js.replace("    segments: structuredClone(D.autoSegments),", "    segments: structuredClone(D.customSegments ?? D.autoSegments),")
    page_js += "\n}\n"
    open(os.path.join(WEB, "editor.js"), "w", encoding="utf-8").write(page_js)
    print("editor.html / editor.js written")


if __name__ == "__main__":
    port_editor()
