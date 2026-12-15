"""Extract explicitly visible Divar ad location without requesting more data.

Location text may be an approximate neighbourhood, not a postal address. Map
viewport centres are deliberately ignored: they need not indicate an ad pin.
"""
from __future__ import annotations

import math
import re
import json
from html.parser import HTMLParser
from urllib.parse import parse_qs, urlsplit

_DIGITS = str.maketrans('۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩', '01234567890123456789')
_AD_META = re.compile(r'^(?:(?:دیروز|پریروز)|(?:لحظاتی|(?:[\d۰-۹٠-٩]+|چند)\s*(?:ثانیه|دقیقه|ساعت|روز|هفته|ماه|سال))\s*پیش)\s+در\s+(.+)$')
_PAIR = re.compile(r'^\s*([-+]?\d+(?:\.\d+)?)\s*,\s*([-+]?\d+(?:\.\d+)?)\s*$')
_STATE_ASSIGNMENT = re.compile(r'(?<![\w$.])window\.__PRELOADED_STATE__\s*=\s*')
_MAX_HTML_CHARS = 8_000_000


def _text(value: object, max_len: int = 300) -> str:
    if not isinstance(value, str) or len(value) > 1000:
        return ''
    text = re.sub(r'\s+', ' ', value).strip()
    return text if len(text) <= max_len else ''


def _pair(lat: object, lon: object) -> tuple[float, float] | None:
    try:
        if isinstance(lat, bool) or isinstance(lon, bool):
            return None
        a = float(str(lat).translate(_DIGITS))
        b = float(str(lon).translate(_DIGITS))
        if not math.isfinite(a) or not math.isfinite(b) or abs(a) > 90 or abs(b) > 180:
            return None
        return a, b
    except (TypeError, ValueError, OverflowError):
        return None


def _map_link_pair(value: object) -> tuple[float, float] | None:
    if not isinstance(value, str) or len(value) > 2000:
        return None
    try:
        url = urlsplit(value)
        if url.scheme != 'https' or url.username or url.password or url.port not in (None, 443):
            return None
        if url.hostname not in {'maps.google.com', 'www.google.com', 'maps.google.ir', 'map.divarcdn.com'}:
            return None
        # A query target/marker is evidence of a point. "center" and /@lat,lng
        # describe a viewport and must not be presented as the exact pin.
        query = parse_qs(url.query, max_num_fields=50)
        candidates = []
        for key in ('q', 'query', 'markers'):
            for raw in query.get(key, []):
                candidate = raw.rsplit('|', 1)[-1].translate(_DIGITS)
                match = _PAIR.fullmatch(candidate)
                if match:
                    result = _pair(*match.groups())
                    if result is not None:
                        candidates.append(result)
        return candidates[0] if candidates and len(set(candidates)) == 1 else None
    except ValueError:
        return None


def exact_widget_points(widgets: object) -> list[dict[str, float]]:
    """Read exact points from decoded ad-specific MapRowData widgets only.

    The caller must bind the decoded widgets to the currently observed ad and
    confirm the map is visible. Approximate/unknown location types are ignored.
    """
    if not isinstance(widgets, list) or len(widgets) > 100:
        return []
    points = []
    for widget in widgets:
        if not isinstance(widget, dict) or widget.get('@type') != 'type.googleapis.com/widgets.MapRowData':
            continue
        location = widget.get('location')
        if not isinstance(location, dict) or location.get('type') != 'EXACT':
            continue
        exact = location.get('exact_data')
        point = exact.get('point') if isinstance(exact, dict) else None
        if not isinstance(point, dict):
            continue
        pair = _pair(point.get('latitude'), point.get('longitude'))
        if pair is not None:
            points.append({'lat': pair[0], 'lng': pair[1]})
    return points


