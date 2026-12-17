"""Check the .deb and .rpm (#1935) against the smoke-tested out/ folder they were made from, then install the .deb,
start the agent from it and remove it again.

  python3 tools/test-linux-packages.py <out folder> <.deb> <.rpm> --version <x.y.z> [--install]

Every file of out/ must be in both packages byte for byte: the .deb is read with dpkg-deb, and the .rpm's header lists
each file's SHA-256. --install needs sudo and changes the system (release.yml runs it on a throwaway runner)."""
import argparse, hashlib, io, json, os, pathlib, subprocess, sys, tarfile, tempfile, time, urllib.request

p = argparse.ArgumentParser()
p.add_argument('out'); p.add_argument('deb'); p.add_argument('rpm')
p.add_argument('--version', required=True); p.add_argument('--install', action='store_true')
args = p.parse_args()
out, deb, rpm = pathlib.Path(args.out), pathlib.Path(args.deb), pathlib.Path(args.rpm)
repo = pathlib.Path(__file__).resolve().parent.parent
sha = lambda data: hashlib.sha256(data).hexdigest()

agent_files = {f.name: f for f in out.iterdir() if f.is_file()}
assert 'PhoneBoxAgent' in agent_files and 'packaged' not in agent_files, sorted(agent_files)
extra = {  # what the packages add around the agent, with its expected content (None: checked on its own)
    'usr/bin/phonebox-agent': None,
    'usr/lib/systemd/user/phonebox.service': (repo / 'packaging/linux/phonebox.service').read_bytes(),
    'usr/share/applications/phonebox.desktop': (repo / 'packaging/linux/phonebox.desktop').read_bytes(),
    'usr/share/icons/hicolor/512x512/apps/phonebox.png': (repo / 'android/app/src/main/assets/www/icon-512.png').read_bytes(),
}

# ---- .deb: fields and every file ----
field = lambda name: subprocess.run(['dpkg-deb', '-f', str(deb), name], check=True, capture_output=True, text=True).stdout.strip()
assert field('Package') == 'phonebox', field('Package')
assert field('Version') == f'{args.version}-1', field('Version')
assert field('Architecture') == {'x64': 'amd64', 'arm64': 'arm64'}[deb.stem.rsplit('-', 1)[-1]], field('Architecture')
assert field('Depends').startswith('adb,'), field('Depends')
tree = subprocess.run(['dpkg-deb', '--fsys-tarfile', str(deb)], check=True, capture_output=True).stdout
with tarfile.open(fileobj=io.BytesIO(tree)) as archive:
    members = {m.name.removeprefix('./'): m for m in archive.getmembers() if not m.isdir()}
    expected = {f'usr/lib/phonebox/{n}' for n in agent_files} | {'usr/lib/phonebox/packaged'} | set(extra)
    assert set(members) == expected, sorted(set(members) ^ expected)
    for name, path in agent_files.items():
        m = members[f'usr/lib/phonebox/{name}']
        assert sha(archive.extractfile(m).read()) == sha(path.read_bytes()), f'{name} differs from out/ in the .deb'
        assert (m.mode & 0o100) == (path.stat().st_mode & 0o100), f'{name} has another run bit in the .deb'
    assert members['usr/lib/phonebox/PhoneBoxAgent'].mode & 0o111 == 0o111
    assert archive.extractfile(members['usr/lib/phonebox/packaged']).read() == b'deb\n'
    link = members['usr/bin/phonebox-agent']
    assert link.issym() and link.linkname == '/usr/lib/phonebox/PhoneBoxAgent', link.linkname
    for name, content in extra.items():
        if content is not None: assert archive.extractfile(members[name]).read() == content, name
    assert all(m.uid == 0 and m.gid == 0 for m in members.values())

# ---- .rpm: its header lists the SHA-256 of every file it holds ----
header = rpm.read_bytes()
for name, path in agent_files.items():
    assert sha(path.read_bytes()).encode() in header, f'{name} from out/ is not in the .rpm'
for content in [b'rpm\n', *(c for c in extra.values() if c is not None)]:
    assert sha(content).encode() in header, 'a packaged file is missing from the .rpm'
print(f'PASS: {deb.name} and {rpm.name} hold the {len(agent_files)} files of {out}/ byte for byte, the rpm/deb marker, unit, launcher and icon')

if not args.install:
    sys.exit(0)

# ---- install the .deb, start the agent it put on PATH, remove it ----
# --force-depends: adb would come from the distribution's archive, and the agent starts without it
subprocess.run(['sudo', 'dpkg', '--force-depends', '-i', str(deb)], check=True)
try:
    with tempfile.TemporaryDirectory(prefix='phonebox-deb-') as work:
        config = pathlib.Path(work) / 'config.json'
        config.write_text(json.dumps({'deviceSerial': '__package_test__', 'updates': {'auto': False}}))
        env = {**os.environ, 'XDG_DATA_HOME': f'{work}/data', 'XDG_CONFIG_HOME': f'{work}/config'}
        with open(pathlib.Path(work) / 'log', 'w+b') as log:
            proc = subprocess.Popen(['/usr/bin/phonebox-agent', '--config', str(config), '--port', '18766'], stdout=log, stderr=log, env=env)
            try:
                deadline = time.monotonic() + 40
                while True:
                    assert proc.poll() is None, 'the installed agent exited'
                    try:
                        update = json.load(urllib.request.urlopen('http://127.0.0.1:18766/api/update', timeout=3)); break
                    except (OSError, ValueError):
                        assert time.monotonic() < deadline, 'the installed agent did not answer'
                        time.sleep(.3)
                info = json.load(urllib.request.urlopen('http://127.0.0.1:18766/api/info', timeout=3))
                assert info['version'] == args.version, info['version']
                # the marker next to the real file is found through the /usr/bin symlink, so it never updates itself
                assert update['managedBy'] == 'deb' and update['installed'] is False, update
            finally:
                proc.terminate(); proc.wait(15)
                log.seek(0); text = log.read().decode(errors='replace')
    assert 'installed by a package manager (deb)' in text, text
finally:
    subprocess.run(['sudo', 'dpkg', '--purge', 'phonebox'], check=True)
for path in ('/usr/lib/phonebox', '/usr/bin/phonebox-agent', '/usr/lib/systemd/user/phonebox.service'):
    assert not os.path.lexists(path), f'{path} is left after removing the package'
print('PASS: the installed agent runs from /usr/bin/phonebox-agent, leaves updates to the package manager, and removing it leaves nothing')
