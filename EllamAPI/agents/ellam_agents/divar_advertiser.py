"""Conservative advertiser classification from explicit ad-associated fields.

This module does not fetch pages. Callers must supply only labeled fields
observed on the specific advertisement and retain their own provenance.
It does not determine legal personality, ownership, or whether the claim is true.
"""
from __future__ import annotations

import re
import unicodedata
from collections.abc import Iterable, Mapping


def _normalize(value: object) -> str:
    if not isinstance(value, str) or len(value) > 200:
        return ""
    value = unicodedata.normalize("NFKC", value).casefold()
    value = value.translate(str.maketrans({"ي": "ی", "ك": "ک", "\u200c": " "}))
    return re.sub(r"\s+", " ", value).strip(" :：\t\r\n")


_LABELS = frozenset({
    "نوع آگهی دهنده", "نوع آگهی گذار", "نوع فروشنده", "نوع حساب",
    "نوع صاحب آگهی", "seller_type", "advertiser_type", "account_type",
})
_PERSON = frozenset({"شخصی", "آگهی دهنده شخصی", "فروشنده شخصی", "personal", "individual"})
_BUSINESS = frozenset({"تجاری", "حساب تجاری", "کسب و کار", "فروشگاه", "شرکتی", "business", "commercial"})


def classify_advertiser(fields: Iterable[Mapping[str, object]]) -> dict[str, object]:
    """Return person/business only for unambiguous exact labeled evidence.

    Unknown includes absent, ambiguous, conflicting, unsupported, or malformed
    evidence. The returned evidence codes contain no contact or account data.
    """
    if isinstance(fields, (str, bytes, Mapping)):
        return {"kind": "unknown", "reason": "invalid_fields", "evidence": []}
    found: set[str] = set()
    try:
        for index, field in enumerate(fields):
            if index >= 100:
                return {"kind": "unknown", "reason": "too_many_fields", "evidence": []}
            if not isinstance(field, Mapping):
                continue
            label, value = _normalize(field.get("label")), _normalize(field.get("value"))
            if label not in _LABELS:
                continue
            if value in _PERSON:
                found.add("person")
            elif value in _BUSINESS:
                found.add("business")
    except TypeError:
        return {"kind": "unknown", "reason": "invalid_fields", "evidence": []}
    if len(found) > 1:
        return {"kind": "unknown", "reason": "conflicting_evidence", "evidence": ["explicit_person_type", "explicit_business_type"]}
    if not found:
        return {"kind": "unknown", "reason": "no_explicit_evidence", "evidence": []}
    kind = found.pop()
    return {"kind": kind, "reason": "explicit_advertiser_type", "evidence": [f"explicit_{kind}_type"]}
