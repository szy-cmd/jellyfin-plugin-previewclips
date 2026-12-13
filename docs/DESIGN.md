# Preview Clips: a Jellyfin plugin that makes local trailers from your own movies

Working name: **Preview Clips** (`Jellyfin.Plugin.PreviewClips`). The name is easy to change.
Status: **approved 2026-12-13.** Decisions: repo at `D:\Dev\jellyfin-plugin-previewclips`, public GitHub repo, the shared-folder collection skipped for now (section 8, option 2).

---

## 1. What I found

### Server
| Item | Value | What it means |
|---|---|---|
| Jellyfin | 12.2.0 (jellyfin.dll 12.2.0) | NuGet `Jellyfin.Controller` / `Jellyfin.Model` / `Jellyfin.Common` **12.2.0** |
| Runtime | net10.0 (10.0.12) | Plugin targets `net10.0` and `targetAbi 12.2.0.0`. The official template is still on 10.11, so I set these by hand |
| .NET SDK on this PC | only 8.0 | The .NET 10 SDK has to be installed, **on D:** |
| ffmpeg | 8.1.3-Jellyfin: libx264, h264_nvenc (GTX 1080), aac, libfdk_aac | Uses Jellyfin's own ffmpeg (`IMediaEncoder.EncoderPath`) |
| Free space | C: 43 GB, D: 174 GB, I: 126 GB (95 % full) | Repo, SDK, NuGet cache and analysis cache all go on D:. Only the final clips go on I: |

### Library (Movies)
- 63 movie files. **40 have a folder of their own. 23 films share one folder.**
- Trickplay is saved next to the media: `<file>.trickplay\320 - 10x10\N.jpg`, i.e. 320×180 thumbnails every 10 s, 100 per sheet.
- Credits segments (Outro): 48 movies. Chapter markers: 36 movies. EDL files also exist (EDL Creator).

### Test encode (done in the scratchpad; nothing written to I:)
30 s clip from a 1080p H.264 test film (4 segments × 7.5 s, 720p, x264 CRF 23, AAC 128k, fades): **7 s to encode, 4.3 MB.**
All 63 movies would add up to about **270 MB** on I:.

### Important: the 23-film shared folder
I checked Jellyfin 12.2's source (`MovieResolver` / `BaseItem.SearchesContainingFolderForExtras`). A movie in a folder with other movies is marked as *mixed folder*, and Jellyfin **does not look for extras for it at all**. So `Film-trailer.mp4` next to it and a `trailers\` folder are both ignored. The Media Bar would never see a clip for those 23 films. Options are in section 8.

### Crowd-sourced timestamps
Nothing usable for picking *highlights*:
- **TheIntroDB:** intro and credits times by TMDB id. Only helps avoid credits, and your credits segments already cover that.
- **SponsorBlock highlights:** YouTube only.
- **YouTube "most replayed" heatmap:** works only for popular uploads, you'd have to match the upload to your exact cut, it's scraped, and it may break YouTube's terms.
- **Plex / Kodi markers:** generated locally, with no public crowd API.
- **TMDB:** no timestamps.

**Decision: pick segments locally with heuristics.** TheIntroDB could later fill credits ranges for movies that have no Outro segment.

---

## 2. Goals and what's out of scope
**Goals:**
- A real dashboard plugin: global settings, a per-movie editor, a scheduled task, and "generate now" per movie and for everything.
- Automatic segment choice that avoids spoilers, with a visual trickplay timeline to check and adjust it before rendering.
- H.264/AAC MP4 that direct-plays in browsers, saved as a local trailer Jellyfin recognises, and as small as possible.
- Handles movies that are already in the library and source files that get replaced later.

**Out of scope (for now):**
- Anime / Shokofin VFS.
- TV series.
- Downloading official trailers. Phase 4 only *respects* trailers that are already present.

---

## 3. Architecture

