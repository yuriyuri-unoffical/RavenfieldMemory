"""Read a scan.py JSONL and list cross-package fingerprint groups for review.

The default JSON report contains no names or digests. Optional --private
creates a new local JSONL of review groups with package/object SHA-256 values.
Optional --audio-times accepts one JSON object per line with source, key and
seconds. The census alone cannot identify clip durations from PCM16 sizes.
No Unity files are opened and no loading or asset settings are changed.
"""
import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "census"))
from report import EXTENSIONS, KINDS, SHA, check, manifest_counts, size

LIMITS = {
    "AnimationClip": "Check bindings, animation events, referenced objects and mutation by scripts.",
    "Mesh": "Exclude readable or unknown meshes. Check colliders, skinning, CPU access and mutation.",
    "Texture2D": "Exclude readable or unknown textures. Check CPU reads, streaming, updates and ownership.",
    "AudioClip": "Preserve original settings. Verify load mode, ownership, playback and first-use latency.",
    "Shader": "Verify engine build, dependencies, variants, runtime support and material state.",
}
BANDS = ("short", "medium", "long", "unknown")


def fingerprint(value):
    check(isinstance(value, str) and SHA.fullmatch(value))
    return value.lower()


def load_times(path):
    result = {}
    if path is not None:
        with path.open(encoding="utf-8-sig") as stream:
            for line in stream:
                row = json.loads(line)
                pair = fingerprint(row["source"]), fingerprint(row["key"])
                seconds = row.get("seconds")
                check(pair not in result)
                check(seconds is None or (type(seconds) in (float, int) and math.isfinite(seconds)
                      and 0 <= seconds <= 86400))
                result[pair] = seconds
    return result


def band(seconds):
    if not seconds:
        return "unknown"
    return "short" if seconds < 2 else "medium" if seconds <= 10 else "long"


def costs():
    return dict(objects=0, serializedBytes=0, externalBytes=0, bytes=0,
                nominalPcm16Bytes=0, unknownPcm16Objects=0)


def add_cost(stats, row):
    raw, extra, pcm, _ = row
    stats["objects"] += 1
    stats["serializedBytes"] += raw
    stats["externalBytes"] += extra
    stats["bytes"] += raw + extra
    if pcm is not None:
        stats["nominalPcm16Bytes"] += pcm
        stats["unknownPcm16Objects"] += int(pcm == 0)


def summary():
    return dict(groups=0, sourceMemberships=0, beyondOne=costs())


def add_group(stats, members):
    stats["groups"] += 1
    stats["sourceMemberships"] += len(members)
    # Keep one largest source representative, using the digest as a stable
    # tie breaker. All cost components come from the same rows.
    keep = max(members, key=lambda src: (sum(members[src][:2]), src))
    for source, row in members.items():
        if source != keep:
            add_cost(stats["beyondOne"], row)