def navigation_location(html: object, ad_url: str, final_url: str) -> dict:
    """Extract exact map data from bounded initial HTML for this ad only.

    No JavaScript runs. Rejects multiple assignments and mismatched post or
    per-widget tokens. The caller should only pass a successful navigation
    response from the browser already used to observe the ad.
    """
    empty = {'latitude': None, 'longitude': None}
    if not isinstance(html, str) or len(html) > _MAX_HTML_CHARS:
        return empty
    try:
        requested, current = urlsplit(ad_url), urlsplit(final_url)
        wanted_id = requested.path.rstrip('/').split('/')[-1]
        if (requested.scheme != 'https' or current.scheme != 'https' or
                requested.hostname != 'divar.ir' or current.hostname != 'divar.ir' or
                not requested.path.startswith('/v/') or not current.path.startswith('/v/') or
                not re.fullmatch(r'[A-Za-z0-9_-]{1,100}', wanted_id) or
                current.path.rstrip('/').split('/')[-1] != wanted_id):
            return empty

        class _ScriptParser(HTMLParser):
            def __init__(self):
                super().__init__(convert_charrefs=False)
                self.inside = False
                self.chunks = []
                self.matches = []
                self.script_count = 0

            def handle_starttag(self, tag, attrs):
                if tag == 'script':
                    self.inside = True
                    self.chunks = []
                    self.script_count += 1

            def handle_data(self, data):
                if self.inside:
                    self.chunks.append(data)

            def handle_endtag(self, tag):
                if tag == 'script' and self.inside:
                    self.inside = False
                    script = ''.join(self.chunks)
                    for match in _STATE_ASSIGNMENT.finditer(script):
                        self.matches.append((script, match.end()))
                    self.chunks = []

        parser = _ScriptParser()
        parser.feed(html)
        if parser.script_count > 1000 or len(parser.matches) != 1:
            return empty
        script, offset = parser.matches[0]
        state, end = json.JSONDecoder().raw_decode(script, offset)
        if not isinstance(state, dict) or script[end:].lstrip()[:1] not in (';', ''):
            return empty
        current_post = state.get('currentPost')
        post = current_post.get('post') if isinstance(current_post, dict) else None
        if not isinstance(post, dict) or post.get('token') != wanted_id:
            return empty
        sections = post.get('sections')
        maps = sections.get('MAP') if isinstance(sections, dict) else None
        if not isinstance(maps, list) or len(maps) > 10:
            return empty
        widgets = []
        for item in maps:
            dto = item.get('dto') if isinstance(item, dict) else None
            action = dto.get('action_log') if isinstance(dto, dict) else None
            server = action.get('server_side_info') if isinstance(action, dict) else None
            info = server.get('info') if isinstance(server, dict) else None
            if isinstance(info, dict) and info.get('post_token') == wanted_id:
                widgets.append(dto.get('data'))
        result = extract_visible_location([], [], exact_widget_points(widgets), [])
        return {key: result[key] for key in ('latitude', 'longitude')}
    except (ValueError, TypeError, RecursionError, OverflowError):
        return empty


def extract_visible_location(metadata: object, labeled_addresses: object, points: object, map_links: object, descriptions: object = None) -> dict:
    """Use only bounded, page-visible evidence; discard conflicting values."""
    locations: set[str] = set()
    if isinstance(metadata, list):
        for value in metadata[:50]:
            value = _text(value)
            match = _AD_META.fullmatch(value)
            if match:
                location = _text(match.group(1))
                if location:
                    locations.add(location)
    addresses: set[str] = set()
    if isinstance(labeled_addresses, list):
        for field in labeled_addresses[:50]:
            if isinstance(field, dict) and _text(field.get('label')) in {'آدرس', 'نشانی'}:
                address = _text(field.get('value'), 500)
                if address:
                    addresses.add(address)
    # Free text is accepted only when the seller explicitly labels an address.
    # A reference such as "آدرس در اطلاعات فروشگاه است" is not an address.
    if isinstance(descriptions, list):
        for description in descriptions[:5]:
            if not isinstance(description, str) or len(description) > 20000:
                continue
            lines = description.splitlines()[:200]
            for index, line in enumerate(lines):
                match = re.match(r'^\s*(?:آدرس|نشانی)\s*[:：]\s*(.*?)\s*$', line)
                if not match:
                    continue
                value = match.group(1)
                if not value and index + 1 < len(lines):
                    value = lines[index + 1]
                value = _text(value, 500)
                if (value and len(value) >= 5 and not re.search(r'(?i)https?://|www\.|(?:۰|0|\+98)[۰-۹٠-٩0-9\s-]{9,}', value)
                        and not re.search(r'اطلاعات\s+فروشگاه|درج\s+شده|توضیحات|تماس\s+بگیرید', value)):
                    addresses.add(value)
    coordinates: set[tuple[float, float]] = set()
    if isinstance(points, list):
        for point in points[:50]:
            if isinstance(point, dict):
                pair = _pair(point.get('lat'), point.get('lng'))
                if pair:
                    coordinates.add(pair)
    if isinstance(map_links, list):
        for link in map_links[:50]:
            pair = _map_link_pair(link)
            if pair:
                coordinates.add(pair)
    location = next(iter(locations)) if len(locations) == 1 else None
    address = next(iter(addresses)) if len(addresses) == 1 else None
    if not addresses and location:
        address = 'موقعیت تقریبی: ' + location
    coordinate = next(iter(coordinates)) if len(coordinates) == 1 else None
    return {'location_text': location, 'address': address,
            'latitude': coordinate[0] if coordinate else None,
            'longitude': coordinate[1] if coordinate else None}