```
Jellyfin.Plugin.PreviewClips (one DLL, net10.0)
│
├─ Plugin.cs                 BasePlugin<PluginConfiguration>, IHasWebPages (3 embedded pages)
├─ PluginServiceRegistrator  registers the services below (DI)
│
├─ Configuration/
│   ├─ PluginConfiguration   global settings (XML, stored by Jellyfin)
│   └─ (overrides)           per-movie JSON in the plugin data folder (on D: via the junction)
│
├─ Core/  (no Jellyfin types, so it can be unit-tested and run from a CLI test tool)
│   ├─ SegmentPlanner        scores candidate windows and picks N spoiler-safe segments
│   ├─ SignalSources         trickplay visuals · keyframe/cut density · audio loudness · segments/chapters
│   ├─ FfmpegRunner          builds and runs the ffmpeg command (cancellable, with progress)
│   └─ ClipManifest          what a clip was built from (source size/mtime, settings hash, segments)
│
├─ Services/
│   ├─ MovieCatalog          enumerates movies in the chosen libraries, works out each status
│   ├─ AnalysisService       runs and caches signal extraction per movie (cache on D:)
│   ├─ ClipService           plan → render → write tmp → atomic rename → refresh the item
│   └─ TrickplayReader       ITrickplayManager: tile layout and paths
│
├─ Tasks/
│   └─ GeneratePreviewClipsTask  IScheduledTask: missing / outdated → render; orphan cleanup
│
└─ Api/PreviewClipsController  [Authorize(Policy = RequiresElevation)], admins only
     GET  /PreviewClips/Movies                 list + status
     GET  /PreviewClips/Movies/{id}            settings in effect, override, trickplay layout, signals
     GET  /PreviewClips/Movies/{id}/Plan       auto plan (segments + scores), nothing rendered
     PUT  /PreviewClips/Movies/{id}/Override   save manual segments / length / exclude
     POST /PreviewClips/Movies/{id}/Render     render now
     DELETE /PreviewClips/Movies/{id}/Clip     delete our clip (only files we created)
     POST /PreviewClips/RenderAll              queue everything missing or outdated
```

**What the UI uses that Jellyfin already provides:**
- The timeline uses Jellyfin's existing endpoint `/Videos/{id}/Trickplay/{width}/{index}.jpg`, so there is no extra image work.
- The finished clip plays through `/Videos/{trailerId}/stream?static=true`, exactly as the Media Bar plays it.

### Flow for one movie
1. **Status check.** No clip, clip outdated (source size or mtime changed, settings hash changed, or the override changed), excluded, or ready.
2. **Analysis**, cached by source size and mtime, so it only reruns when the file changes:
   - **Trickplay frames** (free, already on disk): per 10 s brightness, colourfulness, black or flat frames, and how much consecutive thumbnails differ (motion and cuts at coarse resolution).
   - **Cut density:** keyframe timestamps from ffprobe with `-skip_frame nokey`, only reading the stream. Encoders put keyframes at scene cuts, so more keyframes per minute means more action.
   - **Audio loudness:** ffmpeg `ebur128` on the main audio track only, giving momentary loudness per second. Takes about a minute per movie.
   - **Exclusions:** Intro and Outro media segments, chapter names ("Credits", "End"), EDL files, black and silent stretches.
3. **Planning** (instant, and repeatable as you change settings in the UI):
   - Allowed range is `[skipStart, min(spoilerLimit %, creditsStart)]`.
   - Score every window of `segmentLength` seconds, choose N that don't overlap with at least a minimum gap between them, and keep them in film order.
   - Snap each start to a nearby scene cut so a segment never begins mid-shot.
4. **Render:**
   - One ffmpeg pass with input seek per segment (`-ss/-t`), scaled to the output height.
   - 0.3 s fades in and out, audio downmixed to stereo and loudness-normalised to about -16 LUFS so clips aren't jarringly loud.
   - libx264 High@4.0, yuv420p, `+faststart`, AAC.
   - A metadata tag `comment=PreviewClips:<hash>` marks the file as ours.
