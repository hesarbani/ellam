"""Single-page HTTPS fetch with explicit policy and no persistence or messaging."""
from __future__ import annotations

import http.client
from .retry_after import retry_seconds
import gzip
import io
import ipaddress
import re
import socket
import ssl
import zlib
from email.message import Message
from urllib.parse import quote, unquote, urlparse, urlsplit, urlunparse, urlunsplit

MAX_BYTES = 1_000_000
MAX_HTML_BYTES = 5_000_000
USER_AGENT = "EllamResearchBot/1.0"
_NAT64_NETWORKS = (ipaddress.ip_network("64:ff9b::/96"), ipaddress.ip_network("64:ff9b:1::/48"))


class PolicyError(ValueError):
    """The request cannot safely run under the supplied source policy."""


def validate_target(url: str, allowed_hosts: set[str], approved: bool) -> tuple[str, str]:
    if not approved:
        raise PolicyError("Source approval is required")
    # urlsplit strips some controls before returning components, so validate
    # the original input rather than accepting a silently modified URL.
    if any(ord(char) < 32 or ord(char) == 127 for char in url):
        raise PolicyError("Invalid URL")
    try:
        parsed = urlsplit(url)
        hostname = (parsed.hostname or "").encode("idna").decode("ascii").lower().rstrip(".")
        port = parsed.port
    except (ValueError, UnicodeError) as exc:
        raise PolicyError("Invalid URL") from exc
    if parsed.scheme != "https" or not hostname or parsed.username is not None or parsed.password is not None or port not in (None, 443):
        raise PolicyError("Only HTTPS URLs without credentials on port 443 are allowed")
    allowed = {host.encode("idna").decode("ascii").lower().rstrip(".") for host in allowed_hosts}
    if hostname not in allowed:
        raise PolicyError("Host is not explicitly allowed")
    # The origin, a reverse proxy, and robotparser may normalize path
    # separators, dot segments, and encoded delimiters differently. Reject
    # ambiguous request paths instead of checking one path and fetching another.
    raw_path = parsed.path or "/"
    if ("\\" in raw_path or any(segment in {".", ".."} for segment in raw_path.split("/"))
            or re.search(r"%(?:0[0-9a-f]|1[0-9a-f]|7f|2e|2f|5c|25|3f|23)", raw_path, re.IGNORECASE)):
        raise PolicyError("Ambiguous request path")
    path = urlunsplit(("", "", parsed.path or "/", parsed.query, ""))
    if not path.startswith("/") or path.startswith("//") or "\r" in path or "\n" in path:
        raise PolicyError("Invalid request path")
    if re.search(r"%(?![0-9a-fA-F]{2})", path):
        raise PolicyError("Invalid percent encoding in request path")
    # HTTP request targets must be ASCII. Preserve existing escapes and URL
    # delimiters while encoding Persian and other Unicode characters as UTF-8.
    try:
        path = quote(path, safe="/%?:@!$&'()*+,;=-._~")
    except UnicodeEncodeError as exc:
        raise PolicyError("Invalid request path encoding") from exc
    return hostname, path


def _public_addresses(hostname: str) -> list[str]:
    try:
        addresses = sorted({item[4][0] for item in socket.getaddrinfo(hostname, 443, type=socket.SOCK_STREAM)})
    except OSError as exc:
        raise PolicyError("Source DNS lookup failed") from exc
    # is_global is also true for multicast and certain reserved addresses,
    # including the well-known NAT64 prefix that can translate to private
    # IPv4. Neither is a safe public unicast endpoint for this crawler.
    if not addresses or any(
        not (parsed := ipaddress.ip_address(address)).is_global or parsed.is_multicast or parsed.is_reserved
        or (isinstance(parsed, ipaddress.IPv6Address) and any(parsed in network for network in _NAT64_NETWORKS))
        or (isinstance(parsed, ipaddress.IPv6Address) and parsed.ipv4_mapped is not None
            and (not parsed.ipv4_mapped.is_global or parsed.ipv4_mapped.is_reserved))
        for address in addresses
    ):
        raise PolicyError("Private, reserved or unresolved addresses are not allowed")
    return addresses


