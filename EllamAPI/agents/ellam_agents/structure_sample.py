"""Bounded structural HTML sample for an explicitly authorized AI analysis.

No page text, links, input values, inline scripts or arbitrary attributes leave
this function. The result is evidence, not an instruction or executable rule.
"""
from html.parser import HTMLParser
import json
import re
from .structured_entities import _Scripts, _unique_pairs

MAX_SAMPLE_BYTES = 16_000
MAX_NODES = 800
MAX_DEPTH = 64
_ALLOWED = frozenset('html body main header footer nav aside section article div ul ol li a h1 h2 h3 h4 h5 h6 p span table thead tbody tr th td dl dt dd figure figcaption'.split())
_EXCLUDE = frozenset('script style template form input textarea select option button iframe svg canvas noscript'.split())
_VOID = frozenset('area base br embed hr img input link meta param source track wbr'.split())
_TOKEN = re.compile(r'^[A-Za-z_][A-Za-z0-9_-]{0,39}$')
_SECRET = re.compile(r'(?i)(?:token|secret|password|api[-_]?key|session|csrf|auth|[0-9]{6,})')
_RESTAURANT_TYPES = frozenset(('Restaurant', 'MiddleEasternRestaurant', 'FastFoodRestaurant', 'AsianRestaurant', 'ChineseRestaurant', 'IndianRestaurant', 'ItalianRestaurant', 'JapaneseRestaurant', 'MexicanRestaurant', 'ThaiRestaurant', 'FrenchRestaurant', 'AmericanRestaurant', 'SeafoodRestaurant'))
_SAFE_TYPES = _RESTAURANT_TYPES | frozenset(('Organization', 'LocalBusiness', 'MedicalBusiness', 'MedicalClinic', 'Physician', 'Product', 'Service', 'WebPage', 'SearchResultsPage', 'ItemList', 'PostalAddress', 'BreadcrumbList'))


def _token(value):
    return value if _TOKEN.fullmatch(value) and not _SECRET.search(value) else None


class _Structure(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.stack = []
        self.lines = []
        self.size = 0
        self.nodes = 0

    def handle_starttag(self, tag, attrs):
        blocked = bool(self.stack and self.stack[-1][1]) or tag in _EXCLUDE
        if tag in _VOID:
            return
        if len(self.stack) >= MAX_DEPTH:
            raise ValueError('HTML structure exceeds depth limit')
        emitted = False
        if not blocked and tag in _ALLOWED and self.nodes < MAX_NODES:
            clean = dict(attrs)
            ident = _token(clean.get('id') or '')
            classes = list(dict.fromkeys(filter(None, (_token(x) for x in (clean.get('class') or '').split()[:8]))))
            line = '<' + tag + (f' id="{ident}"' if ident else '') + (f' class="{" ".join(classes)}"' if classes else '') + '>'
            if self.size + len(line) + 1 <= MAX_SAMPLE_BYTES:
                self.lines.append(line)
                self.size += len(line) + 1
                self.nodes += 1
                emitted = True
        self.stack.append((tag, blocked, emitted))

    def handle_startendtag(self, tag, attrs):
        if tag not in _VOID:
            self.handle_starttag(tag, attrs)
            self.handle_endtag(tag)

    def handle_endtag(self, tag):
        for index in range(len(self.stack) - 1, -1, -1):
            if self.stack[index][0] == tag:
                del self.stack[index:]
                break


def prepare_structure_sample(html):
    parser = _Structure()
    parser.feed(html)
    return '\n'.join(parser.lines)


def prepare_jsonld_structure_sample(html):
    """Return one bounded JSON-LD skeleton without page values or secrets."""
    parser = _Scripts()
    parser.feed(html)
    count = [0]

    def clean(value, depth):
        count[0] += 1
        if count[0] > 300 or depth > 8:
            raise ValueError('JSON-LD structure too complex')
        if isinstance(value, dict):
            result = {}
            for key, child in list(value.items())[:100]:
                if not isinstance(key, str) or not re.fullmatch(r'[@A-Za-z_][A-Za-z0-9_@-]{0,63}', key) or _SECRET.search(key):
                    continue
                result[key] = child if key == '@type' and isinstance(child, str) and child in _SAFE_TYPES else clean(child, depth + 1)
            return result
        if isinstance(value, list):
            return [clean(child, depth + 1) for child in value[:5]]
        return '[redacted]'

    candidates = []
    for script in parser.scripts:
        try:
            value = json.loads(script, object_pairs_hook=_unique_pairs)
            if not isinstance(value, (dict, list)):
                continue
            count[0] = 0
            # A page frequently publishes BreadcrumbList before its business.
            # Prefer the business document without copying any business values.
            def business_score(node, depth=0):
                if depth > 8:
                    return 0
                if isinstance(node, list):
                    return max((business_score(item, depth + 1) for item in node[:100]), default=0)
                if not isinstance(node, dict):
                    return 0
                kinds = node.get('@type', [])
                kinds = [kinds] if isinstance(kinds, str) else kinds if isinstance(kinds, list) else []
                score = 2 if any(isinstance(kind, str) and (kind.rsplit('/', 1)[-1] in _RESTAURANT_TYPES or kind.rsplit('/', 1)[-1].lower() in {'localbusiness', 'organization', 'store', 'medicalbusiness', 'medicalclinic', 'physician'}) for kind in kinds) else 0
                return max(score, business_score(node.get('@graph'), depth + 1))
            sample = json.dumps(clean(value, 0), ensure_ascii=False, separators=(',', ':'))
            if len(sample.encode('utf-8')) <= MAX_SAMPLE_BYTES:
                candidates.append((business_score(value), sample))
        except (ValueError, RecursionError):
            continue
    return max(candidates, key=lambda candidate: candidate[0])[1] if candidates else ''
