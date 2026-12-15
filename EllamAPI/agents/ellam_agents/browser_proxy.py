"""Bounded CONNECT proxy that pins the checked public address per request.

No HTTP headers, traffic, credentials or URLs are logged. This is intentionally
restricted to the Divar login browser; it is not a general forward proxy.
"""
from __future__ import annotations

import base64
import hmac
import select
import socket
import socketserver
import threading
import time

from .crawler import _public_addresses

_MAX_HEADER = 8192
_MAX_TUNNEL_SECONDS = 180
_MAX_IDLE_SECONDS = 30
CAPTCHA_HOSTS = frozenset({'widget.arcaptcha.ir', 'widget.arcaptcha.net', 'widget.arcaptcha.co', 'api.arcaptcha.ir'})


def _allowed_host(host: str, manual_captcha: bool = False) -> bool:
    host = host.lower().rstrip(".")
    # Divar serves the application bundles from this CDN. Keep the exception
    # exact; browser routing further limits it to static resource types.
    return host == "divar.ir" or host.endswith(".divar.ir") or host in {"s100.divarcdn.com", "map.divarcdn.com"} or (manual_captcha and host in CAPTCHA_HOSTS)


def _parse_connect(header: bytes, credential: bytes, manual_captcha: bool = False) -> str:
    if len(header) > _MAX_HEADER or b"\x00" in header:
        raise ValueError("bad header")
    lines = header.split(b"\r\n")
    request = lines[0].split(b" ")
    if len(request) != 3 or request[0] != b"CONNECT" or request[2] not in (b"HTTP/1.1", b"HTTP/1.0"):
        raise ValueError("bad method")
    try:
        target = request[1].decode("ascii")
        host, port = target.rsplit(":", 1)
    except (ValueError, UnicodeError) as exc:
        raise ValueError("bad target") from exc
    if port != "443" or not _allowed_host(host, manual_captcha) or not all(c.isascii() and (c.isalnum() or c in ".-") for c in host):
        raise ValueError("bad host")
    auth = []
    for line in lines[1:]:
        if not line:
            continue
        if b":" not in line or line[:1] in (b" ", b"\t"):
            raise ValueError("bad header")
        name, value = line.split(b":", 1)
        if name.lower() == b"proxy-authorization":
            auth.append(value.strip())
    expected = b"Basic " + base64.b64encode(credential)
    if len(auth) != 1 or not hmac.compare_digest(auth[0], expected):
        raise PermissionError("bad authentication")
    return host.lower().rstrip(".")


class _Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = False
    daemon_threads = True
    # Chromium opens asset connections in bursts; socketserver's default
    # backlog of five drops connections before the bounded handler sees them.
    request_queue_size = 128

    def __init__(self, credential: bytes, manual_captcha: bool = False):
        self.credential = credential
        self.manual_captcha = manual_captcha
        # Chromium preconnects multiple long-lived HTTP/2 tunnels. A limit of
        # 12 exhausts the pool while the initial app bundles are loading.
        # Keep a finite process-wide limit while allowing normal page startup.
        self.slots = threading.BoundedSemaphore(64)
        super().__init__(("127.0.0.1", 0), _Handler)


class _Handler(socketserver.BaseRequestHandler):
    def handle(self) -> None:
        if not self.server.slots.acquire(blocking=False):
            return
        try:
            self._handle()
        except PermissionError:
            try:
                self.request.sendall(b'HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm="Ellam"\r\nConnection: close\r\n\r\n')
            except OSError:
                pass
        except (OSError, ValueError):
            # Never include URL, request bytes, authentication or exceptions.
            try:
                self.request.sendall(b"HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n")
            except OSError:
                pass
        finally:
            self.server.slots.release()

    def _handle(self) -> None:
        self.request.settimeout(10)
        data = bytearray()
        while b"\r\n\r\n" not in data:
            chunk = self.request.recv(min(1024, _MAX_HEADER + 1 - len(data)))
            if not chunk:
                raise ValueError("incomplete header")
            data.extend(chunk)
            if len(data) > _MAX_HEADER:
                raise ValueError("large header")
        header, remainder = bytes(data).split(b"\r\n\r\n", 1)
        if remainder:
            # Reject pipelining; never forward unvalidated extra bytes.
            raise ValueError("unexpected data")
        host = _parse_connect(header, self.server.credential, self.server.manual_captcha)
        addresses = _public_addresses(host)
        # Numeric IP ensures no second DNS lookup between validation and connect.
        upstream = socket.create_connection((addresses[0], 443), timeout=10)
        with upstream:
            self.request.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            self.request.setblocking(False)
            upstream.setblocking(False)
            deadline = time.monotonic() + _MAX_TUNNEL_SECONDS
            while time.monotonic() < deadline:
                readable, _, exceptional = select.select([self.request, upstream], [], [self.request, upstream], _MAX_IDLE_SECONDS)
                if exceptional or not readable:
                    break
                for source in readable:
                    chunk = source.recv(65536)
                    if not chunk:
                        return
                    destination = upstream if source is self.request else self.request
                    destination.setblocking(True)
                    destination.settimeout(10)
                    try:
                        destination.sendall(chunk)
                    finally:
                        destination.setblocking(False)


class BrowserProxy:
    def __init__(self, credential: bytes, manual_captcha: bool = False):
        self._server = _Server(credential, manual_captcha)
        self.port = self._server.server_address[1]
        self._thread = threading.Thread(target=self._server.serve_forever, daemon=True)

    def __enter__(self):
        self._thread.start()
        return self

    def __exit__(self, *args):
        self._server.shutdown()
        self._server.server_close()
        self._thread.join(timeout=3)
