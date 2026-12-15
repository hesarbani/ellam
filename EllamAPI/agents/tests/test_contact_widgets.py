import unittest

from ellam_agents.contact_widgets import parse_phone_widgets


def widget(value, kind="CALL_PHONE"):
    return {"data": {"title": "contact", "value": value, "action": {"type": kind}}}


class ContactWidgetTests(unittest.TestCase):
    def test_multiple_numbers_normalized_and_deduplicated(self):
        response = {"widget_list": [widget("۰۲۱-۱۲۳۴۵۶۷۸"), widget("02112345678"), widget("+98 912 123 4567")]}
        self.assertEqual(parse_phone_widgets(response), ["02112345678", "+989121234567"])

    def test_other_action_and_payload_never_supply_numbers(self):
        response = {"widget_list": [{"data": {"value": "02112345678", "action": {"type": "OPEN_URL", "payload": "02112345678"}}}]}
        self.assertEqual(parse_phone_widgets(response), [])

    def test_notice_widgets_are_ignored_without_discarding_phone(self):
        response = {"widget_list": [widget("02112345678"), {"data": {"title": "notice"}}, None, {"data": {"value": "02199999999"}}]}
        self.assertEqual(parse_phone_widgets(response), ["02112345678"])

    def test_unknown_structure_or_invalid_number_fails_without_partial_result(self):
        for response in ({}, {"widget_list": {}},
                         {"widget_list": [widget("02112345678"), widget("not a phone")]},
                         {"widget_list": [widget(12345678)]},
                         {"widget_list": [widget("02112345678")] * 101}):
            with self.subTest(response=response), self.assertRaises(ValueError):
                parse_phone_widgets(response)

    def test_empty_list_is_recognized(self):
        self.assertEqual(parse_phone_widgets({"widget_list": []}), [])


if __name__ == "__main__":
    unittest.main()
