"""Extract observations from an already supplied, authorized HTML document.

This module deliberately makes no network request and does not decide whether a
contact may be stored or contacted. The caller must enforce the source policy.
"""
from __future__ import annotations

from html.parser import HTMLParser
from urllib.parse import unquote, urlsplit
import json
import re
import math
from .business_images import business_images
from .business_detail import extract_explicit_detail
from .balad_detail import extract_balad_contact_fields
from .identified_business import extract_identified_business
from .crawler import MAX_HTML_BYTES

_DIGITS = str.maketrans("۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩", "01234567890123456789")
# Direction marks and Persian joining marks are formatting, not phone digits.
# Non-breaking spaces commonly occur in copied or HTML-formatted numbers.
_PHONE_FORMATTING = str.maketrans({"\u200e": None, "\u200f": None, "\u061c": None,
                                   "\u200c": None, "\u00a0": " ", "\u202f": " "})
MAX_PHONE_OBSERVATIONS = 100
MAX_JSON_LD_BYTES = 64_000
MAX_JSON_LD_NODES = 1_000
_BUSINESS_TYPES = {"organization", "localbusiness", "https://schema.org/organization",
                   "https://schema.org/localbusiness", "http://schema.org/organization",
                   "http://schema.org/localbusiness", "restaurant", "fastfoodrestaurant",
                   "https://schema.org/restaurant", "https://schema.org/fastfoodrestaurant"}
_VOID_TAGS = {"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"}


