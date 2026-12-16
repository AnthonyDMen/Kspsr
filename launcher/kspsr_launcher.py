#!/usr/bin/env python3
"""KSPSR local instance manager. Requires Python 3 with Tk for the graphical UI."""
import hashlib
import ipaddress
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import sys
import tempfile
import zipfile
import re
import urllib.request
import urllib.parse
import csv

MARKER = '.kspsr-instance.json'
INSTALL_RECORD = '.kspsr-last-install.json'
PIN_PATH = 'GameData/KSPSR/PluginData/lan-certificate-pin.txt'
EXCLUDED_ROOT = {'saves', 'CKAN', 'Plugins', 'Screenshots', 'UserLoadingScreens', 'KSP.log', 'output_log.txt', 'PartDatabase.cfg', 'settings.cfg', MARKER, INSTALL_RECORD}
MAX_FILE = 32 * 1024 * 1024
MAX_ARCHIVE = 128 * 1024 * 1024
GITHUB_RELEASE = 'https://api.github.com/repos/AnthonyDMen/KSPSR/releases/latest'
RELEASE_ASSET = 'kspsr-mod.zip'

class LauncherError(Exception):
    pass

def game_executable(folder):
    names = ('KSP_x64.exe',) if sys.platform == 'win32' else ('KSP.x86_64',)
    for name in names:
        path = folder / name
        if path.is_file():
            return path
    raise LauncherError('Select a KSP 1 installation for this operating system.')

def check_source(folder):
    folder = Path(folder).expanduser().resolve(strict=True)
    game_executable(folder)
    data_name = 'KSP_x64_Data' if sys.platform == 'win32' else 'KSP_Data'
    if not (folder / 'GameData' / 'Squad').is_dir() or not (folder / data_name).is_dir():
        raise LauncherError('This folder is missing ' + data_name + ' or stock GameData/Squad.')
    if (folder / MARKER).exists():
        raise LauncherError('Choose your original KSP installation as the source, not a KSPSR instance.')
    return folder

def instance(folder):
    folder = Path(folder).expanduser().resolve(strict=True)
    marker = folder / MARKER
    if not marker.is_file() or marker.is_symlink():
        raise LauncherError('Choose a KSPSR instance created by this launcher.')
    try:
        data = json.loads(marker.read_text(encoding='utf-8'))
    except (OSError, ValueError):
        raise LauncherError('The KSPSR instance marker could not be read.')
    if data.get('format') != 1 or data.get('kind') != 'kspsr-instance':
        raise LauncherError('This is not a supported KSPSR instance.')
    game_executable(folder)
    return folder

