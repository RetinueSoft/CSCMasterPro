"""Serves the built Flutter web app (frontend/cscpro_app/build/web) on http://localhost:8080
with no-cache headers, so a browser refresh always shows the latest build.

    python tools/serve-web.py
"""
import functools
import http.server
import os
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "frontend", "cscpro_app", "build", "web")
PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8080


class NoCacheHandler(http.server.SimpleHTTPRequestHandler):
    def end_headers(self):
        # Always ask the server again: an old main.dart.js must never be reused.
        self.send_header("Cache-Control", "no-cache, no-store, must-revalidate")
        self.send_header("Pragma", "no-cache")
        self.send_header("Expires", "0")
        super().end_headers()


if __name__ == "__main__":
    handler = functools.partial(NoCacheHandler, directory=os.path.abspath(ROOT))
    with http.server.ThreadingHTTPServer(("127.0.0.1", PORT), handler) as server:
        print(f"Serving {os.path.abspath(ROOT)} on http://localhost:{PORT} (no-cache)")
        server.serve_forever()
