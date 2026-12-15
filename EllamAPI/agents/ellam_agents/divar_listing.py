"""Pure, bounded classification of links observed on a Divar listing page.

This module does not perform requests and deliberately does not infer a
category from an ad's position on the page. A consumer must independently
apply its persisted request budget before visiting any returned link.
"""
from __future__ import annotations

import re
from urllib.parse import urljoin, urlsplit, urlunsplit

_AD_PATH = re.compile(r"/v/[^/]+/[A-Za-z0-9_-]{1,80}/?\Z")
_LISTING_PATH = re.compile(r"/s/[^/]+(?:/[^/]+)*/?\Z")


def _canonical(href: str) -> tuple[str, str] | None:
    if not isinstance(href, str) or not href or len(href) > 2048:
        return None
    # Never accept protocol-relative URLs, userinfo, non-HTTPS, query strings,
    # or fragments. They can change request semantics or leak session data.
    if href.startswith('//') or any(ord(char) < 32 for char in href):
        return None
    try:
        parts = urlsplit(urljoin('https://divar.ir/', href))
        if (parts.scheme != 'https' or parts.hostname != 'divar.ir' or
                parts.port not in (None, 443) or parts.username is not None or
                parts.password is not None or parts.query or parts.fragment):
            return None
        path = parts.path.rstrip('/')
        if _AD_PATH.fullmatch(path):
            kind = 'advertisement'
        elif _LISTING_PATH.fullmatch(path):
            kind = 'listing'
        else:
            return None
        return kind, urlunsplit(('https', 'divar.ir', path, '', ''))
    except ValueError:
        return None


def discover_visible_links(hrefs: list[str], limit: int = 200) -> dict[str, list[str]]:
    """Deduplicate visible in-scope URLs, stopping at an explicit bound."""
    if not 1 <= limit <= 1000:
        raise ValueError('limit must be between 1 and 1000')
    result: dict[str, list[str]] = {'advertisements': [], 'listings': []}
    seen: set[str] = set()
    for href in hrefs[:5000]:
        entry = _canonical(href)
        if entry is None:
            continue
        kind, url = entry
        # A changed slug may lead to the same Divar ad; its ID is the stable
        # identity. Keep the first URL actually observed on the listing.
        identity = ('ad:' + url.rsplit('/', 1)[-1]) if kind == 'advertisement' else url
        if identity in seen:
            continue
        seen.add(identity)
        result['advertisements' if kind == 'advertisement' else 'listings'].append(url)
        if len(seen) == limit:
            break
    return result
