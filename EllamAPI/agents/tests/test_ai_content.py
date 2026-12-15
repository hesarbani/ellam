import json
import subprocess
import sys
import unittest

from ellam_agents.ai_content import MAX_AI_CONTENT_BYTES, prepare_ai_content


class AiContentTests(unittest.TestCase):
    def test_visible_content_and_links_only(self):
        html = '''<html><head><script>sk-abcdefghijklmnopqrstuvwxyz</script><style>secret</style></head><body>
        <nav>منوی تبلیغاتی</nav><form>رمز عبور<input value="secret"></form>
        <main><h1>کلینیک نمونه</h1><div>آدرس: تهران</div>
        <a href="https://example.org/about?token=secret#fragment">وب سایت</a>
        <div hidden>متن پنهان</div><div style="display:none">مخفی</div>
        <div>api_key=abcdefghijklmnop</div></main><footer>پشتیبانی سایت</footer></body></html>'''
        content = prepare_ai_content(html)
        self.assertIn('کلینیک نمونه', content)
        self.assertIn('آدرس: تهران', content)
        self.assertIn('https://example.org/about', content)
        for excluded in ('secret', 'پنهان', 'مخفی', 'منوی تبلیغاتی', 'پشتیبانی سایت', 'رمز عبور', 'abcdefghijklmnop', '?token='):
            self.assertNotIn(excluded, content)

    def test_size_limit_and_unsafe_links(self):
        content = prepare_ai_content('<div>' + ('آ' * 30000) + '</div>' +
                                     '<a href="https://u:p@example.com/">link</a>' * 100)
        self.assertLessEqual(len(content.encode('utf-8')), MAX_AI_CONTENT_BYTES)
        self.assertNotIn('u:p@example.com', content)

    def test_cli_content_is_explicitly_opt_in(self):
        payload = {'mode': 'extract', 'source_url': 'https://example.com/p', 'html': '<div>صفحه نمونه</div>'}
        def invoke():
            result = subprocess.run([sys.executable, '-m', 'ellam_agents'], input=json.dumps(payload),
                                    text=True, encoding='utf-8', capture_output=True, check=True)
            return json.loads(result.stdout)
        self.assertNotIn('ai_content', invoke())
        payload['include_ai_content'] = True
        self.assertIn('صفحه نمونه', invoke()['ai_content'])


if __name__ == '__main__':
    unittest.main()
