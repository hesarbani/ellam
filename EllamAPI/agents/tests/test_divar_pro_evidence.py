import unittest

from ellam_agents.divar_pro_evidence import professional_profile_evidence, visible_professional_profile


class DivarProEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.ad = "https://divar.ir/v/sample/gah-2Zzd"
        self.candidate = {"ad_id": "gah-2Zzd", "href": "/pro/NQLTODSU", "visible": True,
                          "association": "advertiser", "business_name": "فروشگاه نمونه"}

    def test_explicit_attached_profile_and_name(self):
        result = professional_profile_evidence(self.ad, [self.candidate])
        self.assertEqual(result["kind"], "business")
        self.assertEqual(result["profile_url"], "https://divar.ir/pro/NQLTODSU")
        self.assertEqual(result["business_name"], "فروشگاه نمونه")

    def test_name_is_optional_and_generic_name_is_rejected(self):
        candidate = dict(self.candidate, business_name="مشاهده فروشگاه")
        result = professional_profile_evidence(self.ad, [candidate])
        self.assertEqual(result["kind"], "business")
        self.assertIsNone(result["business_name"])

    def test_recommendations_hidden_and_wrong_ad_do_not_count(self):
        for candidate in (dict(self.candidate, association="recommendation"),
                          dict(self.candidate, visible=False), dict(self.candidate, ad_id="other")):
            self.assertEqual(professional_profile_evidence(self.ad, [candidate])["kind"], "unknown")

    def test_rejects_external_credentials_query_and_invalid_path(self):
        for href in ("https://evil.example/pro/NQLTODSU", "//divar.ir.evil.example/pro/NQLTODSU",
                     "https://user@divar.ir/pro/NQLTODSU", "/pro/NQLTODSU?x=1",
                     "/pro/NQLTODSU/other", "javascript:alert(1)"):
            self.assertEqual(professional_profile_evidence(self.ad, [dict(self.candidate, href=href)])["kind"], "unknown")

    def test_conflicting_profiles_are_unknown_and_names_ambiguous(self):
        other = dict(self.candidate, href="/pro/other")
        self.assertEqual(professional_profile_evidence(self.ad, [self.candidate, other])["kind"], "unknown")
        other = dict(self.candidate, business_name="نام دیگر")
        result = professional_profile_evidence(self.ad, [self.candidate, other])
        self.assertEqual(result["kind"], "business")
        self.assertIsNone(result["business_name"])

    def test_invalid_inputs_are_unknown(self):
        for url, candidates in ((self.ad, None), (self.ad, [{}] * 41),
                                ("https://evil.example/v/a/gah-2Zzd", [self.candidate])):
            self.assertEqual(professional_profile_evidence(url, candidates)["kind"], "unknown")


try:
    from playwright.sync_api import sync_playwright
except ImportError:
    sync_playwright = None


@unittest.skipIf(sync_playwright is None, "Playwright is not installed")
class DivarProDomTests(unittest.TestCase):
    def test_real_estate_event_card_is_linked_to_advertiser(self):
        markup = '''<main><article><h1>آگهی ملک</h1>
        <a href="/pro/WqKyuxaD"><label class="kt-event-card"><div class="kt-event-card__info">
          <p class="kt-event-card__title">دپارتمان املاک کادوس</p>
          <p class="kt-event-card__subtitle">همه آگهی‌ها</p></div></label></a>
        <aside><a href="/pro/other"><label class="kt-event-card"><p class="kt-event-card__title">پیشنهاد دیگر</p>
          <p class="kt-event-card__subtitle">همه آگهی‌ها</p></label></a></aside></article></main>'''
        url = "https://divar.ir/v/sample/waTQC7WZ"
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="msedge", headless=True)
            page = browser.new_page()
            page.route("**/*", lambda route: route.fulfill(status=200, content_type="text/html; charset=utf-8", body=markup))
            page.goto(url)
            result = visible_professional_profile(page, url)
            self.assertEqual(result.get("business_name"), "دپارتمان املاک کادوس")
            self.assertEqual(result.get("profile_url"), "https://divar.ir/pro/WqKyuxaD")
            browser.close()

    def test_dom_fixture_ignores_recommendations_and_hidden_rows(self):
        markup = '''<main><article><h1>آگهی نمونه</h1>
        <a href="/pro/NQLTODSU"><div class="kt-event-row">
          <p class="kt-event-row__text--title">لوازم خانگی پارس خزر</p>
          <p class="kt-event-row__text--superscription">همه آگهی‌ها</p></div></a>
        <aside><a href="/pro/wrong"><div class="kt-event-row">
          <p class="kt-event-row__text--title">پیشنهاد</p>
          <p class="kt-event-row__text--superscription">همه آگهی‌ها</p></div></a></aside>
        <a style="display:none" href="/pro/hidden"><div class="kt-event-row">
          <p class="kt-event-row__text--title">پنهان</p>
          <p class="kt-event-row__text--superscription">همه آگهی‌ها</p></div></a></article></main>'''
        url = "https://divar.ir/v/sample/gah-2Zzd"
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="msedge", headless=True)
            page = browser.new_page()
            page.route("**/*", lambda route: route.fulfill(status=200, content_type="text/html; charset=utf-8", body=markup))
            page.goto(url)
            result = visible_professional_profile(page, url)
            self.assertEqual(result.get("business_name"), "لوازم خانگی پارس خزر")
            self.assertEqual(result.get("profile_url"), "https://divar.ir/pro/NQLTODSU")
            self.assertEqual(visible_professional_profile(page, url + "x")["kind"], "unknown")
            browser.close()


if __name__ == "__main__":
    unittest.main()