def visible_location(page, ad_url: str) -> dict:
    """Read visible ad DOM only. Does not navigate, click, or send requests."""
    requested = urlsplit(ad_url)
    current = urlsplit(page.url)
    wanted_id = requested.path.rstrip('/').split('/')[-1]
    if (requested.scheme != 'https' or requested.hostname != 'divar.ir' or
            current.scheme != 'https' or current.hostname != 'divar.ir' or
            not requested.path.startswith('/v/') or not current.path.startswith('/v/') or
            not re.fullmatch(r'[A-Za-z0-9_-]{1,100}', wanted_id) or
            current.path.rstrip('/').split('/')[-1] != wanted_id):
        return extract_visible_location([], [], [], [])
    evidence = page.evaluate(r'''wantedId => {
      const main = document.querySelector('main');
      if (!main) return {};
      const visible = el => !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length);
      const metadata = [...main.querySelectorAll('p, span, time, div')].slice(0, 3000)
        .filter(visible).map(el => el.innerText?.trim())
        .filter(text => text && text.length <= 300 && /(?:پیش|دیروز|پریروز)\s+در\s+/.test(text)).slice(0, 50);
      const labeledAddresses = [...main.querySelectorAll('dt')].filter(visible).slice(0, 50)
        .map(el => ({label: el.innerText, value: el.nextElementSibling?.innerText}));
      const descriptions = [...main.querySelectorAll('article .kt-description-row__text')].filter(visible)
        .slice(0, 5).map(el => (el.innerText || '').slice(0, 20000));
      const maps = [...main.querySelectorAll('a[href], [data-lat][data-lng]')].filter(visible).slice(0, 200);
      // Only a bounded, scalar subset of this ad's own map widget is read.
      // Never return the whole hydration state or another post's map.
      const post = window.__PRELOADED_STATE__?.currentPost?.post;
      const sections = post?.token === wantedId ? post?.sections?.MAP : null;
      const mapWidgets = Array.isArray(sections) && sections.length <= 10
        ? sections.flatMap(section => {
            const dto = section?.dto, data = dto?.data, loc = data?.location;
            if (dto?.action_log?.server_side_info?.info?.post_token !== wantedId ||
                data?.['@type'] !== 'type.googleapis.com/widgets.MapRowData' || loc?.type !== 'EXACT') return [];
            const point = loc?.exact_data?.point;
            if (!point || !['string', 'number'].includes(typeof point.latitude) ||
                !['string', 'number'].includes(typeof point.longitude)) return [];
            return [{'@type': data['@type'], location: {type: 'EXACT', exact_data: {point:
              {latitude: point.latitude, longitude: point.longitude}}}}];
          }) : [];
      return {metadata, labeledAddresses, descriptions, mapWidgets,
        points: maps.filter(el => el.hasAttribute('data-lat') && el.hasAttribute('data-lng') &&
          el.closest('[class*="map" i], [id*="map" i], [aria-label*="نقشه"]'))
          .map(el => ({lat: el.getAttribute('data-lat'), lng: el.getAttribute('data-lng')})),
        mapLinks: maps.filter(el => el.tagName === 'A').map(el => el.href)};
    }''', wanted_id)
    if not isinstance(evidence, dict):
        evidence = {}
    points = evidence.get('points') if isinstance(evidence.get('points'), list) else []
    points = points[:50] + exact_widget_points(evidence.get('mapWidgets'))
    return extract_visible_location(evidence.get('metadata'), evidence.get('labeledAddresses'),
                                    points, evidence.get('mapLinks'), evidence.get('descriptions'))