5. **Write safely:**
   - Write to `.<name>.previewclips.tmp`. Dot-prefixed files are ignored by Jellyfin's scanner.
   - Rename to `<movie basename>-trailer.mp4`, then refresh that one movie with a fresh `DirectoryService`.
   - The trailer then appears under `/Items/{id}/LocalTrailers` for the Media Bar.

### Safety rules built into the code
- Never touches media files. Only ever writes, overwrites or deletes files that carry our tag and our naming.
- If a non-plugin `*-trailer.*` already exists, it is left alone. By default the movie is skipped (phase 4 makes that a setting).
- **Orphan cleanup:** if a movie file is replaced under a new name, the old `oldname-trailer.mp4` is deleted only if it's ours and no video with that basename exists any more.
- Limits: one render at a time by default, lower-priority ffmpeg process, cancellable from the task page.

---

## 4. Global settings (defaults)
| Setting | Default | Notes |
|---|---|---|
| Libraries | Movies | Checkbox per library (movie libraries only) |
| Clip length | 30 s | 10–120 s |
| Segments per clip | 4 | 1–10; length per segment = clip ÷ segments |
| Skip opening | 3 min | Also skips any Intro segment |
| Spoiler limit | stop at 45 % of runtime | Slider 10–90 % |
| Skip credits | on | Uses Outro segment, then chapters, then EDL, then a 92 % fallback |
| Min gap between segments | 60 s | Stops segments clustering |
| Resolution | 720p | 480 / 720 / 1080, never upscaled |
| Quality | Balanced (CRF 23) | Small (CRF 26) / Balanced / High (CRF 20) |
| Encoder | CPU (libx264) | NVENC option in phase 4 |
| Audio | AAC 128k stereo, normalised | 96 / 128 / 160 |
| Fades | 0.3 s | 0–1 s |
| Existing trailers | Skip movies that already have a non-plugin local trailer | Phase 4 adds "prefer official, our clip as fallback" |
| Schedule | Daily 03:00 + after library scan | Edited on Jellyfin's Scheduled Tasks page |

## 5. Per-movie overrides
Stored per movie in the plugin data folder, keyed by item id, with the TMDB/IMDb id and path kept so overrides survive a replacement file.
Each override can set:
- **Mode:** Auto (global) / Auto with different length or segments / Manual segments / Excluded.
- **Manual segments:** a list of `{start, length}`. Changing them marks the clip outdated, and it re-renders on the next run or straight away with "Render now".

If the source file is replaced, manual segments are kept but marked **"needs review"**: the cut may differ, so they're re-snapped to the new keyframes and flagged in the list.

---

## 6. UI (Dashboard → Plugins → Preview Clips)

Built from the dashboard's own components (`emby-input`, `emby-checkbox`, `emby-select`, `emby-button`, `listItem`, `cardBox`) and theme CSS variables, so it looks native in dark and light themes. Three tabs on one page, the same way built-in pages use tabs:

### Tab 1: Settings
```
┌ Preview Clips ─────────────────────────────────────────────────────────┐
│ [ Settings ]  Movies   Activity                                        │
│                                                                        │
│ LIBRARIES        ☑ Movies   ☐ Anime (VFS – not supported yet)          │
│                                                                        │
│ CLIP             Length [ 30 ] s     Segments [ 4 ]  → 7.5 s each      │
│                                                                        │
│ WHERE TO SAMPLE  ├──▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓░░░░░░░░░░░░░░░░░░░░░░░░██┤        │
│                  skip 3 min ▲     spoiler limit ▲ 45 %   credits ▲     │
│                  ☑ Skip credits  ☑ Skip intro segments  Min gap [60] s │
│                                                                        │
│ OUTPUT           Resolution [720p ▾]  Quality [Balanced ▾]  Audio [128k▾]│
│                  Estimated: ~4 MB per clip · ~270 MB for 63 movies     │
│                                                                        │
│ EXISTING TRAILERS ( ) Skip movies that already have one   (later: ...) │
│                                                                        │
│                       [ Save ]   [ Generate missing clips now ]        │
└────────────────────────────────────────────────────────────────────────┘
```

