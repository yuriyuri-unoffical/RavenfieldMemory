"""Aggregate scan.py JSONL without exposing file paths, source hashes or object keys.

Run report.py all.jsonl [--manifest staging.sha256] [--expected-files 366].
Each JSONL line represents one file instance. An optional SHA256SUMS list selects
a multiset of (extension, digest) pairs, never a set of distinct digests.
"""
import argparse
from collections import Counter
import json
import math
from pathlib import Path, PureWindowsPath
import re
import sys

KINDS = ('Texture2D', 'AudioClip', 'Mesh', 'AnimationClip', 'Shader', 'RenderTexture')
EXTENSIONS = ('.rfc', '.rfl')
SHA = re.compile(r'[0-9a-fA-F]{64}')
BUILD = re.compile(r'\d{1,4}\.\d{1,3}\.\d{1,3}[a-z]{1,2}\d{1,4}(?:c\d{1,3}|Linux)?', re.ASCII)
CODECS = {0: 'uncompressed', 1: 'LZMA', 2: 'LZ4', 3: 'LZ4HC'}
ERRORS = {'ValueError', 'KeyError', 'TypeError', 'AssertionError', 'RuntimeError',
          'NotImplementedError', 'OverflowError', 'PermissionError', 'FileNotFoundError',
          'OSError', 'IndexError', 'MemoryError', 'LZMAError', 'EOFError', 'UnicodeDecodeError',
          'BufferError', 'ModuleNotFoundError', 'ImportError', 'AttributeError', 'error'}


def check(valid):
    if not valid:
        raise ValueError('invalid input')


def size(n):
    check(type(n) is int and 0 <= n < 2**63)
    return n


def milliseconds(t):
    check(type(t) in (int, float) and math.isfinite(t) and 0 <= t < 2**63)
    return t


def pct(part, total):
    return round(100 * part / total, 4) if total else None


def manifest_counts(path):
    counts = Counter()
    paths = set()
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        check(len(line) > 66 and SHA.fullmatch(line[:64]) and line[64:66] in ('  ', ' *'))
        rel = PureWindowsPath(line[66:])
        suffix = rel.suffix.lower()
        check(suffix in EXTENSIONS and not rel.anchor and '..' not in rel.parts)
        check(rel not in paths)
        paths.add(rel)
        counts[suffix, line[:64].lower()] += 1
    check(counts)
    return counts


