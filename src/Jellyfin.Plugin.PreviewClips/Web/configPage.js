// Preview Clips: Settings page.
const PLUGIN_ID = 'dbf81048-4d10-43f7-b164-f7dbd0718f30';

const NUMBER_FIELDS = ['ClipLengthSeconds', 'SegmentCount', 'SpoilerLimitPercent', 'MinGapSeconds', 'AudioBitrateKbps', 'FadeSeconds'];
const BOOL_FIELDS = ['AutoRenderNew', 'SkipCredits', 'SkipIntroSegments', 'NormalizeLoudness', 'CropBlackBars', 'UseHardwareEncoding'];
const SELECT_FIELDS = ['OutputHeight', 'Quality', 'ExistingTrailers', 'ClipAudioLanguage'];
const MB_PER_SECOND = { 480: 0.12, 720: 0.22, 1080: 0.45, 2160: 1.4 };          // measured on test renders (Balanced)
const QUALITY_FACTOR = { Small: 0.7, Balanced: 1, High: 1.5 };

function hints(view) {
    const v = (id) => view.querySelector('#' + id).value;
    const len = Number(v('ClipLengthSeconds')) || 0;
    const n = Math.max(1, Number(v('SegmentCount')) || 1);
    view.querySelector('#segmentHint').textContent = `${n} moments of ${(len / n).toFixed(len % n ? 1 : 0)} s each`;
    const mb = len * (MB_PER_SECOND[v('OutputHeight')] ?? 0.22) * (QUALITY_FACTOR[v('Quality')] ?? 1);
    view.querySelector('#sizeHint').textContent = `About ${mb.toFixed(1)} MB per movie, so 100 movies ≈ ${(mb * 100 / 1024).toFixed(1)} GB.`;
}

async function loadLibraries(view) {
    const list = view.querySelector('#libraryList');
    try {
        const libs = await ApiClient.getJSON(ApiClient.getUrl('PreviewClips/Libraries'));
        if (!libs.length) {
            list.innerHTML = '<p class="fieldDescription">No movie libraries found on this server.</p>';
            return;
        }

        list.innerHTML = libs.map((l) => `<div class="checkboxContainer"><label>
            <input is="emby-checkbox" type="checkbox" class="pcs-lib" value="${l.Id}" ${l.Selected ? 'checked' : ''}><span>${l.Name.replace(/[&<>"]/g, '')}</span></label></div>`).join('');
    } catch {
        list.innerHTML = '<p class="fieldDescription">Could not load the libraries.</p>';
    }
}

function showRemake(view, count, config) {
    const panel = view.querySelector('#remakePanel');
    if (!count) { panel.hidden = true; return; }
    const what = count === 1 ? '1 clip was' : `${count} clips were`;
    view.querySelector('#remakeText').innerHTML = `${what} made with the old settings. Re-make ${count === 1 ? 'it' : 'them'} with the new ones? `
        + 'Each old clip keeps playing until its replacement is ready.';
    panel.hidden = false;
    panel.scrollIntoView({ behavior: 'smooth', block: 'center' });
    view.querySelector('#remakeNow').onclick = async () => {
        panel.hidden = true;
        await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('PreviewClips/Remake') }).catch(() => {});
        Dashboard.navigate('configurationpage?name=PreviewClipsMovies');
    };
    view.querySelector('#remakeLater').onclick = () => {
        panel.hidden = true;
        Dashboard.alert(config.AutoRenderNew
            ? 'They will be re-made in the nightly run.'
            : 'They are listed under "No clip yet" on the Movies page. Press Start there when you are ready.');
    };
}

export default function (view) {
    view.addEventListener('viewshow', async () => {
        Dashboard.showLoadingMsg();
        const [config] = await Promise.all([ApiClient.getPluginConfiguration(PLUGIN_ID), loadLibraries(view)]);
        for (const f of NUMBER_FIELDS) view.querySelector('#' + f).value = config[f];
        for (const f of SELECT_FIELDS) view.querySelector('#' + f).value = String(config[f] ?? '');
        for (const f of BOOL_FIELDS) view.querySelector('#' + f).checked = !!config[f];
        view.querySelector('#SkipStartMinutes').value = (config.SkipStartSeconds ?? 180) / 60;
        view.querySelector('#remakePanel').hidden = true;
        hints(view);
        Dashboard.hideLoadingMsg();
    });

    for (const id of ['ClipLengthSeconds', 'SegmentCount', 'OutputHeight', 'Quality']) {
        view.querySelector('#' + id).addEventListener('input', () => hints(view));
        view.querySelector('#' + id).addEventListener('change', () => hints(view));
    }

    view.querySelector('#deleteAll').addEventListener('click', async () => {
        let info;
        try { info = await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('PreviewClips/DeleteAll', { dryRun: true }), dataType: 'json' }); } catch { return; }
        if (!info.Count) { Dashboard.alert('There are no preview clips to delete.'); return; }
        const ok = confirm(`Delete all ${info.Count} preview clips (about ${info.SizeMb} MB)? This can't be undone. Automatic clips are turned off until you press Start again.`);
        if (!ok) return;
        Dashboard.showLoadingMsg();
        try {
            const r = await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('PreviewClips/DeleteAll'), dataType: 'json' });
            Dashboard.alert(`Deleted ${r.Deleted} preview clip${r.Deleted === 1 ? '' : 's'}.`);
        } catch {
            Dashboard.alert('Deleting failed. See the server log.');
        } finally {
            Dashboard.hideLoadingMsg();
        }
    });

    view.querySelector('#previewClipsForm').addEventListener('submit', async (e) => {
        e.preventDefault();
        Dashboard.showLoadingMsg();
        const config = await ApiClient.getPluginConfiguration(PLUGIN_ID);
        const before = (config.LibraryIds ?? []).join(',');
        for (const f of NUMBER_FIELDS) config[f] = Number(view.querySelector('#' + f).value);
        for (const f of BOOL_FIELDS) config[f] = view.querySelector('#' + f).checked;
        config.OutputHeight = Number(view.querySelector('#OutputHeight').value);
        config.Quality = view.querySelector('#Quality').value;
        config.ExistingTrailers = view.querySelector('#ExistingTrailers').value;
        config.ClipAudioLanguage = view.querySelector('#ClipAudioLanguage').value;
        config.SkipStartSeconds = Math.round(Number(view.querySelector('#SkipStartMinutes').value) * 60);
        config.LibraryIds = [...view.querySelectorAll('.pcs-lib:checked')].map((c) => c.value);
        const result = await ApiClient.updatePluginConfiguration(PLUGIN_ID, config);
        Dashboard.processPluginConfigurationUpdateResult(result);

        // New libraries: pick moments right away (nothing is rendered until Start).
        if (config.LibraryIds.join(',') !== before && config.LibraryIds.length) {
            await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('PreviewClips/Scan') }).catch(() => {});
            Dashboard.navigate('configurationpage?name=PreviewClipsMovies');
            return;
        }

        // Clips made with other settings (resolution, quality, ...) than these: offer to re-make them.
        // Checked on every save, so clips left over from an earlier change are offered too.
        {
            try {
                const { Count } = await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('PreviewClips/Remake', { dryRun: true }), dataType: 'json' });
                showRemake(view, Count, config);
            } catch { /* nothing to offer */ }
        }
    });
}
