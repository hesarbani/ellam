"""Source-specific explicit business labels; never infer a name from an ad title."""
from html.parser import HTMLParser
from urllib.parse import urlsplit, unquote
import re
import json
import math


def extract_explicit_detail(html: str, source_url: str) -> dict:
    source = urlsplit(source_url)
    host, path = source.hostname, source.path
    iran = host == 'iran-tejarat.com' and re.fullmatch(r'/Ads[0-9]+/[0-9]+\.html', path, re.I)
    asnaf = host == 'asnafyab.ir' and re.fullmatch(r'/[0-9]+/?', path)
    if host == 'behtarino.com' and re.fullmatch(r'/p/[A-Za-z0-9]+~[^/]+/?', path):
        return _extract_behtarino(html, source)
    if not iran and not asnaf:
        return {}

    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.blocked = 0
            self.h1 = False
            self.capture = None
            self.values = set()
            self.websites = set()
            self.hidden_tag = None
            self.hidden_depth = 0

        def handle_starttag(self, tag, attrs):
            attrs = dict(attrs)
            if self.hidden_tag:
                if tag == self.hidden_tag:
                    self.hidden_depth += 1
                return
            style = attrs.get('style') or ''
            hidden = ('hidden' in attrs or (attrs.get('aria-hidden') or '').lower() == 'true'
                      or re.search(r'(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)', style, re.I))
            if hidden:
                if tag not in {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'}:
                    self.hidden_tag, self.hidden_depth = tag, 1
                return
            if tag in {'script', 'style', 'template', 'footer'}:
                self.blocked += 1
            if self.blocked:
                return
            if tag == 'h1':
                self.h1 = True
            if iran and tag == 'span' and attrs.get('id') == 'FirstNameLabel2':
                self.capture = ['span', []]
            if asnaf and tag == 'a' and self.h1 and attrs.get('href', '').rstrip('/') == path.rstrip('/'):
                self.capture = ['a', []]
            if iran and tag == 'a' and attrs.get('id') == 'WebSiteLink':
                value = attrs.get('href', '')
                try:
                    parsed = urlsplit(value)
                    if (parsed.scheme in ('http', 'https') and parsed.hostname and parsed.username is None
                            and parsed.password is None and len(value) <= 1000):
                        self.websites.add(value)
                except ValueError:
                    pass

        def handle_data(self, data):
            if not self.hidden_tag and not self.blocked and self.capture is not None:
                self.capture[1].append(data)

        def handle_endtag(self, tag):
            if self.hidden_tag:
                if tag == self.hidden_tag:
                    self.hidden_depth -= 1
                    if self.hidden_depth == 0:
                        self.hidden_tag = None
                return
            if tag in {'script', 'style', 'template', 'footer'} and self.blocked:
                self.blocked -= 1
                return
            if self.blocked:
                return
            if self.capture is not None and tag == self.capture[0]:
                value = ' '.join(' '.join(self.capture[1]).split())
                if 0 < len(value) <= 150:
                    self.values.add(value)
                self.capture = None
            if tag == 'h1':
                self.h1 = False

    parser = Parser()
    parser.feed(html)
    if len(parser.values) != 1:
        return {}
    result = {'business_name': next(iter(parser.values))}
    if len(parser.websites) == 1:
        result['website'] = next(iter(parser.websites))
    if asnaf:
        result.update(_extract_asnaf_contacts(html))
    return result


def _extract_behtarino(html, source):
    """Use only a LocalBusiness whose JSON-LD identity is this exact page."""
    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.parts = None
            self.matches = []

        def handle_starttag(self, tag, attrs):
            if tag == 'script' and (dict(attrs).get('type') or '').lower() == 'application/ld+json':
                self.parts = []

        def handle_data(self, data):
            if self.parts is not None:
                self.parts.append(data)

        def handle_endtag(self, tag):
            if tag != 'script' or self.parts is None:
                return
            raw, self.parts = ''.join(self.parts), None
            if len(raw.encode('utf-8')) > 64_000:
                return
            try:
                node = json.loads(raw)
                if not isinstance(node, dict) or node.get('@type') != 'LocalBusiness':
                    return
                identity = urlsplit(node.get('@id', ''))
                if (identity.scheme != 'https' or identity.hostname != 'behtarino.com'
                        or identity.username is not None or identity.password is not None
                        or identity.port not in (None, 443) or identity.query or identity.fragment
                        or unquote(identity.path).rstrip('/') != unquote(source.path).rstrip('/')):
                    return
                self.matches.append(node)
            except (ValueError, TypeError, RecursionError):
                return

    parser = Parser()
    parser.feed(html)
    if len(parser.matches) != 1:
        return {}
    node = parser.matches[0]
    def clean(value, limit):
        return ' '.join(value.split())[:limit] if isinstance(value, str) else ''
    name = clean(node.get('name'), 150)
    if not name:
        return {}
    result = {'business_name': name}
    address = node.get('address')
    if isinstance(address, dict):
        result['address'] = '، '.join(filter(None, (clean(address.get(k), 200) for k in ('addressRegion', 'addressLocality', 'streetAddress', 'postalCode'))))[:500]
    elif isinstance(address, str):
        result['address'] = clean(address, 500)
    website = clean(node.get('url'), 1000)
    try:
        parsed = urlsplit(website)
        if parsed.scheme in ('http', 'https') and parsed.hostname and parsed.username is None and parsed.password is None and parsed.port != 0:
            result['website'] = website
    except ValueError:
        pass
    email = clean(node.get('email'), 254)
    if email:
        result['email'] = email
    images = node.get('image')
    if isinstance(images, str):
        images = [images]
    if isinstance(images, list):
        for item in images:
            try:
                url = urlsplit(item) if isinstance(item, str) and len(item) <= 1000 else None
                if url and url.scheme in ('http', 'https') and url.hostname and url.username is None and url.password is None and url.port != 0:
                    result['image_url'] = item
                    break
            except ValueError:
                continue
    geo = node.get('geo') if isinstance(node.get('geo'), dict) else {}
    for key, maximum in (('latitude', 90), ('longitude', 180)):
        value = geo.get(key)
        try:
            value = float(value) if not isinstance(value, bool) else float('nan')
            if math.isfinite(value) and -maximum <= value <= maximum:
                result[key] = value
        except (TypeError, ValueError):
            pass
    from .extraction import normalize_phone
    values = node.get('telephone', [])
    if isinstance(values, str):
        values = [values]
    if isinstance(values, list):
        result['phones'] = sorted({p for value in values if isinstance(value, str) and (p := normalize_phone(value))})[:100]
    return result


class _AsnafContactParser(HTMLParser):
    """Read labeled cells only within the listing's contact block."""
    _void = {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'}

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.stack = []
        self.rows = []
        self.row = None
        self.cell = None

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        classes = set((attrs.get('class') or '').split())
        style = attrs.get('style') or ''
        hidden = (any(x[1] for x in self.stack) or tag in {'script', 'style', 'template', 'footer'}
                  or 'hidden' in attrs or (attrs.get('aria-hidden') or '').lower() == 'true'
                  or bool(re.search(r'(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)', style, re.I)))
        if tag not in self._void:
            self.stack.append((tag, hidden, classes))
        if hidden:
            return
        in_contact = any(t == 'div' and 'job-contact' in c and not h for t, h, c in self.stack)
        if not in_contact:
            return
        if tag == 'div' and 'row' in classes and self.row is None:
            self.row = {'depth': len(self.stack), 'label': [], 'value': [], 'links': []}
        elif self.row is not None and tag == 'div' and self.cell is None:
            kind = 'label' if 'col-sm-3' in classes else 'value' if 'col-sm-9' in classes else None
            if kind:
                self.cell = (len(self.stack), kind)
        if tag == 'a' and self.cell and self.cell[1] == 'value':
            self.row['links'].append(attrs.get('href') or '')

    def handle_data(self, data):
        if self.row and self.cell and self.stack and not self.stack[-1][1]:
            self.row[self.cell[1]].append(data)

    def handle_endtag(self, tag):
        if tag in self._void or not self.stack:
            return
        depth = len(self.stack)
        if self.cell and depth == self.cell[0] and tag == 'div':
            self.cell = None
        if self.row and depth == self.row['depth'] and tag == 'div':
            self.rows.append(self.row)
            self.row = None
        # Recover safely from malformed markup instead of leaking context.
        for index in range(len(self.stack) - 1, -1, -1):
            if self.stack[index][0] == tag:
                del self.stack[index:]
                break


def _extract_asnaf_contacts(html: str) -> dict:
    parser = _AsnafContactParser()
    parser.feed(html)
    observations = {'address': set(), 'website': set(), 'email': set(), 'city': set()}
    labels = {'آدرس': 'address', 'وب سایت رسمی': 'website', 'ایمیل': 'email', 'شهر': 'city'}
    for row in parser.rows:
        label = ' '.join(' '.join(row['label']).split()).rstrip(':：').strip()
        key = labels.get(label)
        if not key:
            continue
        value = ' '.join(' '.join(row['value']).split())
        if key == 'website':
            for candidate in row['links']:
                try:
                    url = urlsplit(candidate)
                    if (url.scheme in ('http', 'https') and url.hostname and url.username is None
                            and url.password is None and url.port != 0 and len(candidate) <= 1000
                            and not any(ord(c) < 32 or ord(c) == 127 for c in candidate)):
                        observations[key].add(candidate)
                except ValueError:
                    pass
        elif key == 'email':
            if len(value) <= 254 and re.fullmatch(r"[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", value):
                observations[key].add(value)
        elif value and len(value) <= (500 if key == 'address' else 150):
            observations[key].add(value)
    return {key: next(iter(values)) for key, values in observations.items() if len(values) == 1}