class Group:
    def __init__(self):
        self.totals = Counter()
        self.by_type = {kind: Counter() for kind in KINDS}
        self.by_key = {kind: {} for kind in KINDS}
        self.builds = Counter()
        self.codecs = Counter()
        self.errors = Counter()
        self.issues = Counter()
        self.sources = Counter()

    def add(self, record):
        t = self.totals
        t['files'] += 1
        t['sumTotalMs'] += milliseconds(record['totalMs'])
        if 'sourceBytes' in record:
            t['sourceBytes'] += size(record['sourceBytes'])
        if record.get('source'):
            self.sources[record['source'].lower()] += 1
        if 'error' in record:
            err = record['error']
            self.errors[err if err in ERRORS else 'Other'] += 1
            return
        check('sourceBytes' in record and record.get('source') and isinstance(record['rows'], list))
        t['scanned'] += 1
        t['decodedBytes'] += size(record['decoded'])
        t['cabinets'] += size(record['cabinets'])
        t['sumDecodeMs'] += milliseconds(record['decodeMs'])
        t['otherObjects'] += size(record['other'].get('otherObjects', 0))
        t['otherSerializedBytes'] += size(record['other'].get('otherObjectBytes', 0))
        build = record['build']
        self.builds[build if BUILD.fullmatch(build) else 'other'] += 1
        modes = sorted({CODECS.get(size(v), 'other') for v in record['codecs']})
        self.codecs['+'.join(modes) or 'unknown'] += 1
        for issue, count in record['issues'].items():
            kind, _, err = issue.partition('_')
            label = issue if kind in KINDS and err in ERRORS else 'Other'
            self.issues[label] += size(count)
        for kind, elapsed in record['scanNs'].items():
            self.by_type[kind]['scanNs'] += size(elapsed)
        # A repeated fingerprint in one file is only one cross-file candidate.
        # For different normalized header lengths, use the smallest local cost.
        local = {}
        for kind, raw, external, readable, key, pcm in record['rows']:
            stats = self.by_type[kind]
            n = size(raw) + size(external)
            stats['objects'] += 1
            stats['serializedBytes'] += raw
            stats['externalBytes'] += external
            stats['bytes'] += n
            check(readable is None or type(readable) is bool)
            if readable is not None:
                stats['readabilityKnown'] += 1
                if readable:
                    stats['readable'] += 1
                    stats['readableBytes'] += n
            if size(pcm):
                check(kind == 'AudioClip')
                stats['nominalPcm16Bytes'] += pcm
                stats['positivePcmEstimates'] += 1
            if key is None:
                continue
            check(SHA.fullmatch(key))
            stats['fingerprinted'] += 1
            stats['fingerprintedBytes'] += n
            pair = (kind, key.lower())
            if pair in local:
                stats['withinFileExtraCopies'] += 1
            local[pair] = min(local.get(pair, n), n)
        for (kind, key), n in local.items():
            reps = self.by_key[kind]
            if key in reps:
                count, largest = reps[key]
                stats = self.by_type[kind]
                stats['crossFileGroups'] += int(count == 1)
                stats['crossFileExtraCopies'] += 1
                # Keep one largest copy. The running sum is independent of order.
                stats['crossFileCandidateBytes'] += min(largest, n)
                reps[key] = (count + 1, max(largest, n))
            else:
                reps[key] = (1, n)

    def summary(self):
        t = self.totals
        grand = sum(self.by_type.values(), Counter())
        result = {k: t[k] for k in ('files', 'scanned', 'sourceBytes', 'decodedBytes',
                                     'cabinets', 'otherObjects', 'otherSerializedBytes')}
        result.update(failed=sum(self.errors.values()), errors=self.errors, objectIssues=self.issues,
                      fileCoveragePct=pct(t['scanned'], t['files']), builds=self.builds,
                      codecCombinations=self.codecs, repeatedFileDigests=sum(self.sources.values())-len(self.sources),
                      targetObjects=grand['objects'], targetBytes=grand['bytes'],
                      targetFingerprintCoveragePct=pct(grand['fingerprinted'], grand['objects']),
                      sumTotalMs=round(t['sumTotalMs'], 2), sumDecodeMs=round(t['sumDecodeMs'], 2),
                      sumObjectScanMs=round(grand['scanNs']/1e6, 3))
        result['types'] = {}
        for kind, s in self.by_type.items():
            row = {k: s[k] for k in ('objects', 'serializedBytes', 'externalBytes', 'bytes',
                    'fingerprinted', 'fingerprintedBytes', 'withinFileExtraCopies', 'crossFileGroups',
                    'crossFileExtraCopies', 'crossFileCandidateBytes')}
            row.update(targetBytesPct=pct(s['bytes'], grand['bytes']),
                       fingerprintCoveragePct=pct(s['fingerprinted'], s['objects']),
                       fingerprintByteCoveragePct=pct(s['fingerprintedBytes'], s['bytes']),
                       crossFileExtraCopiesPct=pct(s['crossFileExtraCopies'], s['fingerprinted']),
                       crossFileCandidateBytesPct=pct(s['crossFileCandidateBytes'], s['fingerprintedBytes']),
                       sumObjectScanMs=round(s['scanNs']/1e6, 3),
                       objectScanTimePct=pct(s['scanNs'], grand['scanNs']))
            if kind in ('Texture2D', 'Mesh'):
                row.update(readabilityKnown=s['readabilityKnown'], readable=s['readable'],
                           readabilityCoveragePct=pct(s['readabilityKnown'], s['objects']),
                           readableOfKnownPct=pct(s['readable'], s['readabilityKnown']),
                           readableBytes=s['readableBytes'])
            if kind == 'AudioClip':
                row.update(nominalPcm16Bytes=s['nominalPcm16Bytes'], positivePcmEstimates=s['positivePcmEstimates'])
            result['types'][kind] = row
        return result


def aggregate(source, manifest=None, expected_files=None):
    wanted = manifest_counts(manifest) if manifest is not None else None
    groups = {ext: Group() for ext in EXTENSIONS}
    selected = 0
    with source.open(encoding='utf-8-sig') as stream:
        for line in stream:
            record = json.loads(line)
            ext, digest = record['suffix'], record.get('source')
            check(record['version'] == 1 and ext in groups)
            check(digest is None and 'error' in record or SHA.fullmatch(digest))
            if wanted is not None:
                key = (ext, digest.lower() if digest else None)
                if not wanted[key]:
                    continue
                wanted[key] -= 1
            groups[ext].add(record)
            selected += 1
    if wanted and sum(wanted.values()):
        raise ValueError('manifest digest or multiplicity mismatch')
    if expected_files is not None and selected != expected_files:
        raise ValueError('unexpected file count')
    return dict(version=1, selectedFiles=selected, manifestChecked=manifest is not None,
                scope='Offline payload estimates. Not RAM, proven shareability or measured savings.',
                timing='Sum of worker times, not elapsed wall time. Object times are scanner costs.',
                counting='Each input line is one file. Cross-file counts keep one representative per file and exclude one largest copy per group. Unknown external sizes may be omitted. Percentages with no denominator are null.',
                **{ext[1:]: group.summary() for ext, group in groups.items()})


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('scan', type=Path)
    parser.add_argument('--manifest', type=Path)
    parser.add_argument('--expected-files', type=int)
    args = parser.parse_args(argv)
    try:
        report = aggregate(args.scan, args.manifest, args.expected_files)
    except (OSError, ValueError, KeyError, TypeError, AttributeError, ArithmeticError, RecursionError) as exc:
        message = str(exc) if type(exc) is ValueError else ''
        if message not in ('manifest digest or multiplicity mismatch', 'unexpected file count'):
            message = 'invalid or unreadable census input'
        print(json.dumps(dict(error=message)), file=sys.stderr)
        return 1
    print(json.dumps(report, sort_keys=True, indent=2, allow_nan=False))
    return 0


if __name__ == '__main__':
    sys.exit(main())