### Tab 2: Movies (status list)
```
 Filter: [All ▾]  [Search…]                         40 ready · 2 outdated · 21 unsupported
 ┌──────────────────────────────────────────────────────────────────────┐
 │ ▣ Example Film (2025)       ● Ready     30 s · 4.3 MB     [Edit] [▶]   │
 │ ▣ Akira (1988)            ● Outdated  source replaced   [Edit] [⟳]   │
 │ ▣ Another Film (2024)   ○ Missing                     [Edit] [⟳]   │
 │ ▣ Some Film (2019)        ⊘ Excluded                    [Edit]       │
 │ ▣ Shared Folder Film (2001)    ⚠ Shared folder – see help    [Edit]       │
 └──────────────────────────────────────────────────────────────────────┘
```

### Per-movie editor (opens from Edit)
The "tab" for one movie. Phase 4 also adds a *Preview clip* button on the movie's detail page that opens it.
```
 ← Movies   Example Film (2025) · 1h47m · trickplay ✓ · credits at 1:39:12
 ┌──────────────────────────────────────────────────────────────────────┐
 │  [current clip player 16:9]           Mode (•) Auto ( ) Manual ( ) Excluded
 │                                       Length [30] s  Segments [4]    │
 │                                       [ Re-pick ]  [ Reset to global ]│
 ├──────────────────────────────────────────────────────────────────────┤
 │ TIMELINE (trickplay filmstrip, hover = frame preview, zoomable)      │
 │ ▒▒▒│▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓│░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░│███   │
 │ intro  allowed range           after spoiler limit (dimmed)   credits│
 │ score ╱╲_╱╲╱‾╲__╱╲╱╲___╱‾‾╲_ (loudness + cuts + visual)               │
 │        [1]      [2]     [3]   [4]   ← segment blocks: drag to move,  │
 │                                       drag edges to resize           │
 ├──────────────────────────────────────────────────────────────────────┤
 │ #  Start     Length  Frames                     Score                │
 │ 1  00:10:00  7.5 s   [▢][▢][▢]                  0.82  [✕]            │
 │ 2  00:18:20  7.5 s   [▢][▢][▢]                  0.77  [✕]  [+ Add]   │
 ├──────────────────────────────────────────────────────────────────────┤
 │ Changes are previewed with trickplay only; nothing renders until     │
 │ you confirm.                  [ Save ]   [ Save & render now (~7 s) ]│
 └──────────────────────────────────────────────────────────────────────┘
```
- Clicking a segment shows its trickplay frames large, as a 3–4 frame strip.
- Editing switches the mode to Manual automatically.
- "Re-pick" re-runs the auto planner using this movie's length and segment settings.

### Tab 3: Activity
Last run, queue, per-movie results and errors with the ffmpeg error tail, disk used by clips, and a "Delete all generated clips" button that asks for confirmation.

---

## 7. Repository and release setup
- **Repo** (folder for you to choose, suggestion `D:\Dev\jellyfin-plugin-previewclips`) + GitHub:
  ```
  src/Jellyfin.Plugin.PreviewClips/      plugin
  src/Jellyfin.Plugin.PreviewClips.Core/ (folder or project) testable core
  tools/PreviewClips.Cli/                runs analysis+plan+render on a file without Jellyfin (for testing)
  tests/                                 xUnit tests for the planner
  build.ps1                              build / pack zip / compute MD5 / update manifest
  manifest.json                          Jellyfin plugin-repository manifest
  .github/workflows/                     CI build + release on tag v*.*.*.*
  README.md, CHANGELOG.md, docs/DESIGN.md, LICENSE (GPL-3.0, as Jellyfin plugins usually are)
  ```
