# Changelog

Versions are `major.minor.patch.build` (Jellyfin plugin format). Each `## x.y.z.w` section becomes the release notes and the manifest changelog.

## 0.2.0.1 (2026-12-13)
- Movies page: movies left queued after Stop or a restart show as paused with a Start button, instead of looking stuck on "Making preview clips".

## 0.2.0.0 (2026-12-13)
- Changing resolution or quality now offers to re-make existing clips (old clips keep playing until replaced).
- 4K (2160p) output option; never upscales.
- Removes black bars above and below the picture; never cuts into films that change aspect ratio, side bars are kept.
- Uses the NVIDIA GPU (NVENC) when Jellyfin's transcoding does; falls back to the CPU.
- Own entry under Plugins in the dashboard sidebar.

## 0.1.0.0 (2026-12-13)
First beta.
- Scheduled task "Make preview clips": picks spoiler-safe moments from trickplay images, keyframes and sound, then renders a small H.264/AAC `-trailer.mp4` next to each movie. Runs nightly; new movies get clips automatically after the first Start.
- Settings page: libraries, clip length and moments, spoiler limit, intros/credits, resolution and quality, with a size estimate.
- Movies page: what is ready, rendering, done, skipped or needs attention, with live progress, Skip and Stop.
- Per-movie editor: move segments on a trickplay timeline, play moments with sound, change length, switch a movie off, Save & render.
- Safe file handling: renders to a hidden temp file and moves it into place; only ever deletes clips it made itself.
