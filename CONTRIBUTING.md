# Contributing

Thanks for helping! Bug reports with a log and an `ffprobe` of the movie are the most useful thing you can send.

## Project layout
| Path | What |
|---|---|
| `src/Jellyfin.Plugin.PreviewClips.Core` | Analysis, planning and rendering. No Jellyfin references, so it is testable on its own. |
| `src/Jellyfin.Plugin.PreviewClips` | The Jellyfin plugin: settings, scheduled task, API, dashboard pages. |
| `tests/` | xUnit tests for the planner. |
| `tools/PreviewClips.Cli` | `previewclips <movie>`: plan and render a clip outside Jellyfin, for testing. |
| `tools/*.ps1` | Test runs (`run-test-movies`, `compare-tiers`), prototype data, asset rendering. |
| `docs/DESIGN.md` | Design decisions. Read before larger changes. |
| `assets/` | Logo sources (SVG) and rendered PNGs (`tools/render-assets.ps1`). |

## Build and test
```powershell
. .\env.ps1
dotnet test
.\build.ps1
```

## Ground rules
- Never move, rename or modify a user's media. The only files we create are `-trailer.mp4` clips, and we only delete clips we tagged.
- Keep the scheduled task gentle: low process priority, one render at a time by default.
- New planner behaviour needs a test in `SegmentPlannerTests`.
