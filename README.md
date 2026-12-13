# Preview Clips for Jellyfin

Makes short **preview clips (local trailers)** from the movies already in your Jellyfin library, so trailer players such as the [Media Bar](https://github.com/IAmParadox27/jellyfin-plugin-media-bar) play your own footage instead of YouTube trailers.

> Status: **early development (0.1)**. The settings page exists, and clip generation is being built. The design is in [docs/DESIGN.md](docs/DESIGN.md).

## Features (planned for 1.0)
- **Global settings:** clip length, number of segments, where to sample (skip the opening, spoiler limit, skip credits), resolution, quality, libraries.
- **Automatic, spoiler-safe segment choice** from trickplay frames, scene-cut density, audio loudness, chapters and intro/credits media segments.
- **Per-movie editor** with a trickplay timeline: see the chosen segments, drag them, change the length, or exclude the movie, then render once you're happy.
- **Scheduled task** that makes clips for new movies and re-makes them when a file is replaced or upgraded.
- **Output:** H.264/AAC MP4 (`<movie>-trailer.mp4` next to the movie) that browsers direct-play, about 4 MB for 30 s at 720p, rendered with Jellyfin's bundled ffmpeg.

## Requirements
- Jellyfin **12.2** or newer (targetAbi 12.2.0.0).
- Each movie in **its own folder**. Jellyfin ignores local trailers for movies that share a folder with other movies.

## Install
### From the plugin repository (recommended)
1. Dashboard → Plugins → Repositories → **+**
2. URL: `https://raw.githubusercontent.com/<owner>/jellyfin-plugin-previewclips/main/manifest.json`
3. Catalog → **Preview Clips** → Install, then restart Jellyfin.

### Manually
Unzip a release into `<Jellyfin data>\plugins\Preview Clips_<version>\` and restart Jellyfin.

## Development
Everything (SDK, NuGet cache, build output) lives on the repo's drive. Nothing is installed system-wide.

```powershell
. .\env.ps1          # use the .NET 10 SDK in ..\.dotnet and the NuGet cache in ..\.nuget
.\build.ps1          # → artifacts\dist\preview-clips_<version>.zip
```

First-time SDK setup (installs into `..\.dotnet`):
```powershell
& ..\.tools\dotnet-install.ps1 -Channel 10.0 -InstallDir ..\.dotnet -NoPath
```

### Releasing
1. Bump `AssemblyVersion` in the csproj and add a `## x.y.z.w` section to `CHANGELOG.md`.
2. `git tag vX.Y.Z.W && git push --tags`
3. CI builds the zip, creates the GitHub release and updates `manifest.json` on `main`.

## License
GPL-3.0. See [LICENSE](LICENSE).
