"""No credentials, network or audio devices required."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src'))
import cloud


class ProxyTests(unittest.TestCase):
    def setUp(self):
        self.profile = tempfile.TemporaryDirectory()
        self.addCleanup(self.profile.cleanup)
        profile = Path(self.profile.name)
        key = patch.object(cloud, 'KEY', profile / 'openai.dpapi')
        key.start()
        self.addCleanup(key.stop)
        self.file = profile / 'preferences.ini'

    def test_direct(self):
        self.file.write_text('proxy_enabled=0\nproxy=\n')
        with patch.object(cloud.http.client, 'HTTPSConnection') as https:
            c = cloud.Client()
            c.connect()
            self.assertEqual(https.call_args.args, (cloud.HOST, 443))
            https.return_value.set_tunnel.assert_not_called()

    def test_tunnel(self):
        self.file.write_text('proxy_enabled=1\nproxy=http://proxy.example.invalid:8080\n')
        with patch.object(cloud.http.client, 'HTTPSConnection') as https:
            c = cloud.Client()
            c.connect()
            self.assertEqual(https.call_args.args, ('proxy.example.invalid', 8080))
            https.return_value.set_tunnel.assert_called_once_with(cloud.HOST, 443)

    def test_invalid_proxy_never_connects(self):
        with patch.object(cloud.http.client, 'HTTPSConnection') as https:
            for address in ('', 'invalid', 'http://host:99999', 'http://example.invalid:80/extra'):
                self.file.write_text('proxy_enabled=1\nproxy=' + address)
                with self.assertRaises(ValueError):
                    cloud.Client().connect()
            https.assert_not_called()


if __name__ == '__main__':
    unittest.main()
