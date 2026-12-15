"""Conservative, offline JSON-LD observations; never calls a provider.

Only explicitly page-associated, non-person entities are considered. Output is
untrusted evidence awaiting review, not a verified fact or permission to contact.
"""
import json
import re
from html.parser import HTMLParser
from urllib.parse import urljoin, urlsplit

MAX_SCRIPT_BYTES = 64_000
MAX_TOTAL_SCRIPT_BYTES = 200_000
MAX_NODES = 1_000
MAX_ENTITIES = 8
MAX_OUTPUT_BYTES = 16_000
_TYPE_MAP = {
    'organization': 'organization', 'localbusiness': 'organization',
    'restaurant': 'organization', 'fastfoodrestaurant': 'organization',
    'product': 'product', 'service': 'service',
}
_SECRET = re.compile(r'(?i)(?:sk-[a-z0-9_-]{12,}|(?:password|secret|token|api[_ -]?key)\s*[:=]|[\w.+-]+@[\w.-]+\.[a-z]{2,}|\d{9,})')
_SENSITIVE = re.compile(r'(?i)(?:sk-[a-z0-9_-]{12,}|(?:password|secret|token|api[_ -]?key)\s*[:=])')
_EMAIL = re.compile(r'^[A-Za-z0-9.!#$%&\x27*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?\.[A-Za-z]{2,}$')
_PHONE = re.compile(r'^[+\d۰-۹٠-٩ ()\-.]{7,40}$')


def _unique_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('duplicate JSON key')
        result[key] = value
    return result


def _url(value, page):
    if not isinstance(value, str) or not value or len(value) > 500 or any(ord(c) < 32 or ord(c) == 127 for c in value) or _SECRET.search(value):
        return None
    try:
        address = urlsplit(urljoin(page, value))
        current = urlsplit(page)
        if (address.scheme != 'https' or current.scheme != 'https' or not current.hostname
                or address.hostname != current.hostname or address.username is not None or address.password is not None
                or address.port not in (None, 443) or current.port not in (None, 443)
                or current.query or address.query or (current.path or '/') == '/'
                or (address.path or '/') != (current.path or '/')):
            return None
        return address.geturl() if len(address.geturl()) <= 500 else None
    except ValueError:
        return None


def _field(name, value, script, kind='text'):
    if not isinstance(value, str) or not value.strip() or len(value) > 200 or value not in script:
        return None
    if any(ord(c) < 32 or ord(c) == 127 for c in value) or _SENSITIVE.search(value):
        return None
    if kind == 'text' and _SECRET.search(value):
        return None
    if kind == 'phone' and (not _PHONE.fullmatch(value) or not 7 <= sum(c.isdecimal() for c in value) <= 15):
        return None
    if kind == 'email' and not _EMAIL.fullmatch(value):
        return None
    return {'name': name, 'raw_value': value, 'normalized_value': None,
            'evidence': value, 'method': 'jsonld', 'confidence': None}


class _Scripts(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=False)
        self.active = None
        self.total = 0
        self.scripts = []

    def handle_starttag(self, tag, attrs):
        if tag == 'script' and self.active is None and (dict(attrs).get('type') or '').split(';', 1)[0].strip().lower() == 'application/ld+json':
            self.active = []

    def handle_data(self, data):
        if self.active is not None:
            self.total += len(data.encode('utf-8'))
            if self.total > MAX_TOTAL_SCRIPT_BYTES:
                raise ValueError('JSON-LD input too large')
            self.active.append(data)

    def handle_endtag(self, tag):
        if tag == 'script' and self.active is not None:
            script = ''.join(self.active)
            if len(script.encode('utf-8')) <= MAX_SCRIPT_BYTES:
                self.scripts.append(script)
            self.active = None


def extract_structured_entities(html, page_url):
    parser = _Scripts()
    parser.feed(html)
    results = []
    seen = set()
    output_bytes = 0
    for script in parser.scripts:
        try:
            root = json.loads(script, object_pairs_hook=_unique_pairs)
        except (ValueError, RecursionError):
            continue
        pending = [root]
        count = 0
        while pending:
            node = pending.pop()
            count += 1
            if count > MAX_NODES:
                raise ValueError('JSON-LD contains too many nodes')
            if isinstance(node, list):
                pending.extend(node)
                continue
            if not isinstance(node, dict):
                continue
            if '@graph' in node:
                pending.append(node['@graph'])
            types = node.get('@type')
            types = [types] if isinstance(types, str) else types
            if not isinstance(types, list) or not types or not all(isinstance(t, str) for t in types):
                continue
            names = []
            for name in types:
                name = name.strip()
                if name.startswith('https://schema.org/') or name.startswith('http://schema.org/'):
                    name = name.rsplit('/', 1)[-1]
                names.append(name.lower())
            mapped = {_TYPE_MAP.get(name) for name in names}
            if len(mapped) != 1 or None in mapped:
                continue
            identifiers = [node.get(k) for k in ('@id', 'url') if k in node]
            if not identifiers:
                continue
            checked = [_url(item, page_url) for item in identifiers]
            if any(item is None for item in checked):
                continue
            # Distinct @id and URL can refer to the same page, but ambiguous
            # conflicting IDs in one document are not merged.
            key = checked[0]
            fields = []
            for field_name in ('name', 'category'):
                values = node.get(field_name, [])
                values = [values] if isinstance(values, str) else values
                if not isinstance(values, list):
                    continue
                for value in values[:10]:
                    item = _field(field_name, value, script)
                    if item and item not in fields:
                        fields.append(item)
            # Only direct properties of this page-associated entity are used.
            # Contact points, reviews and related objects can belong to others.
            for field_name, kind in (('telephone', 'phone'), ('email', 'email')):
                values = node.get(field_name, [])
                values = [values] if isinstance(values, str) else values
                if isinstance(values, list):
                    for value in values[:10]:
                        item = _field(field_name, value, script, kind)
                        if item and item not in fields:
                            fields.append(item)
            address = node.get('address')
            if isinstance(address, str):
                item = _field('address', address, script)
                if item:
                    fields.append(item)
            elif isinstance(address, dict) and address.get('@type') in (None, 'PostalAddress', 'https://schema.org/PostalAddress', 'http://schema.org/PostalAddress'):
                for component, field_name in (('streetAddress', 'street_address'), ('addressLocality', 'address_locality'), ('addressRegion', 'address_region'), ('postalCode', 'postal_code'), ('addressCountry', 'address_country')):
                    # Postal codes may contain digits; no private data beyond the
                    # explicit postal-address property is accepted here.
                    item = _field(field_name, address.get(component), script, 'address')
                    if item and item not in fields:
                        fields.append(item)
            if not fields or not any(field['name'] == 'name' for field in fields):
                continue
            identity = (next(iter(mapped)), key)
            if identity in seen:
                continue
            entity = {'entity_type': identity[0], 'source_entity_key': key, 'fields': fields}
            size = len(json.dumps(entity, ensure_ascii=False).encode('utf-8')) + 1
            if len(results) >= MAX_ENTITIES or output_bytes + size > MAX_OUTPUT_BYTES:
                return results
            seen.add(identity)
            output_bytes += size
            results.append(entity)
    return results
