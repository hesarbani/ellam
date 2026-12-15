"""Explicit source category links; observed labels are not verified business identities."""
from html.parser import HTMLParser
from urllib.parse import urljoin, urlsplit, urlunsplit
import re
import json

MAX_PATHS = 500


def _detail_category_paths(html: str, source_url: str) -> list[list[dict]]:
    source = urlsplit(source_url)
    host = (source.hostname or '').lower().rstrip('.')
    iran = host == 'iran-tejarat.com' and re.fullmatch(r'/Ads[0-9]+/[0-9]+\.html', source.path, re.I)
    balad = host == 'balad.ir' and source.path.startswith('/p/')
    behtarino = host == 'behtarino.com' and re.fullmatch(r'/p/[A-Za-z0-9]+~[^/]+/?', source.path)
    if not iran and not balad and not behtarino:
        return []

    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.script = None
            self.capture = False
            self.parts = []
            self.labels = set()
            self.paths = []

        def handle_starttag(self, tag, attrs):
            attrs = dict(attrs)
            if (iran or behtarino) and tag == 'script' and (attrs.get('type') or '').lower() == 'application/ld+json':
                self.script = []
            if balad and tag == 'p' and any(x.startswith('DetailsHeader_category__') for x in (attrs.get('class') or '').split()):
                self.capture = True
                self.parts = []

        def handle_data(self, data):
            if self.script is not None:
                self.script.append(data)
            if self.capture:
                self.parts.append(data)

        def handle_endtag(self, tag):
            if tag == 'p' and self.capture:
                label = ' '.join(' '.join(self.parts).split())
                if label and len(label) <= 150:
                    self.labels.add(label)
                self.capture = False
            if tag != 'script' or self.script is None:
                return
            raw = ''.join(self.script)
            self.script = None
            if len(raw.encode('utf-8')) > 64_000:
                return
            try:
                data = json.loads(raw)
            except (ValueError, RecursionError):
                return
            if not isinstance(data, dict) or data.get('@type') != 'BreadcrumbList':
                return
            nodes = data.get('itemListElement')
            if not isinstance(nodes, list) or len(nodes) > 20:
                return
            matched_page = False
            path = []
            for node in nodes:
                if not isinstance(node, dict) or not isinstance(node.get('item'), str) or not isinstance(node.get('name'), str):
                    return
                try:
                    url = urlsplit(node['item'])
                    if url.scheme != 'https' or url.hostname != host or url.port not in (None, 443) or url.username is not None or url.password is not None or url.query or url.fragment:
                        return
                except ValueError:
                    return
                label = ' '.join(node['name'].split())
                if url.path.rstrip('/') == source.path.rstrip('/'):
                    matched_page = True
                    continue
                if re.fullmatch(r'/Cat([0-9]+)/\1\.html', url.path, re.I) or re.fullmatch(r'/Ads([0-9]+)/Sub\1\.html', url.path, re.I):
                    if not label or len(label) > 150 or len(node['item']) > 1000:
                        return
                    path.append({'name': label, 'url': node['item']})
                elif behtarino and re.fullmatch(r'/r/[^/]+/?', url.path):
                    # The deeper /r/.../city/location breadcrumbs are geographic,
                    # not children of the business category.
                    label = re.sub(r'\s+در نزدیکی من\s*$', '', label).strip()
                    if not label or len(label) > 150 or len(node['item']) > 1000:
                        return
                    path.append({'name': label, 'url': node['item']})
            if matched_page and path and len(path) <= 10:
                if not behtarino or len(path) == 1:
                    self.paths.append(path)

    parser = Parser()
    parser.feed(html)
    if balad and len(parser.labels) == 1:
        return [[{'name': next(iter(parser.labels)), 'url': None}]]
    # Conflicting breadcrumbs do not provide an unambiguous single category.
    if behtarino:
        unique = {tuple((part['name'], part['url']) for part in path) for path in parser.paths}
        return parser.paths[:1] if len(unique) == 1 else []
    return parser.paths[:10]