- **Releases:** a tag such as `v1.0.0.0` triggers a GitHub Release with the zip, and `manifest.json` gets the new version with checksum and changelog.
- You add `https://raw.githubusercontent.com/<you>/jellyfin-plugin-previewclips/main/manifest.json` under **Dashboard → Plugins → Repositories**, and updates then appear in Jellyfin like any other plugin. This needs a **public** repo, or a private repo with manual zip installs instead.
- **C: drive kept clean:**
  - .NET 10 SDK installed to `D:\Dev\.dotnet` with Microsoft's `dotnet-install.ps1`, without touching Program Files.
  - `NUGET_PACKAGES=D:\Dev\.nuget\packages` and `DOTNET_CLI_HOME` on D:.
  - Build output inside the repo.
  - The analysis cache uses the plugin data folder, which is already on D: through your junction.
  - Temporary encodes are written next to the movie on I: and renamed there, never on C:.

---

## 8. Shared folder: options (your decision)
1. **Split it into 23 folders**, one per film, each with its existing files plus its `.trickplay` folder. This is how Jellyfin wants movies stored and makes every feature work. It needs your OK. I'd write a reviewable script with a dry run first. Check first: if qBittorrent seeds from that folder, moving breaks seeding.
2. **Skip them for now.** They show as "Shared folder" in the list. Zero risk.
3. **Experimental:** the plugin registers the clip as a trailer item in Jellyfin's database for mixed-folder movies. This uses internal APIs, so it may break on Jellyfin updates. Phase 5 at the earliest.

---

## 8a. Findings from the Phase 1 test (3 movies)
| Movie | Source | Quick plan | Full analysis (audio) | Render | Clip |
|---|---|---|---|---|---|
| Film A | H.264 1080p | 1 s | +65 s | 6–11 s | 3.3–7.3 MB |
| Film B | HEVC 4K HDR10/DV | 0.6 s | +235 s (lossless audio track) | 26–27 s | 3.8–5.0 MB |
| Film C | HEVC 4K SDR | 1 s | +55 s | 16 s | 6.3–7.2 MB |

- **Keyframes:** scanning packets reads the whole file (25 GB for Film B, many minutes). Jellyfin's MKV-cue reader failed on that file. Jellyfin already stores keyframes per item, so the plugin uses `IKeyframeManager.GetKeyframeData` and reads no files at all.
- **Two analysis tiers:**
  - *Quick* (trickplay + keyframes, about 1 s): used for the instant plan and the editor.
  - *Full* (adds audio loudness, 1–4 min, cached by file size and mtime): computed by the scheduled task in the background.
- **HDR tone-mapping** (`tonemapx` bt2390) looks natural on the DV/HDR10 source.
- **To do:** some WEB sources have black bars baked into the picture (Film C, an IMAX WEB release). Add `cropdetect` on a few frames and crop before scaling.
- **Editor UX:** the timeline opens zoomed to the spoiler-safe part, because on a full 2-hour timeline a 7.5 s segment is a hairline. Zoom steps go whole film → safe part → 2× / 4× / 8×.

- **Don't trust `TrickplayInfos.ThumbnailCount`:** for 10 of 63 movies Jellyfin stored the number of tile *sheets* (e.g. 8) instead of thumbnails (≈780). Always count from the sheets on disk.

## 8b. Editor decisions after user review (2026-12-13)
- **Segments are fixed-length markers:** 3 × 10 s by default, 8 at most. Dragging only moves a marker. Clicking the filmstrip moves the selected one there. Changing one segment's length is an advanced option on its card.
- **Large stage on top, timeline below.** The stage shows the selected segment:
  - a sharp frame;
  - a 6-frame context strip (just before / 4 inside / just after);
  - **Play this moment**, which plays the real footage with sound;
  - a second tab with the finished clip.