class _ObservationParser(HTMLParser):
    def __init__(self, iran_ad: bool = False) -> None:
        super().__init__(convert_charrefs=True)
        self.title_parts: list[str] = []
        self.meta_title: str | None = None
        self.telephones: set[str] = set()
        self.structured_telephones: set[str] = set()
        self.business_count = 0
        self.business_data: dict = {}
        self.categories: set[str] = set()
        self.has_unsupported_category = False
        self.in_title = False
        self.blocked_depth = 0
        self.json_ld_parts: list[str] | None = None
        self.json_ld_size = 0
        self.hidden_tag: str | None = None
        self.hidden_depth = 0
        self.footer_depth = 0
        self.iran_ad = iran_ad
        self.iran_phone_depth = 0
        self.iran_phone_parts: list[str] = []

    def add_phone(self, value: str, structured: bool = False) -> None:
        phone = normalize_phone(value)
        if phone:
            (self.structured_telephones if structured else self.telephones).add(phone)
            if len(self.telephones | self.structured_telephones) > MAX_PHONE_OBSERVATIONS:
                raise ValueError("HTML contains too many distinct phone observations")

    def parse_json_ld(self) -> None:
        try:
            root = json.loads("".join(self.json_ld_parts or []))
        except (ValueError, RecursionError):
            return
        pending = [root]
        count = 0
        while pending:
            node = pending.pop()
            count += 1
            if count > MAX_JSON_LD_NODES:
                raise ValueError("JSON-LD contains too many nodes")
            if isinstance(node, list):
                pending.extend(node)
            elif isinstance(node, dict):
                types = node.get("@type", [])
                if isinstance(types, str):
                    types = [types]
                if isinstance(types, list) and any(isinstance(t, str) and t.strip().lower() in _BUSINESS_TYPES for t in types):
                    self.business_count += 1
                    def clean(value, limit):
                        return " ".join(value.split())[:limit] if isinstance(value, str) else ""
                    def coordinate(value, limit):
                        if isinstance(value, bool): return None
                        try: value = float(value)
                        except (TypeError, ValueError): return None
                        return value if math.isfinite(value) and -limit <= value <= limit else None
                    address = node.get("address")
                    if isinstance(address, dict):
                        address = "، ".join(filter(None, [clean(address.get(x), 200) for x in ("addressRegion", "addressLocality", "streetAddress", "postalCode")]))
                    else:
                        address = clean(address, 500)
                    geo = node.get("geo") if isinstance(node.get("geo"), dict) else {}
                    self.business_data = {"business_name": clean(node.get("name"), 150), "address": address[:500],
                                          "website": clean(node.get("url"), 1000), "email": clean(node.get("email"), 254),
                                          **business_images(node.get("image")),
                                          "latitude": coordinate(geo.get("latitude", node.get("latitude")), 90),
                                          "longitude": coordinate(geo.get("longitude", node.get("longitude")), 180)}
                    values = node.get("telephone", [])
                    if isinstance(values, str):
                        values = [values]
                    if isinstance(values, list):
                        for value in values:
                            if isinstance(value, str):
                                self.add_phone(value, structured=True)
                    categories = node.get("category", [])
                    if isinstance(categories, str):
                        categories = [categories]
                    if isinstance(categories, list):
                        for value in categories:
                            if isinstance(value, str):
                                category = " ".join(value.split())
                                # Do not return a truncated or URL-only category.
                                if 0 < len(category) <= 200 and not re.match(r"https?://", category, re.IGNORECASE):
                                    self.categories.add(category)
                                elif category:
                                    self.has_unsupported_category = True
                            else:
                                # An object or number may carry a conflicting label;
                                # do not silently resolve the remaining strings.
                                self.has_unsupported_category = True
                    else:
                        self.has_unsupported_category = True
                # Only root and explicit graph nodes are observations.
                if "@graph" in node:
                    pending.append(node["@graph"])

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        if self.hidden_tag:
            if tag == self.hidden_tag:
                self.hidden_depth += 1
            return
        attributes = dict(attrs)
        if tag == "footer":
            self.footer_depth += 1
        if self.iran_phone_depth and tag not in _VOID_TAGS:
            self.iran_phone_depth += 1
        style = attributes.get("style") or ""
        hidden = ("hidden" in attributes or (attributes.get("aria-hidden") or "").strip().lower() == "true"
                  or re.search(r"(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)", style, re.IGNORECASE))
        if not self.blocked_depth and hidden:
            if tag not in _VOID_TAGS:
                self.hidden_tag, self.hidden_depth = tag, 1
            return
        if tag == "script" and not self.blocked_depth:
            content_type = (attributes.get("type") or "").split(";", 1)[0].strip().lower()
            if content_type == "application/ld+json":
                self.json_ld_parts = []
                self.json_ld_size = 0
        if tag in {"script", "style", "template"}:
            self.blocked_depth += 1
        if self.blocked_depth:
            return
        if self.iran_ad and not self.footer_depth and tag == "span" and attributes.get("id") == "PhoneLabel" and not self.iran_phone_depth:
            self.iran_phone_depth = 1
            self.iran_phone_parts = []
        if tag == "title":
            self.in_title = True
        if tag == "meta" and self.meta_title is None:
            attributes = dict(attrs)
            name = (attributes.get("property") or attributes.get("name") or "").strip().lower()
            content = attributes.get("content") or ""
            if name == "og:title" and content.strip():
                self.meta_title = content
        # Iran Tejarat ads have an explicit advertiser PhoneLabel; generic
        # tel links elsewhere on the page may belong to other ads or the site.
        if tag == "a" and not self.footer_depth and not self.iran_ad:
            href = dict(attrs).get("href") or ""
            if href.lower().startswith("tel:"):
                self.add_phone(unquote(href[4:]).removeprefix("//"))

    def handle_endtag(self, tag: str) -> None:
        if self.hidden_tag:
            if tag == self.hidden_tag:
                self.hidden_depth -= 1
                if self.hidden_depth == 0:
                    self.hidden_tag = None
            return
        if tag in {"script", "style", "template"} and self.blocked_depth:
            if tag == "script" and self.blocked_depth == 1 and self.json_ld_parts is not None:
                self.parse_json_ld()
                self.json_ld_parts = None
            self.blocked_depth -= 1
            return
        if tag == "title":
            self.in_title = False
        if self.iran_phone_depth and tag not in _VOID_TAGS:
            self.iran_phone_depth -= 1
            if self.iran_phone_depth == 0:
                for value in re.split(r"[,،;؛\n]", "".join(self.iran_phone_parts)):
                    self.add_phone(value)
        if tag == "footer" and self.footer_depth:
            self.footer_depth -= 1

    def handle_data(self, data: str) -> None:
        if self.hidden_tag:
            return
        if self.json_ld_parts is not None and self.blocked_depth == 1:
            self.json_ld_size += len(data.encode("utf-8"))
            if self.json_ld_size > MAX_JSON_LD_BYTES:
                raise ValueError("JSON-LD exceeds size limit")
            self.json_ld_parts.append(data)
        if self.in_title and not self.blocked_depth:
            self.title_parts.append(data)
        if self.iran_phone_depth and not self.blocked_depth:
            self.iran_phone_parts.append(data)


def normalize_phone(value: str) -> str | None:
    """Keep an explicit phone as digits and optional leading +; do not guess a country."""
    text = value.translate(_DIGITS).translate(_PHONE_FORMATTING).strip()
    if not re.fullmatch(r"\+?[0-9 ()\-.]{7,30}", text):
        return None
    digits = re.sub(r"[^0-9]", "", text)
    return ("+" if text.startswith("+") else "") + digits if 7 <= len(digits) <= 15 else None


