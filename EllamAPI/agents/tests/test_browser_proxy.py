import base64
import socket
import unittest
from unittest.mock import patch

from ellam_agents.browser_proxy import BrowserProxy, _parse_connect

SECRET = b"ellam:test-only"


def header(host="api.divar.ir:443", credential=SECRET):
    auth = base64.b64encode(credential)
    return b"CONNECT " + host.encode() + b" HTTP/1.1\r\nProxy-Authorization: Basic " + auth + b"\r\n\r\n"


class BrowserProxyTests(unittest.TestCase):
    def test_captcha_hosts_are_limited_to_manual_mode(self):
        for host in ('widget.arcaptcha.ir:443', 'widget.arcaptcha.net:443', 'widget.arcaptcha.co:443', 'api.arcaptcha.ir:443'):
            with self.assertRaises(ValueError):
                _parse_connect(header(host).strip(), SECRET)
            self.assertEqual(_parse_connect(header(host).strip(), SECRET, manual_captcha=True), host[:-4])
        for host in ('evil.arcaptcha.ir:443', 'widget.arcaptcha.ir.evil.example:443'):
            with self.assertRaises(ValueError):
                _parse_connect(header(host).strip(), SECRET, manual_captcha=True)

    def test_strict_host_auth_and_port(self):
        self.assertEqual(_parse_connect(header().strip(), SECRET), "api.divar.ir")
        for host in ("divar.ir.evil.example:443", "127.0.0.1:443", "divar.ir:80", "user@divar.ir:443"):
            with self.subTest(host=host), self.assertRaises(ValueError):
                _parse_connect(header(host).strip(), SECRET)
        with self.assertRaises(PermissionError):
            _parse_connect(header(credential=b"bad").strip(), SECRET)

    def test_actual_proxy_requires_credentials_and_connects_to_pinned_ip(self):
        left, right = socket.socketpair()
        try:
            with patch("ellam_agents.browser_proxy._public_addresses", return_value=["93.184.216.34"]) as dns, \
                 patch("ellam_agents.browser_proxy.socket.create_connection", return_value=left) as dial:
                with BrowserProxy(SECRET) as proxy:
                    with socket.socket() as client:
                        client.settimeout(3)
                        client.connect(("127.0.0.1", proxy.port))
                        client.sendall(header())
                        self.assertIn(b"200 Connection Established", client.recv(1024))
                        client.sendall(b"abc")
                        right.settimeout(3)
                        self.assertEqual(right.recv(3), b"abc")
                        right.sendall(b"xyz")
                        self.assertEqual(client.recv(3), b"xyz")
                dns.assert_called_once_with("api.divar.ir")
                dial.assert_called_once_with(("93.184.216.34", 443), timeout=10)
        finally:
            left.close()
            right.close()

    def test_proxy_challenges_missing_auth_and_rejects_nonpublic_dns(self):
        with patch("ellam_agents.browser_proxy._public_addresses", side_effect=ValueError("nonpublic")), \
             patch("ellam_agents.browser_proxy.socket.create_connection") as dial:
            with BrowserProxy(SECRET) as proxy:
                for request, status in ((b"CONNECT divar.ir:443 HTTP/1.1\r\n\r\n", b"407"),
                                        (header("divar.ir:443"), b"403")):
                    with socket.socket() as client:
                        client.settimeout(3)
                        client.connect(("127.0.0.1", proxy.port))
                        client.sendall(request)
                        self.assertIn(status, client.recv(1024))
            dial.assert_not_called()
