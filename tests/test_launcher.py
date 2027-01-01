import importlib.util
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import zipfile
import hashlib
import json
import io
import sys
import subprocess

root = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('launcher', root / 'launcher/kspsr_launcher.py')
launcher = importlib.util.module_from_spec(spec)
spec.loader.exec_module(launcher)
lan_pin = 'KSPSR-LAN-PIN-v1\nhttps://192.168.1.10:5443\n' + 'a' * 64 + '\n'

class LauncherChecks(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.base = Path(self.temp.name)
        self.source = self.base / 'game'
        (self.source / 'GameData/Squad').mkdir(parents=True)
        (self.source / 'GameData/OtherMod').mkdir()
        (self.source / 'GameData/SquadExpansion').mkdir()
        (self.source / ('KSP_x64_Data' if sys.platform == 'win32' else 'KSP_Data')).mkdir()
        (self.source / 'saves').mkdir()
        (self.source / 'saves/private.sfs').write_text('personal')
        (self.source / 'GameData/OtherMod/mod.dll').write_text('other')
        (self.source / 'GameData/Squad/stock.cfg').write_text('stock')
        self.exe = 'KSP_x64.exe' if sys.platform == 'win32' else 'KSP.x86_64'
        (self.source / self.exe).write_text('executable')
        self.target = self.base / 'instance'
    def tearDown(self): self.temp.cleanup()
    def makezip(self, entries):
        path = self.base / 'mod.zip'
        with zipfile.ZipFile(path, 'w') as archive:
            for name, contents in entries.items(): archive.writestr(name, contents)
        return path
    def test_isolated_copy_and_update_preserves_player_data(self):
        launcher.create_instance(self.source, self.target)
        self.assertTrue((self.target / 'GameData/Squad/stock.cfg').exists())
        self.assertFalse((self.target / 'GameData/SquadExpansion').exists())
        self.assertFalse((self.target / 'saves/private.sfs').exists())
        self.assertFalse((self.target / 'GameData/OtherMod').exists())
        data = self.target / 'GameData/KSPSR/PluginData'; data.mkdir(parents=True)
        (data / 'online-token.txt').write_text('private')
        (data / 'settings.cfg').write_text('settings')
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'first', launcher.PIN_PATH: lan_pin, 'VERSION.txt': '0.1.20'})
        launcher.install_package(self.target, package, require_lan=True)
        with self.assertRaisesRegex(launcher.LauncherError, 'latest LAN ZIP'):
            launcher.install_latest_release(self.target)
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'second'})
        launcher.install_package(self.target, package)
        self.assertEqual((self.target / 'GameData/KSPSR/Plugins/KSPSR.dll').read_bytes(), b'second')
        self.assertEqual((data / 'online-token.txt').read_text(), 'private')
        self.assertEqual((data / 'settings.cfg').read_text(), 'settings')
        self.assertEqual((data / 'lan-certificate-pin.txt').read_text(), lan_pin)
        self.assertEqual(json.loads((self.target / launcher.INSTALL_RECORD).read_text())['pin'], 'preserved')
        self.assertEqual((self.source / 'saves/private.sfs').read_text(), 'personal')

    def test_fresh_lan_copy_requires_the_lan_zip_and_valid_pin(self):
        launcher.create_instance(self.source, self.target)
        packages = [
            {},
            {launcher.PIN_PATH: 'garbage'},
            {launcher.PIN_PATH: lan_pin.replace('https://', 'http://')},
        ]
        for entries in packages:
            package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'plugin', **entries})
            with self.assertRaises(launcher.LauncherError):
                launcher.install_package(self.target, package, require_lan=True)
            self.assertFalse((self.target / 'GameData/KSPSR').exists())
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'plugin', launcher.PIN_PATH: lan_pin})
        launcher.install_package(self.target, package, require_lan=True)
        record = json.loads((self.target / launcher.INSTALL_RECORD).read_text())
        self.assertEqual(record['lanOrigin'], 'https://192.168.1.10:5443')
        self.assertEqual(record['pin'], 'installed')

    def test_missing_pin_with_saved_lan_settings_cannot_use_github_as_repair(self):
        launcher.create_instance(self.source, self.target)
        settings = self.target / 'GameData/KSPSR/PluginData/settings.cfg'
        settings.parent.mkdir(parents=True)
        settings.write_text('apiScheme = https\napiHost = 192.168.1.10\napiPort = 5443\n')
        with self.assertRaisesRegex(launcher.LauncherError, 'latest LAN ZIP'):
            launcher.install_latest_release(self.target)
    def test_refuses_existing_destination_and_unowned_update(self):
        with self.assertRaises(launcher.LauncherError): launcher.create_instance(self.source, self.source)
        with self.assertRaises(launcher.LauncherError): launcher.create_instance(self.source, self.source / 'nested')
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'plugin'})
        with self.assertRaises(launcher.LauncherError): launcher.install_package(self.source, package)
        self.assertFalse((self.source / 'GameData/KSPSR').exists())
    def test_rejects_zip_traversal_token_and_running_game(self):
        launcher.create_instance(self.source, self.target)
        for bad in ('../escape', 'GameData/KSPSR/PluginData/online-token.txt'):
            package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'plugin', bad: b'bad'})
            with self.assertRaises(launcher.LauncherError): launcher.install_package(self.target, package)
        self.assertFalse((self.target / 'GameData/KSPSR').exists())
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'plugin'})
        with patch.object(launcher, 'game_running', return_value=True):
            with self.assertRaises(launcher.LauncherError): launcher.install_package(self.target, package)
    def test_launch_uses_owned_game_and_working_directory(self):
        launcher.create_instance(self.source, self.target)
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'plugin'})
        launcher.install_package(self.target, package)
        with patch.object(launcher, 'game_running', return_value=False), patch.object(launcher.subprocess, 'Popen') as start:
            launcher.launch(self.target)
            options = {} if sys.platform == 'win32' else {'start_new_session': True}
            resolved = self.target.resolve()
            start.assert_called_once_with([str(resolved / self.exe)], cwd=str(resolved), **options)
    def test_windows_process_detection_fails_closed(self):
        with patch.object(launcher.sys, 'platform', 'win32'), patch.object(launcher.subprocess, 'check_output', return_value='"KSP_x64.exe","123","Console","1","1,000 K"\n'):
            self.assertTrue(launcher.game_running(self.target))
        with patch.object(launcher.sys, 'platform', 'win32'), patch.object(launcher.subprocess, 'check_output', side_effect=subprocess.TimeoutExpired('tasklist', 10)):
            with self.assertRaises(launcher.LauncherError): launcher.game_running(self.target)
    def test_windows_game_layout(self):
        windows = self.base / 'windows-game'
        (windows / 'GameData/Squad').mkdir(parents=True)
        (windows / 'KSP_x64_Data').mkdir()
        (windows / 'KSP_x64.exe').write_text('fixture')
        with patch.object(launcher.sys, 'platform', 'win32'):
            self.assertEqual(launcher.check_source(windows), windows.resolve())
            self.assertEqual(launcher.game_executable(windows).name, 'KSP_x64.exe')
    def test_github_release_verifies_digest_and_preserves_token(self):
        launcher.create_instance(self.source, self.target)
        package = self.makezip({'GameData/KSPSR/Plugins/KSPSR.dll': b'github-plugin'})
        binary = package.read_bytes()
        metadata = {'tag_name': 'v0.1', 'assets': [{'name': 'kspsr-mod.zip', 'state': 'uploaded', 'size': len(binary), 'digest': 'sha256:' + hashlib.sha256(binary).hexdigest(), 'browser_download_url': 'https://github.com/AnthonyDMen/Kspsr/releases/download/v0.1/kspsr-mod.zip'}]}
        class Response(io.BytesIO):
            def geturl(self): return 'https://release-assets.githubusercontent.com/download'
        def response(request, timeout):
            return Response(json.dumps(metadata).encode() if request.full_url == launcher.GITHUB_RELEASE else binary)
        with patch.object(launcher.urllib.request, 'urlopen', side_effect=response):
            self.assertEqual(launcher.install_latest_release(self.target), 'v0.1')
        self.assertEqual((self.target / 'GameData/KSPSR/Plugins/KSPSR.dll').read_bytes(), b'github-plugin')
        metadata['assets'][0]['digest'] = 'sha256:' + '0' * 64
        with patch.object(launcher.urllib.request, 'urlopen', side_effect=response):
            with self.assertRaises(launcher.LauncherError): launcher.install_latest_release(self.target)
        self.assertEqual((self.target / 'GameData/KSPSR/Plugins/KSPSR.dll').read_bytes(), b'github-plugin')

if __name__ == '__main__': unittest.main()