def discover_category_paths(html: str, source_url: str) -> list[list[dict]]:
    source = urlsplit(source_url)
    host = (source.hostname or '').lower().rstrip('.')
    if source.path not in ('', '/'):
        return _detail_category_paths(html, source_url)
    if host not in {'asnafyab.ir', 'iran-tejarat.com', 'behtarino.com', 'balad.ir'}:
        return []

    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.depth = 0
            self.group_depth = None
            self.parent = None
            self.anchor = None
            self.paths = []
            self.seen = set()
            self.output_bytes = 0
            self.blocked = 0
            self.in_header = False
            self.in_heading = False
            self.heading_parts = []

        def handle_starttag(self, tag, attrs):
            attrs = dict(attrs)
            if tag in {'script', 'style', 'template'}:
                self.blocked += 1
            if self.blocked:
                return
            if tag == 'header' and host == 'balad.ir':
                self.in_header = True
                self.heading_parts = []
            if tag == 'h3' and self.in_header:
                self.in_heading = True
            if tag == 'div':
                self.depth += 1
                classes = (attrs.get('class') or '').split()
                if host == 'asnafyab.ir' and self.group_depth is None and 'categories' in classes:
                    self.group_depth = self.depth
                    self.parent = None
            if tag != 'a' or self.anchor is not None:
                return
            href = attrs.get('href') or ''
            try:
                target = urlsplit(urljoin(source_url, href))
                if (target.scheme != 'https' or target.hostname != host or target.port not in (None, 443)
                        or target.username is not None or target.password is not None or target.query or target.fragment):
                    return
            except ValueError:
                return
            path = target.path
            kind = None
            if host == 'asnafyab.ir' and self.group_depth is not None and re.fullmatch(r'/job/list/[0-9]+/?', path):
                kind = 'child' if 'sub-category' in (attrs.get('class') or '').split() else 'parent'
            elif host == 'iran-tejarat.com' and re.fullmatch(r'/Cat([0-9]+)/\1\.html', path, re.IGNORECASE):
                kind = 'parent'
            elif host == 'behtarino.com' and re.fullmatch(r'/r/[^/]+/?', path):
                kind = 'parent'
            elif host == 'balad.ir' and self.in_header and re.fullmatch(r'/city-[^/]+/cat-[^/]+/?', path) and self.heading_parts:
                kind = 'heading'
            if kind:
                url = urlunsplit(('https', target.netloc, path, '', ''))
                if len(url) <= 1000:
                    self.anchor = [kind, url, []]

        def handle_data(self, data):
            if not self.blocked and self.anchor is not None:
                self.anchor[2].append(data)
            if not self.blocked and self.in_heading:
                self.heading_parts.append(data)

        def handle_endtag(self, tag):
            if tag in {'script', 'style', 'template'} and self.blocked:
                self.blocked -= 1
                return
            if self.blocked:
                return
            if tag == 'h3':
                self.in_heading = False
            if tag == 'header':
                self.in_header = False
            if tag == 'a' and self.anchor is not None:
                kind, url, chunks = self.anchor
                self.anchor = None
                label = ' '.join(' '.join(self.heading_parts if kind == 'heading' else chunks).split())
                if not label or len(label) > 150:
                    return
                item = {'name': label, 'url': url}
                if kind in ('parent', 'heading'):
                    self.parent = item
                    path = [item]
                elif self.parent is not None:
                    path = [self.parent, item]
                else:
                    return
                key = tuple(part['url'] for part in path)
                size = len(json.dumps(path, ensure_ascii=False).encode('utf-8')) + 2
                if key not in self.seen and len(self.paths) < MAX_PATHS and self.output_bytes + size <= 80_000:
                    self.seen.add(key)
                    self.paths.append(path)
                    self.output_bytes += size
            if tag == 'div':
                if self.depth == self.group_depth:
                    self.group_depth = None
                    self.parent = None
                self.depth = max(0, self.depth - 1)

    parser = Parser()
    parser.feed(html)
    return parser.paths
