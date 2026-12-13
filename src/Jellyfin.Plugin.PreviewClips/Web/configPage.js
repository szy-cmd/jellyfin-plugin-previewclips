// Preview Clips: Settings page.
const PLUGIN_ID = 'dbf81048-4d10-43f7-b164-f7dbd0718f30';

const NUMBER_FIELDS = ['ClipLengthSeconds', 'SegmentCount', 'SpoilerLimitPercent', 'MinGapSeconds', 'AudioBitrateKbps', 'FadeSeconds'];
const BOOL_FIELDS = ['AutoRenderNew', 'SkipCredits', 'SkipIntroSegments', 'NormalizeLoudness'];
const SELECT_FIELDS = ['OutputHeight', 'Quality', 'ExistingTrailers'];
const MB_PER_SECOND = { 480: 0.12, 720: 0.22, 1080: 0.4 };          // measured on test renders (Balanced)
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

export default function (view) {
    view.addEventListener('viewshow', async () => {
        Dashboard.showLoadingMsg();
        const [config] = await Promise.all([ApiClient.getPluginConfiguration(PLUGIN_ID), loadLibraries(view)]);
        for (const f of NUMBER_FIELDS) view.querySelector('#' + f).value = config[f];
        for (const f of SELECT_FIELDS) view.querySelector('#' + f).value = String(config[f]);
        for (const f of BOOL_FIELDS) view.querySelector('#' + f).checked = !!config[f];
        view.querySelector('#SkipStartMinutes').value = (config.SkipStartSeconds ?? 180) / 60;
        hints(view);
        Dashboard.hideLoadingMsg();
    });

    for (const id of ['ClipLengthSeconds', 'SegmentCount', 'OutputHeight', 'Quality']) {
        view.querySelector('#' + id).addEventListener('input', () => hints(view));
        view.querySelector('#' + id).addEventListener('change', () => hints(view));
    }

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
        config.SkipStartSeconds = Math.round(Number(view.querySelector('#SkipStartMinutes').value) * 60);
        config.LibraryIds = [...view.querySelectorAll('.pcs-lib:checked')].map((c) => c.value);
        const result = await ApiClient.updatePluginConfiguration(PLUGIN_ID, config);
        Dashboard.processPluginConfigurationUpdateResult(result);

        // New libraries: pick moments right away (nothing is rendered until Start).
        if (config.LibraryIds.join(',') !== before && config.LibraryIds.length) {
            await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('PreviewClips/Scan') }).catch(() => {});
            Dashboard.navigate('configurationpage?name=PreviewClipsMovies');
        }
    });
}
