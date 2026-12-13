"""Builds data for the Movies-list prototype from a COPY of jellyfin.db.

Plans every movie (quick tier: trickplay + keyframes), crops the trickplay frame of each picked
moment and a small poster, and writes docs/prototype/movies-data.js plus docs/prototype/media/movies/.
Both outputs are git-ignored: they contain your library's titles.

    python -I tools/make-movies-prototype.py --db test-output/jellyfin-copy.db
"""
import argparse, json, os, sqlite3, subprocess, sys, time
from collections import Counter

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CLI = os.path.join(REPO, "tools", "PreviewClips.Cli", "bin", "Release", "net10.0", "previewclips.exe")
FFMPEG = r"C:\Program Files\Jellyfin\Server\ffmpeg.exe"
OUT_JS = os.path.join(REPO, "docs", "prototype", "movies-data.js")
MEDIA = os.path.join(REPO, "docs", "prototype", "media", "movies")
PLANS = os.path.join(REPO, "test-output", "library")


def bar(i, n, label, t0):
    done = i / n
    eta = (time.time() - t0) / i * (n - i) if i else 0
    sys.stdout.write(f"\r[{'#' * int(done * 30):<30}] {i}/{n}  {time.time() - t0:4.0f}s elapsed, ~{eta:3.0f}s left  {label[:40]:<40}")
    sys.stdout.flush()


def ff(args):
    subprocess.run([FFMPEG, "-hide_banner", "-loglevel", "error", "-y", *args], check=True)


def tile(movie_path, tp, t, dest):
    """Crops the trickplay thumbnail that covers time t (seconds)."""
    folder = os.path.join(os.path.splitext(movie_path)[0] + ".trickplay", f"{tp['w']} - {tp['cols']}x{tp['rows']}")
    # Don't trust ThumbnailCount: for some items Jellyfin stores the number of sheets there.
    # The sheets on disk are the truth; clamp to the last one that exists.
    idx = int(t * 1000 // tp["interval"])
    per = tp["cols"] * tp["rows"]
    sheets = sorted(int(f[:-4]) for f in os.listdir(folder) if f[:-4].isdigit())
    if idx // per > sheets[-1]:
        idx = sheets[-1] * per + per - 1
    sheet = os.path.join(folder, f"{idx // per}.jpg")
    x, y = (idx % per) % tp["cols"] * tp["w"], (idx % per) // tp["cols"] * tp["h"]
    ff(["-i", sheet, "-vf", f"crop={tp['w']}:{tp['h']}:{x}:{y}", "-q:v", "4", dest])


STAMP = str(int(time.time()))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", required=True)
    a = ap.parse_args()
    c = sqlite3.connect(a.db)
    rows = c.execute("""
        select b.Id, b.Name, b.ProductionYear, b.Path, b.RunTimeTicks,
               (select Path from BaseItemImageInfos i where i.ItemId = b.Id and i.ImageType = 0 limit 1),
               t.Width, t.Height, t.TileWidth, t.TileHeight, t.ThumbnailCount, t.Interval
        from BaseItems b left join TrickplayInfos t on t.ItemId = b.Id
        where b.Type like '%Movies.Movie' and b.Path is not null
        order by b.SortName""").fetchall()
    folders = Counter(os.path.dirname(r[3]) for r in rows)
    os.makedirs(MEDIA, exist_ok=True)
    os.makedirs(PLANS, exist_ok=True)

    movies, t0 = [], time.time()
    for i, (mid, name, year, path, ticks, poster, w, h, cols, rws, count, interval) in enumerate(rows, 1):
        bar(i - 1, len(rows), name, t0)
        m = {"id": mid, "title": name, "year": year, "runtime": round((ticks or 0) / 1e7), "segments": [], "status": "planned"}
        d = os.path.join(MEDIA, mid)
        os.makedirs(d, exist_ok=True)
        if poster and os.path.exists(poster):
            ff(["-i", poster, "-vf", "scale=120:-2", "-q:v", "5", os.path.join(d, "poster.jpg")])
            m["poster"] = f"media/movies/{mid}/poster.jpg?v={STAMP}"
        if folders[os.path.dirname(path)] > 1:
            m["status"], m["reason"] = "attention", "Shares a folder with other movies, so Jellyfin ignores trailers for it."
        elif not w or not os.path.exists(path):
            m["status"], m["reason"] = "attention", "No trickplay images yet. Waiting for Jellyfin to make them."
        else:
            tp = {"w": w, "h": h, "cols": cols, "rows": rws, "count": count, "interval": interval}
            r = subprocess.run([CLI, path, "--out", PLANS, "--db", a.db, "--item", mid, "--quick", "--plan-only"], capture_output=True, text=True)
            plan_file = os.path.join(PLANS, os.path.splitext(os.path.basename(path))[0] + ".quick.plan.json")
            if r.returncode or not os.path.exists(plan_file):
                m["status"], m["reason"] = "attention", "Could not analyse this file."
            else:
                plan = json.load(open(plan_file, encoding="utf-8"))
                for k, s in enumerate(plan["Segments"]):
                    start = s["Start"]
                    frames = []
                    for j, off in enumerate((0, s["Length"] / 2, s["Length"] - 0.5)):
                        f = os.path.join(d, f"s{k}_{j}.jpg")
                        tile(path, tp, start + off, f)
                        frames.append(f"media/movies/{mid}/s{k}_{j}.jpg?v={STAMP}")
                    m["segments"].append({"start": start, "length": s["Length"], "score": s.get("Score", 0), "frames": frames})
        movies.append(m)
    bar(len(rows), len(rows), "done", t0)
    print()
    with open(OUT_JS, "w", encoding="utf-8") as h:
        h.write("// Generated by tools/make-movies-prototype.py. Git-ignored (contains library titles).\n")
        h.write("window.PC_MOVIES = " + json.dumps(movies, ensure_ascii=False, indent=1) + ";\n")
    st = Counter(m["status"] for m in movies)
    print(f"{len(movies)} movies: {dict(st)} -> {OUT_JS}")


if __name__ == "__main__":
    main()
