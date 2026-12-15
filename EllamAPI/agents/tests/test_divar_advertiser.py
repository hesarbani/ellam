import unittest

from ellam_agents.divar_advertiser import classify_advertiser


class DivarAdvertiserTests(unittest.TestCase):
    def test_explicit_types_and_persian_normalization(self):
        self.assertEqual(classify_advertiser([{"label": "نوع آگهی‌دهنده", "value": "شخصی"}])["kind"], "person")
        self.assertEqual(classify_advertiser([{"label": "نوع كسب و كار", "value": "شرکتی"}])["kind"], "unknown")
        self.assertEqual(classify_advertiser([{"label": "نوع حساب", "value": "تجاری"}])["kind"], "business")
        self.assertEqual(classify_advertiser([{"label": "SELLER_TYPE", "value": "BUSINESS"}])["kind"], "business")

    def test_title_category_and_legal_personality_are_not_enough(self):
        fields = [{"label": "عنوان", "value": "فروشگاه لوازم خانگی"},
                  {"label": "دسته بندی", "value": "خدمات کسب و کار"},
                  {"label": "نوع آگهی دهنده", "value": "حقیقی"}]
        self.assertEqual(classify_advertiser(fields)["kind"], "unknown")

    def test_conflicts_are_never_resolved_by_order(self):
        fields = [{"label": "نوع فروشنده", "value": "شخصی"}, {"label": "نوع حساب", "value": "تجاری"}]
        self.assertEqual(classify_advertiser(fields)["reason"], "conflicting_evidence")
        self.assertEqual(classify_advertiser(list(reversed(fields)))["kind"], "unknown")

    def test_no_partial_matches_and_bounded_input(self):
        self.assertEqual(classify_advertiser([{"label": "نوع حساب", "value": "نه شخصی، بلکه تجاری"}])["kind"], "unknown")
        self.assertEqual(classify_advertiser([{}] * 101)["reason"], "too_many_fields")
        self.assertEqual(classify_advertiser(None)["reason"], "invalid_fields")
        self.assertEqual(classify_advertiser({"label": "نوع حساب", "value": "شخصی"})["kind"], "unknown")


if __name__ == "__main__":
    unittest.main()
