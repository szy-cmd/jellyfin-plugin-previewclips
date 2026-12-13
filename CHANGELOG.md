# Changelog

Versions are `major.minor.patch.build` (Jellyfin plugin format). Each `## x.y.z.w` section becomes the release notes and the manifest changelog.

## 0.1.0.0 (unreleased)
- Project scaffold: plugin loads in Jellyfin 12.2, global settings page, build script, CI and release workflow.
- Clip engine (Core library): trickplay visual analysis, keyframe cut density, audio loudness, spoiler-safe zone planner, H.264/AAC renderer with HDR tone-mapping, fades and loudness normalisation.
- `previewclips` CLI test tool and planner unit tests.
- Per-movie editor prototype (`docs/prototype`) using real trickplay tiles.
