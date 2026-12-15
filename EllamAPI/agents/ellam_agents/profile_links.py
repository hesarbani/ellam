"""Apply approved, simple CSS link rules without fetching or leaving the origin."""
import json
import re
from html.parser import HTMLParser
from urllib.parse import urljoin, urlsplit, urlunsplit

from .profile_css import _SELECTOR

_KINDS = {'detail_link', 'category_link'}
_MAX_LINKS = 200
_VOID = {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input',
         'link', 'meta', 'param', 'source', 'track', 'wbr'}


def _target(page_url, href):
    if not href or href.startswith('#') or any(ord(c) < 32 or ord(c) == 127 for c in href):
        return None
    try:
        basis = urlsplit(page_url)
        target = urlsplit(urljoin(page_url, href))
        if (basis.scheme != 'https' or target.scheme != 'https' or not basis.hostname
                or basis.username is not None or basis.password is not None
                or target.hostname != basis.hostname or target.username is not None
                or target.password is not None or (target.port or 443) != (basis.port or 443)):
            return None
        url = urlunsplit((target.scheme, target.netloc, target.path, target.query, ''))
        if len(url) > 1000 or any(ord(c) < 32 or ord(c) == 127 for c in url):
            return None
        return url
    except ValueError:
        return None


class _LinkParser(HTMLParser):
    def __init__(self, fields, page_url):
        super().__init__(convert_charrefs=True)
        self.fields, self.page_url = fields, page_url
        self.matches = {name: {} for name, _ in fields}
        self.stack, self.current = [], None
        self.nodes = 0

    def handle_starttag(self, tag, attrs):
        self.nodes += 1
        if self.nodes > 50000 or len(self.stack) >= 256:
            raise ValueError('HTML limit exceeded')
        tag = tag.lower()
        attrs = dict(attrs)
        blocked = (bool(self.stack and self.stack[-1][1]) or tag in {'script', 'style', 'template', 'noscript'}
                   or 'hidden' in attrs or (attrs.get('aria-hidden') or '').strip().lower() == 'true'
                   or bool(re.search(r'(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)',
                                     attrs.get('style') or '', re.I)))
        if tag == 'a' and not blocked and self.current is None:
            url = _target(self.page_url, attrs.get('href') or '')
            kinds = []
            for name, selector in self.fields:
                match = _SELECTOR.fullmatch(selector)
                expected = (match.group('tag') or match.group('onlytag') or '').lower()
                suffix = match.group('suffix') or ''
                if (url and (not expected or expected == 'a')
                        and (not suffix.startswith('#') or attrs.get('id') == suffix[1:])
                        and (not suffix.startswith('.') or suffix[1:] in (attrs.get('class') or '').split())):
                    kinds.append(name)
            if kinds:
                self.current = {'url': url, 'kinds': kinds, 'text': [], 'length': 0,
                                'fallback': (attrs.get('aria-label') or attrs.get('title') or '')[:150]}
        elif tag == 'img' and not blocked and self.current:
            self.handle_data((attrs.get('alt') or '')[:150])
        if tag not in _VOID:
            self.stack.append((tag, blocked))

    def handle_data(self, data):
        if self.current and not (self.stack and self.stack[-1][1]):
            remaining = 500 - self.current['length']
            if remaining > 0:
                chunk = data[:remaining]
                self.current['text'].append(chunk)
                self.current['length'] += len(chunk)

    def handle_endtag(self, tag):
        tag = tag.lower()
        if tag == 'a' and self.current:
            item = self.current
            label = ' '.join(' '.join(item['text']).split())[:150] or item['fallback']
            for kind in item['kinds']:
                links = self.matches[kind]
                if len(links) < _MAX_LINKS:
                    links.setdefault(item['url'], {'url': item['url'], 'title': label})
            self.current = None
        for i in range(len(self.stack) - 1, -1, -1):
            if self.stack[i][0] == tag:
                del self.stack[i:]
                break


def execute_link_rules(html, rules_json, page_url):
    """Return bounded observed anchors for approved link fields, never fetched URLs."""
    try:
        rules = json.loads(rules_json)
        raw_fields = rules.get('fields', [])
        if not isinstance(raw_fields, list) or len(raw_fields) > 30:
            return {}
        fields = []
        for field in raw_fields:
            if not isinstance(field, dict):
                return {}
            name, selector = field.get('name'), field.get('selector')
            if (name in _KINDS and field.get('method') == 'css' and isinstance(selector, str)
                    and 0 < len(selector) <= 100 and _SELECTOR.fullmatch(selector)):
                fields.append((name, selector))
        if not fields:
            return {}
        parser = _LinkParser(fields, page_url)
        parser.feed(html)
        return {name: list(matches.values()) for name, matches in parser.matches.items() if matches}
    except (ValueError, TypeError, KeyError, AttributeError, RecursionError):
        return {}
