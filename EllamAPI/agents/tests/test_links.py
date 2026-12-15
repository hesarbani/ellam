import unittest
from ellam_agents.links import discover_links, discover_category_listing_links


class DiscoveryLinksTests(unittest.TestCase):
    def test_asnafyab_listing_requires_visible_card_and_matching_category(self):
        def card(business, category, hidden=''):
            return f'''<div class="searchItem" {hidden}><div><h2 class="JobTitle"><a href="/{business}">name</a></h2></div>
            <div><h3 class="searchJob"><a href="/job/list/{category}">category</a></h3></div></div>'''
        html = ('<nav>' + card('999', '37') + '</nav>' + card('123', '37') + card('123', '37')
                + card('456', '38') + card('888', '37', 'hidden') + '<a href="/777">outside</a>')
        self.assertEqual(discover_category_listing_links(html, 'https://asnafyab.ir/job/list/37'),
                         [{'url': 'https://asnafyab.ir/123'}])
        self.assertEqual(discover_category_listing_links(html, 'https://asnafyab.ir/123'), [])
        self.assertEqual(discover_category_listing_links(html, 'https://other.example/job/list/37'), [])

    def test_asnafyab_conflicting_business_links_are_not_guessed(self):
        html = '''<div class="searchItem"><h2 class="JobTitle"><a href="/123">a</a><a href="/456">b</a></h2>
        <h3 class="searchJob"><a href="/job/list/37">c</a></h3></div>'''
        self.assertEqual(discover_category_listing_links(html, 'https://asnafyab.ir/job/list/37'), [])

    def test_only_same_origin_https_and_bounded_unique_links(self):
        html = ('<a href="/category"> دسته خودرو </a><a href="/category#part">تکراری</a>'
                '<a href="https://other.example/a">خارجی</a><a href="http://example.com/a">ناامن</a>'
                '<a href="https://user@example.com/a">نامعتبر</a>'
                + ''.join(f'<a href="/item/{i}">مورد {i}</a>' for i in range(100)))
        links = discover_links(html, 'https://example.com/')
        self.assertEqual(len(links), 50)
        self.assertEqual(links[0], {'title': 'دسته خودرو', 'url': 'https://example.com/category'})
        self.assertTrue(all(link['url'].startswith('https://example.com/') for link in links))

    def test_full_crawl_collects_all_unique_internal_links_including_unlabelled(self):
        html = ''.join(f'<a href="/p/{i}#one">item</a><a href="/p/{i}#two">duplicate</a>'
                       for i in range(5000))
        html += '<a href="/image"><img src="x"></a><a href="https://evil.example/x">external</a>'
        html += '<a href="https://user@example.com/x">credentials</a><a href="https://example.com:444/x">port</a>'
        links = discover_links(html, 'https://example.com/', limit=None)
        self.assertEqual(len(links), 5001)
        self.assertEqual(len({link['url'] for link in links}), 5001)
        self.assertEqual(links[-1]['url'], 'https://example.com/image')
        self.assertEqual(len(discover_links(html, 'https://example.com/')), 50)

    def test_bounded_crawl_keeps_unlabelled_links_within_limit_and_origin(self):
        html = ('<a href="/image"><img src="logo.png"></a>'
                '<a href="/plain"></a><a href="/plain#top"></a>'
                '<a href="https://other.example/x"></a><a href="http://example.com/x"></a>'
                '<a href="/later">later</a>')
        links = discover_links(html, 'https://example.com/', limit=2)
        self.assertEqual(links, [
            {'title': 'https://example.com/image', 'url': 'https://example.com/image'},
            {'title': 'https://example.com/plain', 'url': 'https://example.com/plain'},
        ])

    def test_base_href_resolves_relative_links_and_first_base_wins(self):
        html = ('<a href="item">item</a><base href="/directory/">'
                '<base href="/ignored/"><a href="../other#part">other</a>')
        self.assertEqual([x['url'] for x in discover_links(html, 'https://example.com/page')],
                         ['https://example.com/directory/item', 'https://example.com/other'])

    def test_external_base_does_not_make_external_links_internal(self):
        html = ('<base href="https://other.example/dir/"><a href="item">external</a>'
                '<a href="/root">external root</a><a href="https://example.com/safe">safe</a>')
        self.assertEqual([x['url'] for x in discover_links(html, 'https://example.com/page')],
                         ['https://example.com/safe'])

    def test_invalid_base_falls_back_to_page_and_keeps_origin_checks(self):
        html = ('<base href="javascript:alert(1)"><base href="/ignored/">'
                '<a href="item">item</a><a href="https://example.com:444/unsafe">unsafe</a>')
        self.assertEqual([x['url'] for x in discover_links(html, 'https://example.com/dir/page')],
                         ['https://example.com/dir/item'])


if __name__ == '__main__':
    unittest.main()
