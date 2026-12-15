"""Validate explicitly associated Divar professional-profile evidence.

This module does not fetch profiles or infer association from a random link.
The caller must inspect the *current ad*, and only mark a candidate as
``advertiser`` when the visible link belongs to its seller/profile section.
"""
from __future__ import annotations

import re
import unicodedata
from urllib.parse import urljoin, urlsplit


def visible_professional_profile(page, ad_url: str) -> dict:
    """Observe the specific visible Divar seller row in the current ad's main.

    A recommendation, navigation, or hidden row is never seller evidence.
    The page's URL must still be the requested ad; a redirect or navigation
    while observing cannot be attributed to the old ad.
    """
    if page.url.rstrip('/') != ad_url.rstrip('/'):
        return professional_profile_evidence(ad_url, [])
    ad_id = urlsplit(ad_url).path.rstrip('/').split('/')[-1]
    candidates = page.evaluate('''adId => {
      const visible = el => {
        if (!el || !el.getClientRects().length) return false;
        for (let node = el; node; node = node.parentElement) {
          const style = getComputedStyle(node);
          if (style.display === 'none' || style.visibility !== 'visible' || Number(style.opacity) === 0) return false;
        }
        return true;
      };
      const main = document.querySelector('main');
      if (!main) return [];
      const articles = main.querySelectorAll(':scope > article');
      if (articles.length !== 1) return [];
      const article = articles[0];
      const result = [];
      for (const anchor of article.querySelectorAll('a[href]')) {
        if (result.length >= 40) return [];
        if (!visible(anchor) || anchor.closest('aside, nav, footer, [role="complementary"]')) continue;
        let excluded = false;
        for (let node = anchor; node && node !== article; node = node.parentElement) {
          if (/(recommend|suggest|related|similar)/i.test((node.id || '') + ' ' + (node.className || ''))) { excluded = true; break; }
        }
        if (excluded) continue;
        const row = anchor.querySelector('.kt-event-row, .kt-event-card');
        const title = row && row.querySelector('p.kt-event-row__text--title, p.kt-event-card__title');
        const sup = row && row.querySelector('p.kt-event-row__text--superscription, p.kt-event-card__subtitle');
        if (!row || !title || !sup || !visible(title) || !visible(sup)) continue;
        const label = (sup.innerText || '').replace(/[\\u200c\\s]+/g, ' ').trim();
        if (label !== 'همه آگهی ها') continue;
        result.push({ad_id: adId, href: anchor.getAttribute('href'), visible: true,
          association: 'advertiser', business_name: (title.innerText || '').slice(0, 161)});
      }
      return result;
    }''', ad_id)
    if page.url.rstrip('/') != ad_url.rstrip('/'):
        return professional_profile_evidence(ad_url, [])
    return professional_profile_evidence(ad_url, candidates)


def _name(value: object) -> str | None:
    if not isinstance(value, str) or not 1 <= len(value) <= 160:
        return None
    name = re.sub(r"\s+", " ", unicodedata.normalize("NFKC", value)).strip()
    normalized = name.translate(str.maketrans({"ي": "ی", "ك": "ک", "\u200c": " "})).casefold()
    normalized = re.sub(r"\s+", " ", normalized).strip(" :：")
    if (len(name) < 2 or any(ord(c) < 32 or ord(c) == 127 for c in name)
            or normalized in {"مشاهده", "مشاهده فروشگاه", "مشاهده کسب و کار", "فروشگاه", "پروفایل", "پروفایل فروشنده", "مشاهده پروفایل", "اطلاعات فروشنده", "همه آگهی ها", "آگهی های فروشنده", "profile", "view profile"}
            or not any(c.isalpha() for c in name)):
        return None
    return name


def professional_profile_evidence(ad_url: object, candidates: object) -> dict:
    """Return a business signal from one unambiguous attached profile.

    Candidates are bounded dicts containing ``ad_id``, ``href``, ``visible``,
    ``association`` (must be "advertiser"), and optional ``business_name``.
    A business name must come from an explicitly identified seller name element,
    not an arbitrary link caption or the advertisement title. Unsupported or
    ambiguous data are unknown. This does not establish legal personality.
    """
    unknown = {"kind": "unknown", "reason": "no_pro_profile_evidence", "evidence": []}
    if not isinstance(ad_url, str) or not isinstance(candidates, list) or len(candidates) > 40:
        return unknown
    try:
        ad = urlsplit(ad_url)
        if (ad.scheme != "https" or ad.netloc != "divar.ir" or ad.query or ad.fragment
                or not re.fullmatch(r"/v/[^/]+/[A-Za-z0-9_-]{1,80}/?", ad.path)):
            return unknown
        ad_id = ad.path.rstrip("/").split("/")[-1]
        profiles: dict[str, set[str]] = {}
        for item in candidates:
            if not isinstance(item, dict) or item.get("visible") is not True or item.get("association") != "advertiser" or item.get("ad_id") != ad_id:
                continue
            href = item.get("href")
            if not isinstance(href, str) or len(href) > 256 or any(ord(c) < 32 for c in href):
                continue
            target = urlsplit(urljoin("https://divar.ir/", href))
            if (target.scheme != "https" or target.netloc != "divar.ir" or target.query or target.fragment
                    or not re.fullmatch(r"/pro/[A-Za-z0-9_-]{1,80}/?", target.path)):
                continue
            profile = "https://divar.ir" + target.path.rstrip("/")
            names = profiles.setdefault(profile, set())
            name = _name(item.get("business_name"))
            if name:
                names.add(name)
        if len(profiles) != 1:
            return unknown
        profile, names = next(iter(profiles.items()))
        # Multiple conflicting names are not an excuse to choose one arbitrarily.
        return {"kind": "business", "reason": "attached_professional_profile",
                "evidence": ["attached_professional_profile"], "profile_url": profile,
                "business_name": next(iter(names)) if len(names) == 1 else None}
    except (ValueError, TypeError):
        return unknown
