"""Local server for the editor prototype (dev only).

Serves docs/prototype and stands in for the two plugin API calls the stage uses:
  GET /api/frame?t=SECONDS              -> sharp JPEG frame (960 px wide) from the movie
  GET /api/moment?start=S&length=L      -> short 540p H.264/AAC MP4 of that moment (draft quality)
Results are cached in memory. Uses Jellyfin's bundled ffmpeg.

  python -I tools/prototype-server.py --movie "<movie file>" [--hdr] [--port 8765]
"""
import argparse
import functools
import http.server
import subprocess
import tempfile
import os
import threading
import urllib.parse

FFMPEG = r"C:\Program Files\Jellyfin\Server\ffmpeg.exe"
TONEMAP = ("setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,"
           "tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p,")


def run(args, hw=True):
    """Runs ffmpeg with NVIDIA/Intel/AMD decode when available, falling back to CPU."""
    flags = getattr(subprocess, "BELOW_NORMAL_PRIORITY_CLASS", 0)
    if hw:
        r = subprocess.run([args[0], "-hwaccel", "auto"] + args[1:], capture_output=True, timeout=120, creationflags=flags)
        if r.returncode == 0 and (r.stdout or "-f" not in args):
            return r
    return subprocess.run(args, capture_output=True, timeout=120, creationflags=flags)


class Handler(http.server.SimpleHTTPRequestHandler):
    movie = ""
    hdr = False
    cache = {}
    lock = threading.Lock()

    def do_GET(self):
        url = urllib.parse.urlparse(self.path)
        q = {k: v[0] for k, v in urllib.parse.parse_qs(url.query).items()}
        try:
            if url.path == "/api/frame":
                return self.send_bytes(self.frame(float(q["t"])), "image/jpeg")
            if url.path == "/api/moment":
                return self.send_bytes(self.moment(float(q["start"]), float(q["length"])), "video/mp4")
        except Exception as e:  # noqa: BLE001 - dev tool, report and carry on
            self.send_error(500, str(e)[:200])
            return None
        return super().do_GET()

    def send_bytes(self, data, mime):
        self.send_response(200)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "max-age=3600")
        self.end_headers()
        self.wfile.write(data)

    def frame(self, t):
        key = ("f", round(t, 1))
        if key not in self.cache:
            vf = (TONEMAP if self.hdr else "") + "scale=960:-2"
            r = run([FFMPEG, "-v", "error", "-ss", f"{t:.2f}", "-i", self.movie, "-frames:v", "1",
                     "-vf", vf, "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "3", "-"])
            if r.returncode or not r.stdout:
                raise RuntimeError(r.stderr.decode(errors="replace")[-300:])
            self.cache[key] = r.stdout
        return self.cache[key]

    def moment(self, start, length):
        key = ("m", round(start, 1), round(length, 1))
        with self.lock:  # one encode at a time
            if key not in self.cache:
                vf = (TONEMAP if self.hdr else "") + "scale=-2:540,format=yuv420p"
                fd, out = tempfile.mkstemp(suffix=".mp4")
                os.close(fd)
                try:
                    r = run([FFMPEG, "-v", "error", "-y", "-ss", f"{start:.2f}", "-t", f"{length:.2f}", "-i", self.movie,
                             "-map", "0:v:0", "-map", "0:a:0?", "-vf", vf, "-c:v", "libx264", "-preset", "ultrafast",
                             "-crf", "26", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart", out])
                    if r.returncode:
                        raise RuntimeError(r.stderr.decode(errors="replace")[-300:])
                    with open(out, "rb") as f:
                        self.cache[key] = f.read()
                finally:
                    os.remove(out)
        return self.cache[key]

    def log_message(self, fmt, *args):
        if "/api/" in (args[0] if args else ""):
            super().log_message(fmt, *args)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--movie", required=True)
    ap.add_argument("--hdr", action="store_true")
    ap.add_argument("--port", type=int, default=8765)
    a = ap.parse_args()
    Handler.movie, Handler.hdr = a.movie, a.hdr
    root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "docs", "prototype")
    srv = http.server.ThreadingHTTPServer(("127.0.0.1", a.port), functools.partial(Handler, directory=root))
    print(f"Prototype on http://127.0.0.1:{a.port}/editor.html  (movie: {a.movie})", flush=True)
    srv.serve_forever()


if __name__ == "__main__":
    main()