class Scope:
    def __init__(self, times):
        self.times = times
        self.files = self.failed = 0
        self.sources = {}
        self.groups = {k: defaultdict(dict) for k in LIMITS}
        self.by_type = {
            k: dict(limit=limit, inventory=costs(), missingKey=0, localRepeats=0,
                    readableExcluded=0, unknownReadabilityExcluded=0,
                    crossSource=summary(), review=summary())
            for k, limit in LIMITS.items()
        }
        audio = self.by_type["AudioClip"]
        audio["durationInventory"] = {b: costs() for b in BANDS}
        audio["reviewByDuration"] = {b: summary() for b in BANDS}

    def add(self, record):
        self.files += 1
        if "error" in record:
            self.failed += 1
            return
        source = fingerprint(record["source"])
        rows = record["rows"]
        check(isinstance(rows, list))
        proof = hashlib.sha256(json.dumps(rows, separators=(",", ":"), allow_nan=False).encode()).digest()
        if source in self.sources:
            check(self.sources[source] == proof)
            return
        self.sources[source] = proof
        for item in rows:
            check(isinstance(item, list) and len(item) in (5, 6))
            kind, raw, extra, readable, key = item[:5]
            check(kind in KINDS and (readable is None or type(readable) is bool))
            if kind not in LIMITS:
                continue
            info = self.by_type[kind]
            pcm = item[5] if len(item) == 6 else None
            pcm = 0 if pcm is None else size(pcm)
            check(kind == "AudioClip" or pcm == 0)
            key = None if key is None else fingerprint(key)
            audio = kind == "AudioClip"
            duration = band(self.times.get((source, key))) if audio else None
            row = (size(raw), size(extra), pcm if audio else None, duration)
            add_cost(info["inventory"], row)
            if audio:
                add_cost(info["durationInventory"][duration], row)
            allowed = True
            if kind in ("Mesh", "Texture2D") and readable is not False:
                info["readableExcluded" if readable else "unknownReadabilityExcluded"] += 1
                allowed = False
            if key is None:
                info["missingKey"] += 1
                continue
            members = self.groups[kind][key]
            if source in members:
                info["localRepeats"] += 1
                old, eligible = members[source]
                allowed &= eligible
                # Never combine the smallest header from one object with the
                # external stream from another. Prefer lower cost on ties.
                row = min(old, row, key=lambda r: (sum(r[:2]), r[0], r[2] or 0))
            members[source] = row, allowed

    def finish(self, suffix, details):
        for kind, groups in self.groups.items():
            info = self.by_type[kind]
            for key, values in sorted(groups.items()):
                if len(values) < 2:
                    continue
                add_group(info["crossSource"], {s: r for s, (r, _) in values.items()})
                review = {s: r for s, (r, ok) in values.items() if ok}
                if len(review) < 2:
                    continue
                add_group(info["review"], review)
                grouping = None
                if kind == "AudioClip":
                    buckets = {row[3] for row in review.values()}
                    grouping = next(iter(buckets)) if len(buckets) == 1 else "unknown"
                    add_group(info["reviewByDuration"][grouping], review)
                if details is not None:
                    details.append(dict(suffix=suffix, kind=kind, key=key, duration=grouping,
                                        sources=[dict(source=src, serializedBytes=row[0], externalBytes=row[1],
                                                      nominalPcm16Bytes=row[2] or None)
                                                 for src, row in sorted(review.items())]))
        return dict(files=self.files, failedFiles=self.failed, distinctScannedSources=len(self.sources),
                    repeatedScannedFiles=self.files-self.failed-len(self.sources), types=self.by_type)


def plan(scan, manifest=None, expected_files=None, audio_times=None, private=None):
    wanted = manifest_counts(manifest) if manifest is not None else None
    times = load_times(audio_times)
    scopes = {ext: Scope(times) for ext in EXTENSIONS}
    selected = 0
    with scan.open(encoding="utf-8-sig") as stream:
        for line in stream:
            record = json.loads(line)
            ext, source = record["suffix"], record.get("source")
            check(record["version"] == 1 and ext in scopes)
            check(source is not None or "error" in record)
            source = fingerprint(source) if source is not None else None
            if wanted is not None:
                if not wanted[ext, source]:
                    continue
                wanted[ext, source] -= 1
            scopes[ext].add(record)
            selected += 1
    if wanted is not None and sum(wanted.values()):
        raise ValueError("manifest digest or multiplicity mismatch")
    if expected_files is not None and selected != expected_files:
        raise ValueError("unexpected file count")
    details = [] if private is not None else None
    result = dict(
        version=1, selectedFiles=selected, manifestChecked=manifest is not None,
        scope="Offline review only. Runtime equivalence, lifetimes and memory effects remain unverified.",
        counting="Separate RFC and RFL pools. Inventory counts objects once per distinct source SHA-256. "
                 "Cross-source groups use one smallest representative per source. BeyondOne excludes "
                 "one largest representative. Review additionally excludes readable and unknown meshes and textures.",
        units="Bytes sum serialized and external bytes. Nominal PCM16 is a separate decoded-size estimate.",
        durations="Seconds under 2, 2 through 10, over 10. Missing, zero or conflicting group bands stay unknown.",
        **{ext[1:]: scope.finish(ext, details) for ext, scope in scopes.items()})
    if private is not None:
        check(private.suffix.lower() == ".jsonl")
        with private.open("x", encoding="utf-8", newline="\n") as out:
            for entry in details:
                print(json.dumps(entry, sort_keys=True, separators=(",", ":")), file=out)
    return result


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scan", type=Path)
    parser.add_argument("--manifest", type=Path)
    parser.add_argument("--expected-files", type=int)
    parser.add_argument("--audio-times", type=Path)
    parser.add_argument("--private", type=Path, help="New local .jsonl with source and object hashes.")
    args = parser.parse_args(argv)
    try:
        result = plan(**vars(args))
    except (OSError, ValueError, TypeError, AttributeError, KeyError, ArithmeticError, RecursionError):
        print('{"error":"Invalid census, selection, duration data or output path."}', file=sys.stderr)
        return 1
    print(json.dumps(result, sort_keys=True, indent=2, allow_nan=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
