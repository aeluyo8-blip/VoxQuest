#!/usr/bin/env python3
"""零依赖多线程启动《原神》16:9 对话模拟器 + 剧本审阅/试听台。
支持 HTTP Range (206 Partial Content)、显式 .wav/.opus/.json MIME 类型与目录白名单。
"""
import http.server
import os
import re
import sys
import webbrowser
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PORT = 18765
ALLOWED_PREFIXES = (
    "/tools/genshin_simulator/",
    "/workspace/audition/",
    "/workspace/build_10283/",
    "/workspace/chapter_10283_full_script.json",
)
RANGE_RE = re.compile(r"^bytes=(\d*)-(\d*)$")


class Handler(http.server.SimpleHTTPRequestHandler):
    extensions_map = {
        **http.server.SimpleHTTPRequestHandler.extensions_map,
        ".wav": "audio/wav",
        ".opus": "audio/ogg; codecs=opus",
        ".ogg": "audio/ogg",
        ".json": "application/json; charset=utf-8",
        ".html": "text/html; charset=utf-8",
    }

    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=str(ROOT), **kwargs)

    def _is_allowed_path(self) -> bool:
        clean = self.path.split("?", 1)[0].split("#", 1)[0]
        if clean == "/":
            return True
        if ".." in clean:
            return False
        return any(clean == p or clean.startswith(p) for p in ALLOWED_PREFIXES)

    def end_headers(self):
        clean = self.path.split("?", 1)[0].lower()
        if clean.endswith((".json", ".html")):
            self.send_header("Cache-Control", "no-store")
        self.send_header("Accept-Ranges", "bytes")
        super().end_headers()

    def do_GET(self):
        if not self._is_allowed_path():
            self.send_error(403, "Forbidden")
            return
        range_header = self.headers.get("Range")
        if not range_header:
            super().do_GET()
            return

        path = self.translate_path(self.path)
        if not os.path.isfile(path):
            self.send_error(404, "File not found")
            return

        m = RANGE_RE.match(range_header.strip())
        if not m:
            self.send_error(416, "Requested Range Not Satisfiable")
            return

        file_size = os.path.getsize(path)
        start_s, end_s = m.groups()
        if start_s == "" and end_s == "":
            self.send_error(416, "Requested Range Not Satisfiable")
            return
        if start_s == "":
            length = int(end_s)
            start = max(0, file_size - length)
            end = file_size - 1
        else:
            start = int(start_s)
            end = int(end_s) if end_s else file_size - 1
            end = min(end, file_size - 1)

        if start >= file_size or start > end:
            self.send_response(416)
            self.send_header("Content-Range", f"bytes */{file_size}")
            self.end_headers()
            return

        content_len = end - start + 1
        ctype = self.guess_type(path)
        self.send_response(206)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Range", f"bytes {start}-{end}/{file_size}")
        self.send_header("Content-Length", str(content_len))
        self.end_headers()

        with open(path, "rb") as f:
            f.seek(start)
            remaining = content_len
            while remaining > 0:
                chunk = f.read(min(65536, remaining))
                if not chunk:
                    break
                self.wfile.write(chunk)
                remaining -= len(chunk)


class ReusableThreadingServer(http.server.ThreadingHTTPServer):
    allow_reuse_address = True


if __name__ == "__main__":
    url = f"http://127.0.0.1:{PORT}/tools/genshin_simulator/index.html"
    print(f"[Genshin Simulator] 多线程服务启动 -> {url}")
    print("按 Ctrl+C 停止服务。")
    if "--no-open" not in sys.argv:
        webbrowser.open(url)
    with ReusableThreadingServer(("127.0.0.1", PORT), Handler) as httpd:
        httpd.serve_forever()