def extract_observation(html: str, source_url: str) -> dict:
    if len(html.encode("utf-8")) > MAX_HTML_BYTES:
        raise ValueError("HTML exceeds the size limit")
    # urlsplit silently strips some control characters, so check the original
    # value before accepting it as the provenance of an observation.
    if any(ord(char) < 32 or ord(char) == 127 for char in source_url):
        raise ValueError("A valid HTTP(S) source URL without credentials is required")
    try:
        parsed_url = urlsplit(source_url)
        hostname = parsed_url.hostname
        port = parsed_url.port  # Access validates syntax and range.
    except ValueError as exc:
        raise ValueError("A valid HTTP(S) source URL without credentials is required") from exc
    if (parsed_url.scheme not in {"http", "https"} or not hostname or port == 0
            or parsed_url.username is not None or parsed_url.password is not None):
        raise ValueError("A valid HTTP(S) source URL without credentials is required")
    iran_ad = (hostname.lower().rstrip('.') == 'iran-tejarat.com'
               and re.fullmatch(r'/Ads[0-9]+/[0-9]+\.html', parsed_url.path, re.IGNORECASE) is not None)
    balad_detail = hostname.lower().rstrip('.') == 'balad.ir' and parsed_url.path.startswith('/p/')
    parser = _ObservationParser(iran_ad=iran_ad)
    parser.feed(html)
    explicit_detail = extract_explicit_detail(html, source_url)
    identified_detail = extract_identified_business(html, source_url) if not explicit_detail and not balad_detail else {}
    identified_phones = identified_detail.pop('_structured_phones', [])
    identified_category = (identified_detail or explicit_detail).pop('_structured_category', None)
    phones = sorted((set() if balad_detail else parser.telephones) | (parser.structured_telephones if parser.business_count == 1 else set()))
    # A source-specific detail may also contain an unrelated directory operator.
    # Do not fill missing fields from that operator's structured metadata.
    if explicit_detail:
        phones = sorted(parser.telephones)
    path_phone = None
    # Asnafyab publishes the contact number in the detail page's numeric path.
    # Use it only after the page itself identifies one business via its self-link;
    # keep the digits exactly as published, without inventing an area code.
    if (hostname.lower().rstrip('.') == 'asnafyab.ir' and explicit_detail
            and re.fullmatch(r'/(?:[0-9]{8}|[0-9]{10,11})/?', parsed_url.path)):
        path_phone = parsed_url.path.strip('/')
        phones = sorted(set(phones) | {path_phone})
    if identified_detail:
        phones = sorted({phone for value in identified_phones if (phone := normalize_phone(value))})
    title = " ".join(" ".join(parser.title_parts).split())
    if not title and parser.meta_title:
        title = " ".join(parser.meta_title.split())
    generic = parser.business_count == 1 and not (explicit_detail or identified_detail)
    result = {
        "source_url": source_url,
        "title": title[:300],
        # A generic Organisation on a homepage or listing can describe the
        # site operator. Only the known POI route plus one explicit business
        # record is sufficiently specific for automatic ingestion.
        "is_business_detail": bool(explicit_detail or identified_detail) or (hostname.lower().rstrip('.') == 'balad.ir'
                               and parsed_url.path.startswith('/p/')
                               and parser.business_count == 1
                               and bool(parser.business_data.get('business_name'))),
        "phones": phones,
        # Conflicting labels remain unresolved rather than guessing which
        # business, category, or advertised item is the intended one.
        "category": next(iter(parser.categories)) if generic and len(parser.categories) == 1 and not parser.has_unsupported_category else None,
        "contact_permission": "unknown",
        "storage_permission": "requires_policy_check",
        **(parser.business_data if generic else {}),
        **identified_detail,
        **explicit_detail,
    }
    if balad_detail and result['is_business_detail']:
        result.update(extract_balad_contact_fields(html))
    if identified_category:
        result['category'] = identified_category
        result['category_paths'] = [[{'name': identified_category, 'url': None}]]
    result['phone_evidence'] = []
    for phone in result['phones']:
        if phone == path_phone:
            kind = 'source_path'
        elif identified_detail or 'phones' in explicit_detail:
            kind = 'structured'
        elif iran_ad or (balad_detail and phone not in parser.structured_telephones):
            kind = 'detail'
        elif phone in parser.telephones:
            kind = 'tel'
        else:
            kind = 'structured'
        result['phone_evidence'].append({'phone': phone, 'kind': kind})
    result['category_evidence'] = [{'name': result['category'], 'kind': 'structured'}] if result['category'] else []
    return result
