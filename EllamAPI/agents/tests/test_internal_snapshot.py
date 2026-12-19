import base64
import gzip
import io
import json
import unittest
from unittest.mock import patch

from ellam_agents import __main__ as agent


class SnapshotTest(unittest.TestCase):
    def execute(self, payload):
        stream = io.TextIOWrapper(io.BytesIO(json.dumps(payload).encode()))
        with patch("sys.stdin", stream), patch("sys.stdout", new_callable=io.StringIO) as output:
            self.assertEqual(agent.main(), 0)
            return json.loads(output.getvalue())

    def test_only_crawler_fetches(self):
        html = '<main><h1>Local shop</h1><a href="/detail">Detail</a></main>'
        request = dict(mode="fetch", source_url="https://example.com/", allowed_host="example.com",
                       approved=True, save_public_snapshot=True)
        with patch.object(agent, "fetch_authorized_html_response", return_value=(html, 200, "text/html")) as fetch:
            saved = self.execute(request)
            restored = gzip.decompress(base64.b64decode(saved["public_snapshot"])).decode()
            self.assertEqual(restored, html)
            replay = self.execute(dict(mode="extract", html=restored, source_url=request["source_url"],
                                       offline_links=True, include_structure_sample=True))
            self.assertEqual(saved["links"], replay["links"])
            self.assertTrue(replay["structure_sample"])
            fetch.assert_called_once()
            self.assertNotIn("public_snapshot", self.execute(dict(request, bearer_token="fixture-token")))