def game_running(folder):
    if sys.platform == 'win32':
        # Conservatively block updates while any Windows KSP instance is open.
        # This avoids replacing a DLL when process paths are inaccessible.
        try:
            output = subprocess.check_output(['tasklist', '/FO', 'CSV', '/NH', '/FI', 'IMAGENAME eq KSP_x64.exe'],
                text=True, errors='replace', timeout=10, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        except (OSError, subprocess.SubprocessError) as error:
            raise LauncherError('Could not check whether KSP is running. Close KSP and retry.') from error
        return any(row and row[0].strip().lower() == 'ksp_x64.exe' for row in csv.reader(output.splitlines()))
    proc = Path('/proc')
    if not proc.is_dir():
        return False
    executable = game_executable(folder).resolve()
    for entry in proc.iterdir():
        if not entry.name.isdigit():
            continue
        try:
            if (entry / 'exe').resolve(strict=True) == executable:
                return True
        except (OSError, RuntimeError):
            pass
    return False

def create_instance(source, destination):
    source = check_source(source)
    destination = Path(destination).expanduser().absolute()
    parent = destination.parent.resolve(strict=True)
    destination = parent / destination.name
    if destination.exists() or destination.is_symlink():
        raise LauncherError('Choose a new folder that does not already exist.')
    if destination == source or source in destination.parents or destination in source.parents:
        raise LauncherError('The new instance must be outside the source installation.')
    def ignore(folder, names):
        relative = Path(folder).relative_to(source)
        if str(relative) == '.':
            return [name for name in names if name in EXCLUDED_ROOT or name.startswith('KSP_Data.steam-link-backup')]
        if relative == Path('GameData'):
            return [name for name in names if name not in ('Squad', 'SquadExpansion')]
        return []
    # Create a sibling staging directory on the same filesystem; leave existing data alone.
    stage = Path(tempfile.mkdtemp(prefix='.kspsr-setup-', dir=str(parent)))
    try:
        shutil.copytree(source, stage, dirs_exist_ok=True, symlinks=False, ignore=ignore)
        (stage / 'saves').mkdir(exist_ok=True)
        (stage / MARKER).write_text(json.dumps({'format': 1, 'kind': 'kspsr-instance', 'source': str(source)}, indent=2) + '\n', encoding='utf-8')
        if destination.exists() or destination.is_symlink():
            raise LauncherError('The destination appeared during setup; no existing folder was changed.')
        os.rename(stage, destination)
    finally:
        if stage.exists():
            shutil.rmtree(stage)
    return destination

def pin_origin(data):
    try:
        header, origin, digest = data.decode('ascii').splitlines() if len(data) <= 512 else []
        parsed = urllib.parse.urlsplit(origin)
        if (header == 'KSPSR-LAN-PIN-v1' and parsed.scheme == 'https' and parsed.hostname
            and parsed.username is None and parsed.password is None and not parsed.path and not parsed.query
            and not parsed.fragment and origin == 'https://' + parsed.netloc
            and (parsed.port is None or 1 <= parsed.port <= 65535)
            and re.fullmatch(r'[0-9a-f]{64}', digest)):
            return origin
    except ValueError:
        pass
    raise LauncherError('This LAN certificate pin is invalid. Get a fresh LAN ZIP from your server’s download page.')

def read_pin_origin(folder):
    path = folder / PIN_PATH
    if path.is_symlink():
        raise LauncherError('Get a fresh LAN ZIP from your server. The certificate pin must be a regular file.')
    if path.is_file():
        with path.open('rb') as source:
            return pin_origin(source.read(513))
    return None

def configured_for_lan(folder):
    settings = folder / 'GameData/KSPSR/PluginData/settings.cfg'
    if settings.is_file():
        with settings.open(encoding='utf-8', errors='replace') as source:
            match = re.search(r'(?m)^\s*apiHost\s*=\s*([^\s]+)', source.read(16384))
        if match:
            host = match[1].strip('[]')
            try:
                address = ipaddress.ip_address(host)
            except ValueError:
                return host.lower().endswith('.local')
            if not address.is_loopback:
                return address.is_private or address.is_link_local
    return read_pin_origin(folder) is not None

def replace_instance_file(folder, name, data):
    path = folder.joinpath(*PurePosixPath(name).parts)
    if folder not in path.resolve().parents:
        raise LauncherError('The installation path points outside the selected instance.')
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, temp = tempfile.mkstemp(prefix='.kspsr-update-', dir=str(path.parent))
    try:
        with os.fdopen(fd, 'wb') as output:
            output.write(data)
        os.replace(temp, path)
    finally:
        if os.path.exists(temp):
            os.unlink(temp)

def install_package(folder, archive_path, *, require_lan=False, source='ZIP'):
    folder = instance(folder)
    if game_running(folder):
        raise LauncherError('Close this KSPSR game instance before updating the mod.')
    archive_path = Path(archive_path).expanduser().resolve(strict=True)
    if archive_path.stat().st_size > MAX_ARCHIVE:
        raise LauncherError('The selected ZIP is too large to be a KSPSR package.')
    files = {}
    total_size = 0
    version = None
    with zipfile.ZipFile(archive_path) as archive:
        for entry in archive.infolist():
            if entry.is_dir():
                continue
            name = entry.filename
            parts = PurePosixPath(name).parts
            if '\\' in name or name.startswith('/') or '..' in parts:
                raise LauncherError('The package contains an unsafe path.')
            if name == 'VERSION.txt' and entry.file_size <= 40:
                candidate = archive.read(entry).decode('ascii', errors='replace').strip()
                if re.fullmatch(r'[0-9]+\.[0-9]+\.[0-9]+', candidate):
                    version = candidate
            if len(parts) >= 2 and parts[:2] == ('GameData', 'KSPSR'):
                allowed = (len(parts) == 4 and parts[2] == 'Plugins' and parts[3].lower().endswith('.dll')) or (parts == ('GameData', 'KSPSR', 'PluginData', 'lan-certificate-pin.txt'))
                if not allowed:
                    raise LauncherError('The package contains an unsupported KSPSR file: ' + name)
                if name in files or entry.file_size > MAX_FILE or entry.flag_bits & 1:
                    raise LauncherError('The package contains a duplicate, oversized, or encrypted file.')
                total_size += entry.file_size
                if total_size > MAX_ARCHIVE:
                    raise LauncherError('The unpacked package is too large.')
                files[name] = archive.read(entry)
    if 'GameData/KSPSR/Plugins/KSPSR.dll' not in files:
        raise LauncherError('The package does not contain GameData/KSPSR/Plugins/KSPSR.dll.')
    if sum(len(value) for value in files.values()) > MAX_ARCHIVE:
        raise LauncherError('The unpacked package is too large.')
    if require_lan and PIN_PATH not in files:
        raise LauncherError('That ZIP is for the public build. Get the LAN ZIP from the server’s download page.')
    origin = pin_origin(files[PIN_PATH]) if PIN_PATH in files else read_pin_origin(folder)
    digest = hashlib.sha256(archive_path.read_bytes()).hexdigest()
    # Install only owned plugin files. Never replace settings or account tokens.
    for name, contents in files.items():
        replace_instance_file(folder, name, contents)
    diagnostic = dict(instance=str(folder), source=source, package=archive_path.name, version=version,
                      sha256=digest, lanOrigin=origin, pin='installed' if PIN_PATH in files else 'preserved' if origin else 'absent')
    replace_instance_file(folder, INSTALL_RECORD, json.dumps(diagnostic, indent=2).encode('utf-8') + b'\n')
    return digest

def install_latest_release(folder):
    """Download the latest public KSPSR release and validate GitHub's digest."""
    folder = instance(folder)
    if game_running(folder):
        raise LauncherError('Close this KSPSR game instance before updating the mod.')
    if configured_for_lan(folder):
        raise LauncherError('This copy is set up for LAN play. Download the latest LAN ZIP from your server and choose Install LAN ZIP.')
    request = urllib.request.Request(GITHUB_RELEASE, headers={'Accept': 'application/vnd.github+json', 'User-Agent': 'KSPSR-Launcher'})
    with urllib.request.urlopen(request, timeout=20) as response:
        raw = response.read(1024 * 1024 + 1)
    if len(raw) > 1024 * 1024:
        raise LauncherError('GitHub returned an oversized release record.')
    release = json.loads(raw)
    assets = [item for item in release.get('assets', []) if item.get('name') == RELEASE_ASSET and item.get('state') == 'uploaded']
    if len(assets) != 1:
        raise LauncherError('The latest GitHub release does not contain one KSPSR mod ZIP.')
    asset = assets[0]
    url = asset.get('browser_download_url', '')
    parsed = urllib.parse.urlparse(url)
    if parsed.scheme != 'https' or parsed.hostname != 'github.com' or not parsed.path.lower().startswith('/anthonydmen/kspsr/releases/download/'):
        raise LauncherError('The GitHub release asset URL is invalid.')
    digest = asset.get('digest') or ''
    if not re.fullmatch(r'sha256:[0-9a-f]{64}', digest):
        raise LauncherError('GitHub has not provided a SHA-256 digest for this release.')
    if not isinstance(asset.get('size'), int) or not 0 < asset['size'] <= MAX_ARCHIVE:
        raise LauncherError('The GitHub release asset has an invalid size.')
    request = urllib.request.Request(url, headers={'User-Agent': 'KSPSR-Launcher'})
    with urllib.request.urlopen(request, timeout=30) as response:
        final = urllib.parse.urlparse(response.geturl())
        if final.scheme != 'https' or final.hostname not in ('github.com', 'release-assets.githubusercontent.com', 'objects.githubusercontent.com'):
            raise LauncherError('The release download redirected to an unexpected address.')
        data = response.read(MAX_ARCHIVE + 1)
    if len(data) != asset['size'] or hashlib.sha256(data).hexdigest() != digest[7:]:
        raise LauncherError('The downloaded release did not match GitHub’s size and SHA-256 digest.')
    with tempfile.TemporaryDirectory(prefix='kspsr-release-') as directory:
        archive = Path(directory) / RELEASE_ASSET
        archive.write_bytes(data)
        install_package(folder, archive, source='GitHub')
    return release.get('tag_name') or 'latest release'

def launch(folder):
    folder = instance(folder)
    if not (folder / 'GameData/KSPSR/Plugins/KSPSR.dll').is_file():
        raise LauncherError('Install the KSPSR mod ZIP before launching.')
    if game_running(folder):
        raise LauncherError('This KSPSR instance is already running.')
    options = {} if sys.platform == 'win32' else {'start_new_session': True}
    return subprocess.Popen([str(game_executable(folder))], cwd=str(folder), **options)

def default_source():
    if sys.platform == 'win32':
        # Steam's default path; non-default libraries can be selected with Browse.
        candidate = Path(os.environ.get('PROGRAMFILES(X86)', r'C:\Program Files (x86)')) / 'Steam/steamapps/common/Kerbal Space Program'
    else:
        candidate = Path.home() / '.steam/steam/steamapps/common/Kerbal Space Program'
    return str(candidate) if candidate.is_dir() else ''

def main():
    import threading
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk
    root = tk.Tk(); root.title('KSPSR Launcher'); root.geometry('860x350'); root.minsize(800, 300)
    source = tk.StringVar(value=default_source())
    target = tk.StringVar(value=str(Path.home() / ('Documents' if sys.platform == 'win32' else 'Games') / 'KSPSR'))
    package = tk.StringVar(); status = tk.StringVar(value='Choose your installed KSP folder and a new instance folder.')
    frame = ttk.Frame(root, padding=18); frame.pack(fill='both', expand=True)
    frame.columnconfigure(1, weight=1)
    def row(index, label, value, chooser):
        ttk.Label(frame, text=label).grid(row=index, column=0, sticky='w', pady=6)
        ttk.Entry(frame, textvariable=value).grid(row=index, column=1, sticky='ew', padx=8)
        ttk.Button(frame, text='Browse…', command=chooser).grid(row=index, column=2)
    def choose_source():
        selected = filedialog.askdirectory(title='Select your installed KSP folder')
        if selected: source.set(selected)
    def choose_target():
        selected = filedialog.askdirectory(title='Select the parent folder for KSPSR')
        if selected: target.set(str(Path(selected) / 'KSPSR'))
    def choose_zip():
        selected = filedialog.askopenfilename(title='Select the KSPSR mod ZIP', filetypes=[('ZIP archives', '*.zip')])
        if selected: package.set(selected)
    row(0, 'KSP installation', source, choose_source)
    row(1, 'KSPSR instance', target, choose_target)
    row(2, 'KSPSR mod ZIP', package, choose_zip)
    buttons = ttk.Frame(frame); buttons.grid(row=3, column=0, columnspan=3, sticky='w', pady=14)
    actions = []
    def run_work(message, work, success):
        for button in actions: button.state(['disabled'])
        status.set(message)
        def worker():
            try: result = work()
            except Exception as error:
                def failed(error=error):
                    status.set('Could not complete the action.')
                    for button in actions: button.state(['!disabled'])
                    messagebox.showerror('KSPSR Launcher', str(error), parent=root)
                root.after(0, failed); return
            def done():
                status.set(success(result))
                for button in actions: button.state(['!disabled'])
            root.after(0, done)
        threading.Thread(target=worker, daemon=True).start()
    def add(label, command):
        button = ttk.Button(buttons, text=label, command=command); button.pack(side='left', padx=(0, 8)); actions.append(button)
    add('Create instance', lambda: run_work('Copying KSP into a new instance…', lambda: create_instance(source.get(), target.get()), lambda result: 'Instance created. Select a KSPSR mod ZIP and install it.'))
    add('Install / update mod', lambda: run_work('Installing KSPSR…', lambda: install_package(target.get(), package.get()), lambda result: 'KSPSR installed. Package SHA-256: ' + result[:12] + '…'))
    add('Install LAN ZIP', lambda: run_work('Installing the LAN build…', lambda: install_package(target.get(), package.get(), require_lan=True, source='LAN ZIP'), lambda result: 'LAN build installed with the server certificate pin.'))
    add('Update from GitHub', lambda: run_work('Checking GitHub for the latest KSPSR release…', lambda: install_latest_release(target.get()), lambda result: 'Installed KSPSR ' + result + '.'))
    add('Launch KSPSR', lambda: run_work('Starting KSP…', lambda: launch(target.get()), lambda result: 'KSP started. Close it before updating the mod.'))
    ttk.Label(frame, textvariable=status, wraplength=600).grid(row=4, column=0, columnspan=3, sticky='w', pady=6)
    ttk.Label(frame, text='For a LAN playtest, use Install LAN ZIP with the ZIP from your server. GitHub updates are for public builds.', wraplength=680).grid(row=5, column=0, columnspan=3, sticky='w')
    root.mainloop()

if __name__ == '__main__':
    if sys.argv[1:] == ['--self-test']:
        # The packaged launcher can be smoke-tested without opening a window.
        raise SystemExit(0)
    main()
