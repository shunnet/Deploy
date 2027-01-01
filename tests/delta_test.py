"""Exercise the same embedded Bash/Python script in an isolated Linux directory."""

import hashlib
import json
import os
import pathlib
import pwd
import subprocess
import tempfile
import zipfile


SCRIPT = pathlib.Path(__file__).resolve().parents[1] / 'Snet.Deploy' / 'services' / 'delta.sh'


def checksum(value):
    return hashlib.sha256(value).hexdigest().upper()


def run():
    with tempfile.TemporaryDirectory(prefix='snet-delta-') as work:
        base = pathlib.Path(work) / 'app'
        archive = pathlib.Path(work) / 'uploaded.zip'
        release = base / 'releases' / '1.0'
        user = pwd.getpwuid(os.getuid()).pw_name
        config = 'appsettings.Production.json'
        payload = {'Demo.dll': b'unchanged', config: b'old', 'new/a.txt': b'new',
                   'nested/中文.bin': b'1234', 'empty/': b''}
        request = json.dumps({name: len(data) for name, data in payload.items()}) + '\n'

        def invoke(operation, digest='', success=True):
            env = dict(os.environ, user=user, service='fixture', scope='user', preserve='1',
                       base=str(base), archive=str(archive), operation=operation, digest=digest)
            result = subprocess.run(['bash', str(SCRIPT)], env=env, input=request, text=True,
                                    capture_output=True, timeout=15, check=False)
            assert (result.returncode == 0) == success, result
            return result.stdout.strip()

        assert invoke('inspect') == '[]'
        assert not base.exists()
        release.mkdir(parents=True)
        (base / '.snet-service').write_text(f'fixture\nuser {user}\n')
        (base / '.snet-lock').touch()
        (base / 'current').symlink_to('releases/1.0')
        (release / '.snet-version').write_text('1.0\n')
        (release / '.snet-files.json').write_text('{}')
        (release / 'Demo.dll').write_bytes(payload['Demo.dll'])
        (release / config).write_bytes(b'site')
        (release / 'nested').mkdir()
        (release / 'nested/中文.bin').write_bytes(b'4321')
        (release / 'old.dll').write_bytes(b'retained')
        with (release / 'live.db').open('wb') as database:
            database.truncate(20 << 30)
        files = {name: (size, sha) for name, size, sha in json.loads(invoke('inspect'))}
        assert files == {'Demo.dll': (9, checksum(b'unchanged')), config: (4, checksum(b'site')),
                         'nested/中文.bin': (4, checksum(b'4321')), 'old.dll': (8, ''), 'live.db': (20 << 30, '')}

        def package(corrupt=False, traversal=False):
            manifest = []
            with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED) as delta:
                for index, (name, data) in enumerate(payload.items()):
                    reuse = name in ('Demo.dll', config)
                    if name == config:
                        data = b'site'
                    if not reuse and not name.endswith('/'):
                        delta.writestr(f'data/{index}', b'bad' if corrupt else data)
                    manifest.append(dict(Path='../outside' if traversal else name, Bytes=len(data),
                                         Reuse=reuse, Hash='' if name.endswith('/') else checksum(data)))
                raw = json.dumps(manifest).encode()
                delta.writestr('manifest.json', raw)
            return checksum(raw)

        def reject(digest):
            before = archive.read_bytes()
            invoke('restore', digest, success=False)
            assert archive.read_bytes() == before
            assert {item.name for item in pathlib.Path(work).iterdir()} == {'app', 'uploaded.zip'}
            assert (base / 'current').readlink() == pathlib.Path('releases/1.0')

        reject(package(corrupt=True))
        reject(package(traversal=True))
        digest = package()
        reject('0' * 64)
        (release / 'Demo.dll').write_bytes(b'modified!')
        reject(digest)
        (release / 'Demo.dll').unlink()
        (release / 'Demo.dll').symlink_to('old.dll')
        reject(digest)
        invoke('inspect', success=False)
        (release / 'Demo.dll').unlink()
        (release / 'Demo.dll').write_bytes(payload['Demo.dll'])
        (base / '.snet-service').write_text(f'other\nuser {user}\n')
        reject(digest)
        (base / '.snet-service').write_text(f'fixture\nuser {user}\n')
        assert invoke('restore', digest) == 'SNET_DELTA_READY'
        with zipfile.ZipFile(archive) as restored:
            assert restored.testzip() is None
            assert restored.namelist() == list(payload)
            assert {item: restored.read(item) for item in payload} == {**payload, config: b'site'}
        assert (release / 'old.dll').read_bytes() == b'retained'
        assert (release / 'live.db').stat().st_size == 20 << 30
        print('OK read-only inventory, verified rebuild, stale file, symlink, wrong owner and corrupt payload')


if __name__ == '__main__':
    run()
