#!/usr/bin/env python3
"""
Package dotnet publish output for Linux and macOS. Runs on any OS (including Windows)
and sets executable bits in the archive: executables are identified by their ELF or Mach-O signature.

  package.py linux <publish-dir> <out-dir> <version>   -> Branches-linux-x64.tar.gz
  package.py macos <publish-dir> <out-dir> <version> <arm64|x64>  -> Branches-macos-<arch>.zip (Branches.app)
"""
import io
import os
import stat
import sys
import tarfile
import time
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PACKAGING = os.path.join(ROOT, 'packaging')
EXECUTABLE_MAGIC = (b'\x7fELF', b'\xcf\xfa\xed\xfe', b'\xce\xfa\xed\xfe', b'\xfe\xed\xfa\xcf', b'\xfe\xed\xfa\xce', b'\xca\xfe\xba\xbe')


def is_executable(path):
    """A native executable or a script with #!: needs mode 755 in the archive."""
    if path.endswith(('.so', '.dylib', '.dll', '.json', '.pdb')):
        return False
    with open(path, 'rb') as fh:
        head = fh.read(4)
    return head in EXECUTABLE_MAGIC or head[:2] == b'#!'


def walk(folder):
    for base, dirs, files in os.walk(folder):
        dirs.sort()
        for name in sorted(files):
            if name.endswith('.pdb'):
                continue
            full = os.path.join(base, name)
            yield full, os.path.relpath(full, folder).replace(os.sep, '/')


def read_text(*parts):
    with open(os.path.join(PACKAGING, *parts), encoding='utf-8') as fh:
        return fh.read().replace('\r\n', '\n')


def read_bytes(*parts):
    with open(os.path.join(PACKAGING, *parts), 'rb') as fh:
        return fh.read()


class Archive:
    """Shared entry writer for tar and zip: archive path, contents, and executable flag."""

    def __init__(self, path, kind):
        self.kind = kind
        self.now = time.time()
        if kind == 'tar':
            self.tar = tarfile.open(path, 'w:gz', format=tarfile.PAX_FORMAT)
        else:
            self.zip = zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED)

    def add(self, name, data, executable):
        mode = 0o755 if executable else 0o644
        if self.kind == 'tar':
            info = tarfile.TarInfo(name)
            info.size = len(data)
            info.mode = mode
            info.mtime = self.now
            self.tar.addfile(info, io.BytesIO(data))
        else:
            info = zipfile.ZipInfo(name, time.localtime(self.now)[:6])
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 3  # Unix: otherwise macOS extractors will not apply the file mode.
            info.external_attr = (stat.S_IFREG | mode) << 16
            self.zip.writestr(info, data)

    def add_file(self, name, path):
        with open(path, 'rb') as fh:
            self.add(name, fh.read(), is_executable(path))

    def close(self):
        (self.tar if self.kind == 'tar' else self.zip).close()


def package_linux(publish, out, version):
    target = os.path.join(out, 'Branches-linux-x64.tar.gz')
    archive = Archive(target, 'tar')
    prefix = 'Branches/'
    for full, rel in walk(publish):
        archive.add_file(prefix + rel, full)
    archive.add(prefix + 'branches.desktop', read_text('linux', 'branches.desktop').encode(), False)
    archive.add(prefix + 'install.sh', read_text('linux', 'install.sh').encode(), True)
    archive.add(prefix + 'branches.png', read_bytes('icons', 'app-256.png'), False)
    archive.add(prefix + 'VERSION', (version + '\n').encode(), False)
    archive.close()
    return target


def package_macos(publish, out, version, arch):
    target = os.path.join(out, f'Branches-macos-{arch}.zip')
    archive = Archive(target, 'zip')
    app = 'Branches.app/Contents/'
    plist = read_text('macos', 'Info.plist').replace('{VERSION}', version)
    archive.add(app + 'Info.plist', plist.encode(), False)
    archive.add(app + 'PkgInfo', b'APPL????', False)
    archive.add(app + 'Resources/app.icns', read_bytes('icons', 'app.icns'), False)
    for full, rel in walk(publish):
        archive.add_file(app + 'MacOS/' + rel, full)
    archive.add('README-macOS.txt', read_text('macos', 'README-macOS.txt').encode(), False)
    archive.close()
    return target


def main(argv):
    if len(argv) < 5:
        print(__doc__)
        return 2
    kind, publish, out, version = argv[1:5]
    os.makedirs(out, exist_ok=True)
    if kind == 'linux':
        print(package_linux(publish, out, version))
    elif kind == 'macos':
        print(package_macos(publish, out, version, argv[5] if len(argv) > 5 else 'arm64'))
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
