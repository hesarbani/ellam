"""Prepare bounded visible page text for an explicitly enabled AI analysis.

This module does not call any AI service or decide whether data may leave the
machine. Callers must obtain the required consent and configure the provider.
"""
from html.parser import HTMLParser
from urllib.parse import urlsplit, urlunsplit
import re

MAX_AI_CONTENT_BYTES = 16_000
MAX_AI_LINE_CHARS = 800
_VOID = {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'}
_EXCLUDE = {'script', 'style', 'template', 'nav', 'footer', 'form', 'textarea', 'select', 'button', 'noscript', 'svg', 'canvas', 'iframe'}
_BLOCK = {'address', 'article', 'br', 'dd', 'div', 'dl', 'dt', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'li', 'p', 'section', 'table', 'td', 'th', 'tr'}
_SECRET = re.compile(r'(?i)\b(?:sk-[A-Za-z0-9_-]{16,}|(?:api[_ -]?key|access[_ -]?token|password|secret)\s*[:=]\s*[^\s,;]{6,})')


def _safe_link(value: str) -> str | None:
    if any(ord(c) < 32 or ord(c) == 127 for c in value):
        return None
    try:
        parsed = urlsplit(value)
        if (parsed.scheme not in ('http', 'https') or not parsed.hostname
                or parsed.username is not None or parsed.password is not None or parsed.port == 0):
            return None
        # Query strings and fragments may contain session identifiers or tokens.
        result = urlunsplit((parsed.scheme, parsed.netloc, parsed.path, '', ''))
        return result if len(result) <= 1000 else None
    except ValueError:
        return None


class _VisibleText(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.stack = []
        self.current = []
        self.lines = []
        self.size = 0

    def flush(self):
        value = ' '.join(' '.join(self.current).split())[:MAX_AI_LINE_CHARS]
        self.current.clear()
        value = _SECRET.sub('[حذف اطلاعات محرمانه]', value)
        if not value or (self.lines and self.lines[-1] == value):
            return
        available = MAX_AI_CONTENT_BYTES - self.size - (1 if self.lines else 0)
        if available <= 0:
            return
        value = value.encode('utf-8')[:available].decode('utf-8', errors='ignore')
        if value:
            self.lines.append(value)
            self.size += len(value.encode('utf-8')) + (1 if len(self.lines) > 1 else 0)

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        style = attrs.get('style') or ''
        hidden = (any(item[1] for item in self.stack) or tag in _EXCLUDE or 'hidden' in attrs
                  or (attrs.get('aria-hidden') or '').strip().lower() == 'true'
                  or bool(re.search(r'(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)', style, re.I)))
        if not hidden and tag in _BLOCK:
            self.flush()
        if tag not in _VOID:
            self.stack.append((tag, hidden))
        if not hidden and tag == 'a':
            link = _safe_link(attrs.get('href') or '')
            if link:
                self.current.append(' [پیوند: ' + link + '] ')

    def handle_data(self, data):
        if (not self.stack or not self.stack[-1][1]) and self.size < MAX_AI_CONTENT_BYTES:
            self.current.append(data[:MAX_AI_LINE_CHARS])
            # Bound memory even if the page omits all block tags.
            if sum(map(len, self.current)) >= MAX_AI_LINE_CHARS * 2:
                self.flush()

    def handle_endtag(self, tag):
        if tag in _VOID:
            return
        for index in range(len(self.stack) - 1, -1, -1):
            if self.stack[index][0] == tag:
                hidden = self.stack[index][1]
                del self.stack[index:]
                if not hidden and tag in _BLOCK:
                    self.flush()
                break


def prepare_ai_content(html: str) -> str:
    parser = _VisibleText()
    parser.feed(html)
    parser.flush()
    return '\n'.join(parser.lines)