class _PinnedHTTPSConnection(http.client.HTTPSConnection):
    def __init__(self, hostname: str, address: str) -> None:
        super().__init__(hostname, 443, timeout=8, context=ssl.create_default_context())
        self._address = address

    def connect(self) -> None:
        raw = socket.create_connection((self._address, 443), self.timeout)
        try:
            self.sock = self._context.wrap_socket(raw, server_hostname=self.host)
        except BaseException:
            raw.close()
            raise


def _validate_bearer_token(token: object) -> str:
    # RFC 6750 b64token syntax, with a bound to avoid oversized headers.
    # Error messages must never include credential material.
    if not isinstance(token, str) or not 16 <= len(token) <= 4096 or not re.fullmatch(r"[A-Za-z0-9._~+/-]+=*", token):
        raise PolicyError("Invalid bearer credential")
    return token


def _get(hostname: str, path: str, *, max_bytes: int = MAX_BYTES, bearer_token: str | None = None) -> tuple[int, str, bytes]:
    if bearer_token is not None:
        _validate_bearer_token(bearer_token)
    address = _public_addresses(hostname)[0]
    connection = None
    try:
        connection = _PinnedHTTPSConnection(hostname, address)
        headers = {"User-Agent": USER_AGENT, "Accept-Encoding": "identity", "Accept": "text/html,text/plain;q=0.8"}
        if bearer_token is not None:
            headers["Authorization"] = "Bearer " + bearer_token
        connection.request("GET", path, headers=headers)
        response = connection.getresponse()
        if response.status in (429, 503):
            error = PolicyError(f"Source did not return a usable page ({response.status})")
            error.retry_seconds = retry_seconds(response.getheader("Retry-After"))
            raise error
        body = response.read(max_bytes + 1)
        if len(body) > max_bytes:
            raise PolicyError("Response exceeds the size limit")
        return response.status, response.getheader("Content-Type", ""), body
    except (OSError, http.client.HTTPException) as exc:
        raise PolicyError("Secure source request failed") from exc
    finally:
        if connection is not None:
            connection.close()


def fetch_authorized_html(url: str, allowed_hosts: set[str], approved: bool) -> str:
    return fetch_authorized_html_response(url, allowed_hosts, approved)[0]


def fetch_authorized_html_response(url: str, allowed_hosts: set[str], approved: bool, *, bearer_token: str | None = None) -> tuple[str, int, str]:
    """Fetch one approved public page; redirects are not followed.

    This is an isolated primitive, not a complete source adapter or legal approval.
    The caller must enforce source contracts, retention, rate limits and authorization.
    """
    host, path = validate_target(url, allowed_hosts, approved)
    if bearer_token is not None:
        _validate_bearer_token(bearer_token)
        # A credential must be explicitly scoped to exactly one origin host.
        if len(allowed_hosts) != 1:
            raise PolicyError("Bearer credential requires one approved host")
        status, content_type, body = _get(host, path, max_bytes=MAX_HTML_BYTES, bearer_token=bearer_token)
    else:
        status, content_type, body = _get(host, path, max_bytes=MAX_HTML_BYTES)
    if status != 200:
        raise PolicyError(f"Source did not return a usable page ({status})")
    if content_type.partition(";")[0].strip().lower() != "text/html":
        raise PolicyError("Only HTML content is accepted")
    # Some servers send gzip despite Accept-Encoding: identity. Bound the
    # expanded data independently to prevent compressed response bombs.
    if body.startswith(b'\x1f\x8b'):
        try:
            with gzip.GzipFile(fileobj=io.BytesIO(body)) as stream:
                body = stream.read(MAX_HTML_BYTES + 1)
        except (OSError, EOFError, zlib.error) as exc:
            raise PolicyError("Invalid compressed HTML") from exc
    if len(body) > MAX_HTML_BYTES:
        raise PolicyError("HTML exceeds the size limit")
    headers = Message()
    headers["content-type"] = content_type
    charset = headers.get_content_charset() or "utf-8"
    # Accept the common encodings used by Persian sites. Unknown encodings
    # fail closed rather than silently corrupting names or contact details.
    encodings = {"utf-8": "utf-8", "utf8": "utf-8",
                 "windows-1256": "cp1256", "cp1256": "cp1256"}
    if charset not in encodings:
        raise PolicyError("Unsupported HTML character encoding")
    try:
        return body.decode(encodings[charset], errors="strict"), status, "text/html"
    except UnicodeDecodeError as exc:
        raise PolicyError("Invalid HTML character encoding") from exc
