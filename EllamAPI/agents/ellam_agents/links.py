"""Find bounded, same-origin page links for a human to inspect, without following them."""
from html.parser import HTMLParser
from urllib.parse import urljoin, urlsplit, urlunsplit
import re


def discover_links(html: str, source_url: str, *, limit: int | None = 50) -> list[dict[str, str]]:
    class BaseParser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.found = False
            self.url = source_url

        def handle_starttag(self, tag, attrs):
            if tag != 'base' or self.found:
                return
            attributes = dict(attrs)
            if 'href' not in attributes:
                return
            self.found = True
            href = attributes['href'] or ''
            if any(ord(c) < 32 or ord(c) == 127 for c in href):
                return
            try:
                candidate = urljoin(source_url, href)
                parsed = urlsplit(candidate)
                if parsed.scheme in ('http', 'https') and parsed.hostname and len(candidate) <= 1000:
                    _ = parsed.port
                    self.url = candidate
            except ValueError:
                pass

    base = BaseParser()
    base.feed(html)

    class LinkParser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.links = {}
            self.href = None
            self.label = []
            self.fallback = ''

        def handle_starttag(self, tag, attrs):
            if tag == 'a' and self.href is None:
                attributes = dict(attrs)
                self.href = attributes.get('href') or ''
                self.fallback = attributes.get('aria-label') or attributes.get('title') or ''
                self.label = []
            elif tag == 'img' and self.href is not None:
                self.label.append(dict(attrs).get('alt') or '')

        def handle_data(self, data):
            if self.href is not None:
                self.label.append(data)

        def handle_endtag(self, tag):
            if tag == 'a' and self.href is not None:
                label = ' '.join((' '.join(self.label) or self.fallback).split())[:150]
                try:
                    target = urlsplit(urljoin(base.url, self.href))
                    basis = urlsplit(source_url)
                    if (self.href and target.scheme == 'https' and target.hostname == basis.hostname
                            and target.port in (None, 443) and target.username is None and target.password is None):
                        url = urlunsplit((target.scheme, target.netloc, target.path, target.query, ''))
                        if len(url) <= 1000 and all(ord(c) >= 32 and ord(c) != 127 for c in url):
                            if limit is None or len(self.links) < limit:
                                self.links.setdefault(url, {'title': label or url, 'url': url})
                except ValueError:
                    pass
                self.href = None

    parser = LinkParser()
    parser.feed(html)
    return list(parser.links.values())


def discover_category_listing_links(html: str, source_url: str) -> list[dict[str, str]]:
    """Identify listing cards explicitly labeled with this asnafyab category."""
    source = urlsplit(source_url)
    if (source.scheme != 'https' or source.hostname != 'asnafyab.ir'
            or not re.fullmatch(r'/job/list/[0-9]+/?', source.path)):
        return []

    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.depth = 0
            self.card = None
            self.heading_depth = None
            self.category_depth = None
            self.blocked = 0
            self.result = []
            self.hidden_tag = None
            self.hidden_depth = 0

        def handle_starttag(self, tag, attrs):
            attrs = dict(attrs)
            classes = set((attrs.get('class') or '').split())
            if self.hidden_tag:
                if tag == self.hidden_tag:
                    self.hidden_depth += 1
                return
            style = attrs.get('style') or ''
            hidden = ('hidden' in attrs or (attrs.get('aria-hidden') or '').strip().lower() == 'true'
                      or re.search(r'(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)', style, re.I))
            if hidden:
                if tag not in {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'}:
                    self.hidden_tag, self.hidden_depth = tag, 1
                return
            if tag in {'script', 'style', 'template', 'footer', 'nav', 'aside'}:
                self.blocked += 1
            if self.blocked:
                return
            if tag == 'div':
                self.depth += 1
                if self.card is None and 'searchItem' in classes:
                    self.card = {'depth': self.depth, 'links': set(), 'category': False}
            if not self.card:
                return
            if tag == 'h2' and 'JobTitle' in classes:
                self.heading_depth = self.depth
            if tag == 'h3' and 'searchJob' in classes:
                self.category_depth = self.depth
            if tag != 'a':
                return
            try:
                target = urlsplit(urljoin(source_url, attrs.get('href') or ''))
                if (target.scheme != 'https' or target.hostname != 'asnafyab.ir'
                        or target.username is not None or target.password is not None
                        or target.port not in (None, 443) or target.query or target.fragment):
                    return
                if self.heading_depth is not None and re.fullmatch(r'/[0-9]+/?', target.path):
                    self.card['links'].add(urlunsplit(('https', 'asnafyab.ir', target.path.rstrip('/'), '', '')))
                if self.category_depth is not None and target.path.rstrip('/') == source.path.rstrip('/'):
                    self.card['category'] = True
            except ValueError:
                return

        def handle_endtag(self, tag):
            if self.hidden_tag:
                if tag == self.hidden_tag:
                    self.hidden_depth -= 1
                    if self.hidden_depth == 0:
                        self.hidden_tag = None
                return
            if tag in {'script', 'style', 'template', 'footer', 'nav', 'aside'} and self.blocked:
                self.blocked -= 1
                return
            if self.blocked:
                return
            if tag == 'h2':
                self.heading_depth = None
            elif tag == 'h3':
                self.category_depth = None
            elif tag == 'div':
                if self.card and self.depth == self.card['depth']:
                    if self.card['category'] and len(self.card['links']) == 1:
                        self.result.append(next(iter(self.card['links'])))
                    self.card = None
                    self.heading_depth = self.category_depth = None
                self.depth = max(0, self.depth - 1)

    parser = Parser()
    parser.feed(html)
    return [{'url': url} for url in list(dict.fromkeys(parser.result))[:100]]
