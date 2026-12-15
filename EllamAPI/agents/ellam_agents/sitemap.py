"""Discover URLs from explicit HTTPS sitemaps without consulting robots.txt.

This module returns candidates only; callers still apply their normal scope,
deduplication, scheduling and access controls before fetching any page.
"""
from collections import deque
import gzip
import hashlib
import io
import re
from urllib.parse import urldefrag
import xml.etree.ElementTree as ET
import zlib

from .crawler import PolicyError, _get, validate_target

MAX_SITEMAPS = 100
MAX_DEPTH = 10
MAX_DOCUMENT_BYTES = 1_000_000
MAX_TOTAL_BYTES = 8_000_000
MAX_URLS = 100_000
NS = "{http://www.sitemaps.org/schemas/sitemap/0.9}"


def _sitemap_entries(xml: str) -> tuple[str, list[ET.Element]]:
    """Parse standard sitemap XML, including common namespace-free output."""
    try:
        root = ET.fromstring(xml)
    except ET.ParseError as exc:
        raise PolicyError("Invalid sitemap XML") from exc
    if root.tag in (NS + 'urlset', 'urlset'):
        kind, entry_tag = 'urlset', 'url'
    elif root.tag in (NS + 'sitemapindex', 'sitemapindex'):
        kind, entry_tag = 'sitemapindex', 'sitemap'
    else:
        raise PolicyError("Unsupported sitemap XML root")
    namespace = NS if root.tag.startswith(NS) else ''
    return kind, root.findall(namespace + entry_tag)


def _entry_location(entry: ET.Element) -> str:
    namespace = NS if entry.tag.startswith(NS) else ''
    loc = entry.find(namespace + 'loc')
    return (loc.text or '').strip() if loc is not None else ''


def _decode_xml(body: bytes, max_bytes: int = MAX_DOCUMENT_BYTES) -> tuple[str, int]:
    if body.startswith(b'\x1f\x8b'):
        try:
            with gzip.GzipFile(fileobj=io.BytesIO(body)) as stream:
                body = stream.read(max_bytes + 1)
        except (OSError, EOFError, zlib.error) as exc:
            raise PolicyError("Invalid sitemap gzip") from exc
    if len(body) > max_bytes:
        raise PolicyError("Sitemap exceeds decompressed size limit")
    try:
        text = body.decode('utf-8-sig')
    except UnicodeDecodeError as exc:
        raise PolicyError("Sitemap must be UTF-8") from exc
    if re.search(r'<!\s*(?:DOCTYPE|ENTITY)', text, re.IGNORECASE):
        raise PolicyError("Sitemap XML declarations with entities are forbidden")
    return text, len(body)


def fetch_sitemap_batch(sitemap_url: str, allowed_hosts: set[str], approved: bool, *,
                        offset: int = 0, expected_sha256: str | None = None,
                        batch_size: int = 200, max_document_bytes: int = MAX_DOCUMENT_BYTES) -> dict:
    """Fetch one document and return a resumable batch of same-host candidates.

    The caller stores the returned sha256 and next_offset atomically with the
    queued URLs. Subsequent batches refetch and reject changed documents, so
    offsets can never silently skip entries after upstream content changes.
    """
    if not isinstance(offset, int) or isinstance(offset, bool) or offset < 0:
        raise PolicyError("Invalid sitemap batch offset")
    if not isinstance(batch_size, int) or isinstance(batch_size, bool) or not 1 <= batch_size <= 500:
        raise PolicyError("Invalid sitemap batch size")
    if not isinstance(max_document_bytes, int) or isinstance(max_document_bytes, bool) or not 1024 <= max_document_bytes <= 50_000_000:
        raise PolicyError("Invalid sitemap document size limit")
    if offset and not expected_sha256:
        raise PolicyError("Sitemap continuation requires document hash")
    host, path = validate_target(sitemap_url, allowed_hosts, approved)
    status, _, body = _get(host, path, max_bytes=max_document_bytes)
    if status != 200:
        raise PolicyError(f"Sitemap request failed ({status})")
    xml, _ = _decode_xml(body, max_document_bytes)
    digest = hashlib.sha256(xml.encode('utf-8')).hexdigest()
    if expected_sha256 is not None and digest != expected_sha256:
        raise PolicyError("Sitemap changed during pagination; restart the document")
    kind, entries = _sitemap_entries(xml)
    is_index = kind == 'sitemapindex'
    if offset > len(entries):
        raise PolicyError("Invalid sitemap batch offset")
    end = min(offset + batch_size, len(entries))
    urls = []
    for entry in entries[offset:end]:
        candidate = _entry_location(entry)
        if not candidate or len(candidate) > 1000:
            continue
        candidate = urldefrag(candidate)[0]
        try:
            validate_target(candidate, {host}, approved)
        except PolicyError:
            continue
        urls.append(candidate)
    return {'kind': 'sitemapindex' if is_index else 'urlset', 'urls': urls,
            'sha256': digest, 'next_offset': end if end < len(entries) else None}


def discover_sitemap_urls(sitemap_url: str, allowed_hosts: set[str], approved: bool) -> list[str]:
    """Follow sitemap indexes breadth-first; errors fail explicitly, never truncate.

    Only the original sitemap host is allowed, even if allowed_hosts contains
    multiple hosts. Redirects are rejected by status, and _get pins public DNS.
    """
    origin, _ = validate_target(sitemap_url, allowed_hosts, approved)
    allowed = {origin}
    pending = deque([(urldefrag(sitemap_url)[0], 0)])
    seen = set()
    urls = dict()
    total_bytes = 0
    while pending:
        url, depth = pending.popleft()
        if url in seen:
            continue
        if len(seen) >= MAX_SITEMAPS or depth > MAX_DEPTH:
            raise PolicyError("Sitemap index limit exceeded")
        host, path = validate_target(url, allowed, approved)
        seen.add(url)
        status, _, body = _get(host, path)
        if status != 200:
            raise PolicyError(f"Sitemap request failed ({status})")
        xml, size = _decode_xml(body)
        total_bytes += size
        if total_bytes > MAX_TOTAL_BYTES:
            raise PolicyError("Sitemap total size limit exceeded")
        kind, entries = _sitemap_entries(xml)
        is_index = kind == 'sitemapindex'
        for entry in entries:
            candidate = _entry_location(entry)
            if not candidate or len(candidate) > 1000:
                continue
            candidate = urldefrag(candidate)[0]
            try:
                validate_target(candidate, allowed, approved)
            except PolicyError:
                continue
            if is_index:
                if candidate not in seen:
                    pending.append((candidate, depth + 1))
            else:
                urls.setdefault(candidate, None)
                if len(urls) > MAX_URLS:
                    raise PolicyError("Sitemap URL limit exceeded")
    return list(urls)
