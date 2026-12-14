# Changelog

Versions are `major.minor.patch.build` (Jellyfin plugin format). Each `## x.y.z.w` section becomes the release notes and the manifest changelog.

## 0.2.0.3 (2026-12-14)

- New setting: audio language for clips. The default is each film's original language, worked out from Jellyfin's metadata (the original title's script, else the production countries; same original and English title plus an English-speaking country means English), falling back to English, then the file's default track. You can also pick one language for all clips, or keep each file's default. Changing it re-makes only the clips whose audio changes. The editor shows which audio a clip uses.
- New: Delete all preview clips (Settings). Removes only files the plugin made and turns automatic clips off until Start is pressed again.
- Editor: the Sound button shows as unavailable when there is no sound line, and the hint says why.

## 0.2.0.2 (2026-12-14)

- Editor previews start much faster: on NVIDIA servers frames are decoded and scaled on the card (about 3 s instead of 10+ s for a 4K HDR moment). Abandoned previews stop at once, and a cancelled preview no longer fails the next try.
- Save & render switches to the Finished clip tab and shows a progress ring with phase, percentage, time left and the quality being made; the new clip plays when it's done.
- Click a frame under the editor's picture to start the segment there; the end frames move it 10 s.
- Black bars at the sides of narrow films are removed too, and DVD rips with non-square pixels keep their shape.
- Settings, Movies and the editor share the same header, tabs and width.
- Movies page: thumbnails no longer show as white boxes, and the time left no longer counts time the batch was stopped.
- Fixed the doubled picture and doubled text in the editor while a preview loads; no picture-in-picture button on the clip player.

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
