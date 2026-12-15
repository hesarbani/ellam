"""Bounded navigation primitives for a future durable Divar session worker.

No queue ownership, scheduling or persistence is performed here. The caller
must hold the profile lock and a valid job lease for each observation.
"""
from __future__ import annotations

from urllib.parse import urlsplit

from .browser_session import _ad_url, _visible_verification_challenge, emit, observe_ad_page
from .divar_listing import discover_visible_links
from .divar_listing_browser import listing_url, observe_listing


class ContinuousNavigation:
    def __init__(self, page, guard):
        self.page = page
        self.guard = guard
        self.current_listing = None

    def open_listing(self, url: str) -> dict:
        if not listing_url(url):
            return {'status': 'failed', 'error_code': 'URL_NOT_ALLOWED'}
        # A failed navigation must never leave the old listing authorized.
        self.current_listing = None
        if self.guard.reason:
            return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
        response = self.page.goto(url, wait_until='domcontentloaded', timeout=30000)
        if self.guard.reason:
            return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
        if response is None or response.status != 200 or self.page.url.rstrip('/') != url.rstrip('/'):
            return {'status': 'failed', 'error_code': 'LISTING_NAVIGATION_FAILED'}
        if _visible_verification_challenge(self.page):
            self.guard.observe_challenge()
            return {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}
        result = observe_listing(self.page, guard=self.guard)
        if result.get('error_code') == 'LISTING_ACCESS_CHALLENGE':
            self.guard.observe_challenge()
        self.current_listing = url if result.get('status') == 'completed' else None
        return result

    def _matching_ad_links(self, url: str):
        target_id = urlsplit(url).path.rstrip('/').split('/')[-1]
        links = self.page.locator('main a[href]:visible')
        hrefs = links.evaluate_all('nodes => nodes.slice(0, 5000).map(node => node.getAttribute("href"))')
        matches = []
        for index, href in enumerate(hrefs):
            observed = discover_visible_links([href], 1)['advertisements']
            if observed and urlsplit(observed[0]).path.rstrip('/').split('/')[-1] == target_id:
                matches.append(index)
        return links, matches

    def preflight_ad(self, url: str) -> dict:
        """Inspect the active listing only; do not navigate or request contact."""
        if not _ad_url(url):
            return {'status': 'failed', 'error_code': 'URL_NOT_ALLOWED'}
        if self.guard.reason:
            return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
        if self.current_listing is None or self.page.url.rstrip('/') != self.current_listing.rstrip('/'):
            return {'status': 'failed', 'error_code': 'CONTINUOUS_INVALID_NAVIGATION'}
        if _visible_verification_challenge(self.page):
            self.current_listing = None
            self.guard.observe_challenge()
            return {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}
        # A listing may remove cards outside the viewport. Search the current
        # position and the same bounded range used during discovery; never open
        # an ad or claim that the rest of the site has been searched.
        for step in range(5):
            if self.guard.reason:
                return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
            if self.page.url.rstrip('/') != self.current_listing.rstrip('/'):
                self.current_listing = None
                return {'status': 'failed', 'error_code': 'CONTINUOUS_INVALID_NAVIGATION'}
            if _visible_verification_challenge(self.page):
                self.current_listing = None
                self.guard.observe_challenge()
                return {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}
            _, matches = self._matching_ad_links(url)
            if self.guard.reason:
                return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
            if matches:
                return {'status': 'completed', 'visible': len(matches) == 1}
            if step == 4:
                break
            if step == 0:
                self.page.evaluate('window.scrollTo(0, 0)')
            else:
                self.page.evaluate('window.scrollBy(0, Math.max(window.innerHeight * 0.8, 400))')
            self.page.wait_for_timeout(800)
        return {'status': 'completed', 'visible': False}

    def open_ad(self, url: str, reveal_contact: bool = True) -> int:
        if not _ad_url(url) or self.current_listing is None or self.page.url.rstrip('/') != self.current_listing.rstrip('/'):
            raise ValueError('The ad must be opened from the current listing')
        if self.guard.reason:
            raise RuntimeError('Browser access has stopped')
        if _visible_verification_challenge(self.page):
            self.current_listing = None
            self.guard.observe_challenge()
            emit('failed', 'BROWSER_ACCESS_CHALLENGE')
            return 1
        links, matches = self._matching_ad_links(url)
        if len(matches) != 1:
            raise ValueError('Ad is missing or ambiguous in the visible listing')
        # Invalidate before the click: timeouts or unexpected redirects may
        # already have moved the page even if Playwright raises an exception.
        self.current_listing = None
        with self.page.expect_navigation(wait_until='domcontentloaded', timeout=30000) as navigation:
            links.nth(matches[0]).click(timeout=10000)
        return observe_ad_page(self.page, url, self.guard, reveal_contact,
                               already_navigated=True, navigation_response=navigation.value)

    def return_to_listing(self, url: str) -> dict:
        if not listing_url(url):
            return {'status': 'failed', 'error_code': 'URL_NOT_ALLOWED'}
        self.current_listing = None
        if self.guard.reason:
            return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
        response = self.page.go_back(wait_until='domcontentloaded', timeout=30000)
        if self.guard.reason:
            return {'status': 'failed', 'error_code': 'BROWSER_' + self.guard.reason}
        # A same-document SPA history change returns None; a real HTTP
        # response, if present, must still be successful.
        if (response is not None and response.status != 200) or self.page.url.rstrip('/') != url.rstrip('/'):
            return {'status': 'failed', 'error_code': 'LISTING_NAVIGATION_FAILED'}
        if _visible_verification_challenge(self.page):
            self.guard.observe_challenge()
            return {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}
        result = observe_listing(self.page, guard=self.guard)
        if result.get('error_code') == 'LISTING_ACCESS_CHALLENGE':
            self.guard.observe_challenge()
        self.current_listing = url if result.get('status') == 'completed' else None
        return result
