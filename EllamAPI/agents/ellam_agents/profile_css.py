"""Bounded execution of simple, approved CSS selectors on an already fetched page."""
import re
from html.parser import HTMLParser
from urllib.parse import urljoin

_SELECTOR = re.compile(r'^(?:(?P<tag>[a-zA-Z][a-zA-Z0-9-]*)?(?P<suffix>[.#][a-zA-Z_][a-zA-Z0-9_-]*)?|(?P<onlytag>[a-zA-Z][a-zA-Z0-9-]*))$')
_FIELDS = {'name', 'phone', 'email', 'website', 'address', 'city', 'category'}

class _Parser(HTMLParser):
    def __init__(self, fields, page_url):
        super().__init__(convert_charrefs=True)
        self.fields, self.page_url, self.stack, self.matches = fields, page_url, [], {name: [] for name, _ in fields}
        self.count = 0
        self.ignored = 0

    def handle_starttag(self, tag, attrs):
        self.count += 1
        if self.count > 50000:
            raise ValueError('HTML node limit exceeded')
        tag = tag.lower()
        if tag in ('script', 'style', 'template', 'noscript'):
            self.ignored += 1
        attrs = dict(attrs)
        found = []
        if not self.ignored:
            for name, selector in self.fields:
                match = _SELECTOR.fullmatch(selector)
                if not match:
                    continue
                expected = (match.group('tag') or match.group('onlytag') or '').lower()
                suffix = match.group('suffix') or ''
                if expected and expected != tag:
                    continue
                if suffix.startswith('#') and attrs.get('id') != suffix[1:]:
                    continue
                if suffix.startswith('.') and suffix[1:] not in (attrs.get('class') or '').split():
                    continue
                item = {'text': [], 'href': attrs.get('href', '')}
                self.matches[name].append(item)
                found.append(item)
        if len(self.stack) >= 256:
            raise ValueError('HTML nesting limit exceeded')
        self.stack.append((tag, found))
        if tag in ('area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'):
            self.stack.pop()

    def handle_endtag(self, tag):
        tag = tag.lower()
        if tag in ('script', 'style', 'template', 'noscript') and self.ignored:
            self.ignored -= 1
        for i in range(len(self.stack) - 1, -1, -1):
            if self.stack[i][0] == tag:
                del self.stack[i:]
                break

    def handle_data(self, data):
        if self.ignored:
            return
        for _, items in self.stack:
            for item in items:
                if sum(map(len, item['text'])) < 2000:
                    item['text'].append(data[:2000])

def execute_css(html, rules_json, page_url):
    import json
    try:
        rules = json.loads(rules_json)
        fields = [(f['name'], f['selector']) for f in rules.get('fields', [])
                  if f.get('method') == 'css' and f.get('name') in _FIELDS and isinstance(f.get('selector'), str)
                  and f['selector'] and len(f['selector']) <= 100 and _SELECTOR.fullmatch(f['selector'])]
        if len(fields) > 30:
            return {}
        parser = _Parser(fields, page_url)
        parser.feed(html)
        result = {}
        for name, matches in parser.matches.items():
            values = []
            for match in matches[:21]:
                value = ' '.join(' '.join(match['text']).split())
                href = match['href']
                if name == 'phone' and href.lower().startswith('tel:'):
                    value = href[4:]
                elif name == 'email' and href.lower().startswith('mailto:'):
                    value = href[7:].split('?', 1)[0]
                elif name == 'website' and href:
                    value = urljoin(page_url, href)
                if value and len(value) <= 500 and value not in values:
                    values.append(value)
            # Repeated nodes indicate a listing even when names happen to match.
            if values and len(matches) <= 20 and (name != 'name' or len(matches) == 1):
                result[name] = values
        return result
    except (ValueError, TypeError, KeyError, RecursionError):
        return {}
