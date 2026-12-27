"""Compare every selected installed FLAC sample; not runtime bank readiness evidence."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess

p = argparse.ArgumentParser()
p.add_argument('--evidence', type=Path, required=True)
p.add_argument('--reference-decoder', type=Path, required=True)
p.add_argument('--production-decoder', type=Path, required=True)
p.add_argument('--output', type=Path, required=True)
a = p.parse_args()
evidence = json.loads(a.evidence.read_text())
a.output.mkdir(parents=True, exist_ok=True)
count = 0
for entry in evidence['Payloads']:
    if entry['Format'] != 8:
        continue
    count += 1
    with (Path(evidence['InstallRoot']) / 'sound' / entry['File']).open('rb') as bank:
        bank.seek(entry['Offset'])
        encoded = bank.read(entry['Bytes'])
    assert hashlib.md5(encoded).hexdigest() == entry['EncodedMd5']
    assert hashlib.sha256(encoded).hexdigest() == entry['Sha256']
    assert entry['Bits'] == 16 and encoded[:4] == b'fLaC'
    stem = f"{entry['Id']:08x}"
    payload = a.output / (stem + '.flac')
    reference = a.output / (stem + '.reference.s16le')
    production = a.output / (stem + '.production.s16le')
    payload.write_bytes(encoded)
    result = subprocess.run([str(a.reference_decoder.resolve()), str(payload.resolve()),
        str(reference.resolve())], check=True, capture_output=True, text=True)
    expected = (f"frames={entry['Frames']} channels={entry['Channels']} "
        f"rate={entry['Rate']} bits=16")
    assert result.stdout.strip() == expected, result.stdout
    subprocess.run([str(a.production_decoder.resolve()), '--decode-flac',
        str(payload.resolve()), str(production.resolve()), str(entry['Channels']),
        str(entry['Rate']), str(entry['Frames'])], check=True)
    actual = production.read_bytes()
    assert len(actual) == entry['Frames'] * entry['Channels'] * 2
    assert actual == reference.read_bytes(), ('PCM mismatch', stem)
    print(f"selected asset={stem} frames={entry['Frames']} channels={entry['Channels']} "
        f"rate={entry['Rate']} allSamplesEqual=true "
        f"PCM_SHA256={hashlib.sha256(actual).hexdigest()} PASS")
assert count == 8, ('Selected evidence changed', count)
print('All eight selected installed FLAC16 assets every PCM sample equal PASS')
