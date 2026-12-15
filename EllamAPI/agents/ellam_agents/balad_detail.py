"""Read explicitly labeled contact fields of a Balad place page."""
from html.parser import HTMLParser
from urllib.parse import unquote, urlsplit
import re


def extract_balad_contact_fields(html):
    class Parser(HTMLParser):
        def __init__(self):
            super().__init__(convert_charrefs=True)
            self.stack = []
            self.field = None
            self.phones = set()
            self.websites = set()
            self.addresses = set()

        def handle_starttag(self, tag, attrs):
            attrs = dict(attrs)
            classes = set((attrs.get('class') or '').split())
            style = attrs.get('style') or ''
            hidden = (any(x[1] for x in self.stack) or tag in {'script', 'style', 'template', 'footer', 'nav'}
                      or 'hidden' in attrs or (attrs.get('aria-hidden') or '').lower() == 'true'
                      or bool(re.search(r'(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)', style, re.I)))
            if tag not in {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'}:
                self.stack.append((tag, hidden))
            if hidden:
                return
            if tag == 'div' and self.field is None and any(x.startswith('DynamicFields_item__') for x in classes):
                self.field = {'depth': len(self.stack), 'icons': set(), 'links': [], 'text': []}
            if not self.field:
                return
            if tag == 'span':
                self.field['icons'].update(classes & {'balad-icons-phone', 'balad-icons-web', 'balad-icons-gps'})
            elif tag == 'a':
                self.field['links'].append(attrs.get('href') or '')

        def handle_endtag(self, tag):
            if tag in {'area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'param', 'source', 'track', 'wbr'}:
                return
            if self.field and tag == 'div' and len(self.stack) == self.field['depth']:
                if len(self.field['icons']) == 1:
                    if 'balad-icons-gps' in self.field['icons']:
                        address = ' '.join(' '.join(self.field['text']).split())
                        if 1 < len(address) <= 500 and not any(ord(c) < 32 or ord(c) == 127 for c in address):
                            self.addresses.add(address)
                    for href in self.field['links']:
                        if 'balad-icons-phone' in self.field['icons'] and href.lower().startswith('tel:'):
                            from .extraction import normalize_phone
                            value = normalize_phone(unquote(href[4:]).removeprefix('//'))
                            if value:
                                self.phones.add(value)
                        elif 'balad-icons-web' in self.field['icons']:
                            try:
                                parsed = urlsplit(href)
                                if (parsed.scheme in ('http', 'https') and parsed.hostname and parsed.username is None
                                        and parsed.password is None and parsed.port != 0 and len(href) <= 1000
                                        and all(ord(c) >= 32 and ord(c) != 127 for c in href)):
                                    self.websites.add(href)
                            except ValueError:
                                pass
                self.field = None
            for i in range(len(self.stack) - 1, -1, -1):
                if self.stack[i][0] == tag:
                    del self.stack[i:]
                    break

        def handle_data(self, data):
            if self.field and self.stack and not self.stack[-1][1]:
                self.field['text'].append(data)

    parser = Parser()
    parser.feed(html)
    result = {}
    if parser.phones and len(parser.phones) <= 100:
        result['phones'] = sorted(parser.phones)
    if len(parser.websites) == 1:
        result['website'] = next(iter(parser.websites))
    if len(parser.addresses) == 1:
        result['address'] = next(iter(parser.addresses))
    return result
