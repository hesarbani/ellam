"""Extract a single structured business explicitly identified as the current page."""
import json
import math
from html.parser import HTMLParser
from urllib.parse import unquote, urlsplit, urljoin

_TYPES = {'localbusiness', 'restaurant', 'fastfoodrestaurant', 'physician', 'medicalclinic', 'medicalbusiness'}


def extract_identified_business(html, source_url):
    source = urlsplit(source_url)
    class CanonicalParser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.values = []
        def handle_starttag(self, tag, attrs):
            attrs = dict(attrs)
            if tag == 'link' and 'canonical' in (attrs.get('rel') or '').lower().split():
                self.values.append(attrs.get('href') or '')
    canonical_parser = CanonicalParser()
    canonical_parser.feed(html)
    canonical = None
    if len(canonical_parser.values) == 1:
        try:
            candidate = urlsplit(urljoin(source_url, canonical_parser.values[0]))
            if (candidate.scheme == source.scheme and candidate.hostname == source.hostname
                    and candidate.port in (None, 443) and source.port in (None, 443)
                    and candidate.username is None and candidate.password is None
                    and not candidate.query and not candidate.fragment
                    and candidate.path not in ('', '/') and len(candidate.geturl()) <= 1000):
                canonical = candidate.geturl()
        except ValueError:
            pass

    def same_page(value):
        if not isinstance(value, str) or not value or any(ord(c) < 32 or ord(c) == 127 for c in value):
            return False
        try:
            identity = urlsplit(urljoin(source_url, value))
            same_path = unquote(identity.path).rstrip('/') == unquote(source.path).rstrip('/') and identity.query == source.query
            canonical_path = canonical and unquote(identity.path).rstrip('/') == unquote(urlsplit(canonical).path).rstrip('/') and not identity.query
            return (identity.scheme == source.scheme and identity.hostname == source.hostname
                    and identity.port in (None, 443) and source.port in (None, 443)
                    and identity.username is None and identity.password is None
                    and (same_path or canonical_path))
        except ValueError:
            return False

    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.parts = None
            self.size = 0
            self.matches = []

        def handle_starttag(self, tag, attrs):
            if tag == 'script' and (dict(attrs).get('type') or '').split(';', 1)[0].strip().lower() == 'application/ld+json':
                self.parts, self.size = [], 0

        def handle_data(self, data):
            if self.parts is not None:
                self.size += len(data.encode('utf-8'))
                if self.size <= 64000:
                    self.parts.append(data)

        def handle_endtag(self, tag):
            if tag != 'script' or self.parts is None:
                return
            raw, self.parts = ''.join(self.parts), None
            if self.size > 64000:
                return
            try:
                pending = [json.loads(raw)]
                count = 0
                while pending:
                    node = pending.pop()
                    count += 1
                    if count > 1000:
                        self.matches.append(None)
                        return
                    if isinstance(node, list):
                        pending.extend(node)
                    elif isinstance(node, dict):
                        types = node.get('@type', [])
                        types = [types] if isinstance(types, str) else types
                        # A URL can identify the entity when @id is absent.
                        # An explicit conflicting @id must never be overridden.
                        identity = node.get('@id') if '@id' in node else (node.get('url') if source.path not in ('', '/') else None)
                        if isinstance(types, list) and any(isinstance(t, str) and t.lower().rsplit('/', 1)[-1] in _TYPES for t in types) and same_page(identity):
                            self.matches.append(node)
                        if '@graph' in node:
                            pending.append(node['@graph'])
            except (ValueError, RecursionError):
                return

    parser = Parser()
    parser.feed(html)
    if len(parser.matches) != 1 or parser.matches[0] is None:
        return {}
    node = parser.matches[0]
    def clean(value, limit):
        return ' '.join(value.split())[:limit] if isinstance(value, str) else ''
    name = clean(node.get('name'), 150)
    if not name:
        return {}
    address = node.get('address')
    region = clean(address.get('addressRegion'), 100) if isinstance(address, dict) else ''
    city = clean(address.get('addressLocality'), 100) if isinstance(address, dict) else ''
    if isinstance(address, dict):
        address = '، '.join(filter(None, (clean(address.get(k), 200) for k in ('addressRegion', 'addressLocality', 'streetAddress', 'postalCode'))))[:500]
    else:
        address = clean(address, 500)
    phone = node.get('telephone', [])
    phone = [phone] if isinstance(phone, str) else phone if isinstance(phone, list) else []
    result = {'business_name': name, 'address': address, 'province': region, 'city': city, 'website': '', 'image_url': '', '_structured_phones': [x for x in phone if isinstance(x, str)][:100]}
    identity = node.get('@id') if '@id' in node else (node.get('url') if source.path not in ('', '/') else None)
    if canonical and same_page(identity) and unquote(urlsplit(identity).path).rstrip('/') == unquote(urlsplit(canonical).path).rstrip('/'):
        result['business_identity_url'] = canonical
    categories = set()
    ambiguous = False
    for key in ('category', 'serviceType', 'medicalSpecialty'):
        values = node.get(key, [])
        if isinstance(values, str):
            values = [values]
        if not isinstance(values, list) or len(values) > 10:
            ambiguous = True
            continue
        for value in values:
            if not isinstance(value, str):
                ambiguous = True
                continue
            label = ' '.join(value.split())
            if not label or len(label) > 150 or any(ord(c) < 32 or ord(c) == 127 for c in value) or label.lower().startswith(('http://', 'https://')):
                ambiguous = True
            else:
                categories.add(label)
    if not ambiguous and len(categories) == 1:
        result['_structured_category'] = next(iter(categories))
    geo = node.get('geo') if isinstance(node.get('geo'), dict) else {}
    for key, bound in (('latitude', 90), ('longitude', 180)):
        try:
            value = geo.get(key)
            if isinstance(value, bool):
                continue
            value = float(value)
            if math.isfinite(value) and -bound <= value <= bound:
                result[key] = value
        except (ValueError, TypeError):
            pass
    result['email'] = clean(node.get('email'), 254)
    for key, output in (('url', 'website'), ('image', 'image_url')):
        value = node.get(key)
        # Schema.org permits an ImageObject as well as a URL. Only accept a
        # single unambiguous URL from that object; never guess among images.
        if key == 'image' and isinstance(value, dict):
            kinds = value.get('@type', [])
            kinds = [kinds] if isinstance(kinds, str) else kinds
            if isinstance(kinds, list) and any(isinstance(kind, str) and kind.lower().rsplit('/', 1)[-1] == 'imageobject' for kind in kinds):
                candidates = {clean(value.get(field), 1000) for field in ('url', 'contentUrl')} - {''}
                value = next(iter(candidates)) if len(candidates) == 1 else ''
            else:
                value = ''
        value = clean(value, 1000)
        try:
            parsed = urlsplit(value)
            if (parsed.scheme in ('http', 'https') and parsed.hostname and parsed.username is None
                    and parsed.password is None and parsed.port != 0 and (key != 'url' or not same_page(value))):
                result[output] = value
        except ValueError:
            pass
    return result