- **Near-instant by design:**
  - The trickplay frame shows immediately, then a sharp frame (≈0.5 s, hardware decode) replaces it.
  - When the editor opens, and right after every edit, every segment's frames and 540p moment preview are prepared in the background (≈3 s each). Selecting then takes ≈25 ms and play starts in under 100 ms.
  - New API endpoints: `GET /PreviewClips/Movies/{id}/Frame?t=` and `GET /PreviewClips/Movies/{id}/Moment?start=&length=`, both cached. Jellyfin's own HLS transcoding is an alternative for Moment.
- **Plain-language panel:**
  - An on/off switch: "Make a preview clip for this movie".
  - A status line: "picked automatically" / "adjusted by hand · Back to automatic". Custom is a state, not a mode to choose.
  - Steppers labelled "3 × 10 s each". The zone legend is dropped; the timeline labels the zones itself.
- **Liveliness weights:** pace first, at 65 % (cuts 35 % + motion 30 %), then sound 25 % and colour 10 %. When choosing between candidate moments, sound counts 25 %. The minimum gap scales with the film so segments spread out.

## 8c. Library flow (agreed 2026-12-13)
1. **Settings tab:** choose libraries (only checked ones are covered), style (Lively / Balanced / Calm), clip shape, spoiler safety, quality.
2. **Planning is automatic and cheap.** The scheduled task (nightly + after library scans) plans every movie in the checked libraries: trickplay + keyframes ≈1 s, then finalist sound ≈5 s. It renders nothing until the first **Start**.
3. **Movies tab = one list.** Hovering (or tapping) a title shows a card with its segments as trickplay frames, instant, plus **Skip**, **Edit** and play-a-segment. There is no per-movie Approve: looking without changing anything counts as fine.
4. **One Start button** renders everything not skipped. The list then shows the batch: *Working on now* (with progress) at the top, then *Up next*, *Done*, and *Needs attention* (no trickplay, shared folder, errors). Finished movies slide down into Done.
5. The work runs as a Jellyfin task, so it continues if the page is closed and the list rebuilds from server state when reopened.
6. **After the first batch,** new or replaced movies are planned and rendered automatically (setting: *Render new movies automatically*, default on).
7. **Edit** opens the per-movie editor (section 6).

## 8d. Priorities (agreed 2026-12-13)
The product is the **scheduled task**: pick a library, run it, and it finds the liveliest (pace-first) moments and renders clips with no review needed. The Movies list (hover, Skip, Start) and the per-movie editor are optional extras for people who want to look or adjust.
Build order: **Phase 2** = Settings + scheduled task end to end. **Phase 3** = Movies list. **Phase 4** = editor.

## 9. Phases
| Phase | Delivers | Your checkpoint |
|---|---|---|
| **0. Scaffold** | .NET 10 SDK on D:, repo, git, GitHub, build.ps1, CI, empty plugin that loads | Approve the GitHub repo name and visibility |
| **1. Engine** | Analysis (trickplay / keyframes / loudness / segments), planner, renderer, CLI tool | **3 test movies** rendered to a folder on D: (not I:). You watch them and tune defaults |
| **2. Plugin + task** | Settings tab, Movies tab, scheduled task, API, writes `-trailer.mp4`, refresh | **Install on the server** (needs a restart, which I'll ask about first), then run it on the same 3 movies and check the Media Bar plays them |
| **3. Editor** | Trickplay timeline, drag segments, overrides, render now | Review the UX |
| **4. Polish** | Source-change and orphan handling hardened, NVENC option, "official trailer first" option, detail-page button (via your File Transformation plugin), v1.0 release + manifest | Run on all ~40 movies |
| 5. Later | shared-folder option 3, TheIntroDB credits fallback, TV/anime? | — |
