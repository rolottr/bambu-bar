#!/usr/bin/env bash
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
version="${1:-}"
output="$repo/build/linux/Bambu-Bar.plasmoid"
mkdir -p "$(dirname "$output")"
python3 - "$repo/linux/plasma" "$output" "$repo/LICENSE" "$repo/project.yml" "$version" <<'PY'
import json, pathlib, re, sys, zipfile, tempfile, subprocess
root = pathlib.Path(sys.argv[1])
version = sys.argv[5]
if not version:
    match = re.search(r'^\s*MARKETING_VERSION:\s*"?([0-9.]+)"?', pathlib.Path(sys.argv[4]).read_text(encoding='utf-8'), re.M)
    if not match:
        raise SystemExit('No MARKETING_VERSION in project.yml')
    version = match.group(1)
with zipfile.ZipFile(sys.argv[2], 'w', zipfile.ZIP_DEFLATED) as archive:
    for path in sorted(root.rglob('*')):
        if path.is_file():
            rel = path.relative_to(root)
            if rel.as_posix() == 'metadata.json':
                meta = json.loads(path.read_text(encoding='utf-8'))
                meta['KPlugin']['Version'] = version
                zi = zipfile.ZipInfo('metadata.json')
                zi.create_system = 3
                zi.external_attr = (0o100644 << 16)
                zi.compress_type = zipfile.ZIP_DEFLATED
                archive.writestr(zi, json.dumps(meta, indent=2) + '\n')
            else:
                archive.write(path, rel)
    archive.write(sys.argv[3], 'LICENSE')
    native = root.parent / 'native'
    archive.write(native / 'kde/Kit.qml', 'contents/ui/NativeKit.qml')
    for path in sorted((native / 'common').glob('*.qml')):
        archive.write(path, 'contents/ui/common/' + path.name)
    with tempfile.TemporaryDirectory() as directory:
        subprocess.run(['python3', str(root.parent / 'scripts/generate-tray-icons.py'), directory], check=True)
        for path in sorted(pathlib.Path(directory).glob('*.svg')):
            archive.write(path, 'contents/ui/tray-icons/' + path.name)
PY
printf 'Local Plasma widget: %s\n' "$output"
