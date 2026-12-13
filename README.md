<p align="center">
  <img src="assets/logo.png" alt="Preview Clips" width="640">
</p>

<p align="center">
  <b>Local trailers from your own films.</b><br>
  A Jellyfin plugin that cuts short, spoiler-safe preview clips from the movies already in your library,
  so trailer players such as the <a href="https://github.com/IAmParadox27/jellyfin-plugin-media-bar">Media Bar</a> show your own footage instead of YouTube trailers.
</p>

<p align="center">
  <img alt="Jellyfin 12.2+" src="https://img.shields.io/badge/Jellyfin-12.2%2B-AA5CC3">
  <img alt="Status" src="https://img.shields.io/badge/status-beta-yellow">
  <img alt="License" src="https://img.shields.io/badge/license-GPL--3.0-blue">
</p>

---

## How it works
> **Status:** beta (0.1). Tested on a real library of about 60 films; expect rough edges.

1. **Pick your libraries** in the plugin settings.
2. **Run the scheduled task** (or just wait for the nightly run). For every movie it:
   - reads the **trickplay images** Jellyfin already made and the stored **keyframes** to find the liveliest moments (scene cuts and motion count most), in about a second per movie;
   - measures the **sound** of only the best ~18 candidate moments (a few seconds, not a full read of the file);
   - stays **spoiler-safe**: skips the opening, the intro, the credits and everything after ~45 % of the film;
   - renders **3 × 10 s** segments with short fades into one small MP4 (≈5 MB at 720p) next to the movie, as `<movie>-trailer.mp4`.
3. **That's it.** New or replaced movies get clips automatically.

Want control? The **Movies** page shows every movie's picked moments on hover, and an **editor** lets you move segments on a trickplay timeline, change the length or switch a movie off. Both are optional.

## Screenshots
<sub>Titles and artwork are hidden in these pictures.</sub>

| Movies | Rendering |
|---|---|
| <img src="docs/screenshots/movies.png" alt="Movies page"> | <img src="docs/screenshots/rendering.png" alt="Rendering progress"> |

| Editor | Timeline |
|---|---|
| <img src="docs/screenshots/editor.png" alt="Per-movie editor"> | <img src="docs/screenshots/timeline.png" alt="Trickplay timeline with segments"> |

<img src="docs/screenshots/settings.png" alt="Settings" width="49%">

## Features
- Pace-first moment picking (scene cuts, motion, sound, colour)
- Respects Jellyfin's intro and outro media segments and chapter names
- HDR/Dolby Vision sources tone-mapped to SDR; never upscales
- H.264/AAC with fast start, so every browser and TV client direct-plays it
- Only ever deletes clips it made itself (tagged in the file's metadata)
- Gentle on the server: low process priority, one render at a time

## Requirements
- Jellyfin **12.2** or newer
- **Trickplay images** enabled for the library (Library → Manage → Trickplay)
- Each movie in **its own folder**. Jellyfin ignores local trailers for movies that share a folder with other movies.

## Install
### From the plugin repository (recommended)
1. Dashboard → Plugins → Repositories → **+**
2. URL: `https://raw.githubusercontent.com/szy-cmd/jellyfin-plugin-previewclips/main/manifest.json`
3. Catalog → **Preview Clips** → Install, then restart Jellyfin.

### Manually
Unzip a release into `<Jellyfin data>/plugins/Preview Clips_<version>/` and restart Jellyfin.

## FAQ
**Does it change my movie files?** No. It only adds a `-trailer.mp4` next to each movie and never touches anything else.

**How much space does it use?** About 5 MB per movie at 720p (30 s), so 1,000 movies ≈ 5 GB. Lower the quality setting to halve it.

**Will it spoil the film?** By default it never looks past 45 % of the runtime and skips the credits. You can lower the limit.

## Development
Everything (SDK, NuGet cache, build output) stays in the repo's drive; nothing is installed system-wide.

```powershell
. .\env.ps1     # .NET 10 SDK from ..\.dotnet, NuGet cache in ..\.nuget
dotnet test
.\build.ps1     # → artifacts\dist\preview-clips_<version>.zip
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for the project layout, and [docs/DESIGN.md](docs/DESIGN.md) for the design.

### Releasing
1. Bump `AssemblyVersion` in the csproj and add a section to `CHANGELOG.md`.
2. `git tag vX.Y.Z.W && git push --tags`
3. CI builds the zip, creates the GitHub release and updates `manifest.json`.

## License
GPL-3.0. See [LICENSE](LICENSE).
