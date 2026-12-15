import unittest
from ellam_agents.profile_css import execute_css

class ProfileCssTests(unittest.TestCase):
    def test_extract_and_omit_scripts(self):
        rules = '{"fields":[{"name":"name","method":"css","selector":"h1.name"},{"name":"phone","method":"css","selector":"a.phone"}]}'
        html = '<h1 class="name">نام فروشگاه</h1><a class="phone" href="tel:02112345678">تماس</a><script><h1 class="name">bad</h1></script>'
        self.assertEqual(execute_css(html, rules, 'https://example.com/a'), {'name':['نام فروشگاه'], 'phone':['02112345678']})

    def test_reject_unsupported_and_no_implicit_selector(self):
        rules = '{"fields":[{"name":"name","method":"css","selector":"h1 > span"},{"name":"phone","method":"css","selector":"*"}]}'
        self.assertEqual(execute_css('<h1><span>wrong</span></h1>', rules, 'https://example.com/a'), {})

    def test_repeated_values_visible_to_caller_for_ambiguity_check(self):
        rules = '{"fields":[{"name":"name","method":"css","selector":".name"}]}'
        self.assertNotIn('name', execute_css('<i class="name">A</i><i class="name">B</i>', rules, 'https://example.com/a'))
