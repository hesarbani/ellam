import json
import unittest

from ellam_agents.profile_links import execute_link_rules


def rules(*fields):
    return json.dumps({'fields': [dict(name=name, method='css', selector=selector)
                                  for name, selector in fields]})


class ProfileLinkTests(unittest.TestCase):
    def test_extracts_only_visible_same_origin_links_and_labels(self):
        html = '''<a class="doctor" href="/doctor/1#one"><b>پزشک</b> یک</a>
            <a class="doctor" href="/doctor/1#two">duplicate</a>
            <a class="category" href="/speciality/eye">چشم</a>
            <a class="doctor" href="https://evil.example/doctor/2">bad</a>
            <a class="doctor" href="https://example.com:444/doctor/2">port</a>
            <a class="doctor" href="https://example.com@evil.example/">user</a>
            <a class="doctor" href="javascript:alert(1)">javascript</a>
            <a class="doctor" href="#x">fragment</a>
            <a class="doctor" href="/bad\nlink">control</a>
            <a class="doctor" href="/hidden" style="display: none !important">hidden</a>
            <div aria-hidden="true"><a class="doctor" href="/secret">secret</a></div>
            <script><a class="doctor" href="/fake">fake</a></script>'''
        actual = execute_link_rules(html, rules(('detail_link', 'a.doctor'), ('category_link', 'a.category')),
                                    'https://example.com/find')
        self.assertEqual(actual, {'detail_link': [{'url': 'https://example.com/doctor/1', 'title': 'پزشک یک'}],
                                  'category_link': [{'url': 'https://example.com/speciality/eye', 'title': 'چشم'}]})

    def test_links_are_bounded_and_invalid_rules_fail_closed(self):
        html = ''.join(f'<a class="x" href="/{i}">A</a>' for i in range(500))
        result = execute_link_rules(html, rules(('detail_link', '.x')), 'https://example.com')
        self.assertEqual(len(result['detail_link']), 200)
        for invalid in ('null', '[]', '{"fields":null}', '{"fields":[null]}', '{',
                        rules(('detail_link', 'a > b')), rules(('detail_link', '*'))):
            self.assertEqual(execute_link_rules(html, invalid, 'https://example.com'), {})

    def test_no_insecure_origin_and_node_limit(self):
        profile = rules(('category_link', 'a'))
        self.assertEqual(execute_link_rules('<a href="/a">x</a>', profile, 'http://example.com'), {})
        self.assertEqual(execute_link_rules('<br>' * 50001, profile, 'https://example.com'), {})

    def test_hidden_child_text_is_not_in_label(self):
        html = '<a class="x" href="/a">نمایش<span hidden>secret</span></a>'
        self.assertEqual(execute_link_rules(html, rules(('detail_link', '.x')), 'https://example.com'),
                         {'detail_link': [{'url': 'https://example.com/a', 'title': 'نمایش'}]})
