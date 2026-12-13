const PLUGIN_ID = 'dbf81048-4d10-43f7-b164-f7dbd0718f30';

const NUMBER_FIELDS = ['ClipLengthSeconds', 'SegmentCount', 'SkipStartSeconds', 'SpoilerLimitPercent', 'MinGapSeconds', 'OutputHeight', 'AudioBitrateKbps'];
const BOOL_FIELDS = ['SkipCredits', 'SkipIntroSegments', 'NormalizeLoudness'];
const STRING_FIELDS = ['Quality'];

function updateHint(view) {
    const len = Number(view.querySelector('#ClipLengthSeconds').value) || 0;
    const n = Number(view.querySelector('#SegmentCount').value) || 1;
    view.querySelector('#segmentHint').textContent = `${(len / n).toFixed(1)} s per segment`;
}

export default function (view) {
    view.addEventListener('viewshow', () => {
        Dashboard.showLoadingMsg();
        ApiClient.getPluginConfiguration(PLUGIN_ID).then((config) => {
            for (const f of NUMBER_FIELDS.concat(STRING_FIELDS)) view.querySelector('#' + f).value = config[f];
            for (const f of BOOL_FIELDS) view.querySelector('#' + f).checked = !!config[f];
            updateHint(view);
            Dashboard.hideLoadingMsg();
        });
    });

    view.querySelector('#ClipLengthSeconds').addEventListener('input', () => updateHint(view));
    view.querySelector('#SegmentCount').addEventListener('input', () => updateHint(view));

    view.querySelector('#previewClipsForm').addEventListener('submit', (e) => {
        e.preventDefault();
        Dashboard.showLoadingMsg();
        ApiClient.getPluginConfiguration(PLUGIN_ID).then((config) => {
            for (const f of NUMBER_FIELDS) config[f] = Number(view.querySelector('#' + f).value);
            for (const f of STRING_FIELDS) config[f] = view.querySelector('#' + f).value;
            for (const f of BOOL_FIELDS) config[f] = view.querySelector('#' + f).checked;
            return ApiClient.updatePluginConfiguration(PLUGIN_ID, config);
        }).then((result) => Dashboard.processPluginConfigurationUpdateResult(result));
        return false;
    });
}
