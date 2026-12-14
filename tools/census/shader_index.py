"""Build a local hash-only index from trusted game content. No bundles are written."""
import argparse
from collections import Counter, defaultdict
from concurrent.futures import ProcessPoolExecutor
import hashlib
from pathlib import Path
import struct
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from scan import check, files, unpack

M = 1 << 20
EXTERNALS = {
    "resources/unity_builtin_extra": "00000000000000000f00000000000000",
    "library/unity default resources": "00000000000000000e00000000000000",
}

def sha(b):
    return hashlib.sha256(b).hexdigest()


def inspect_file(arg):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    path, scratch = arg
    try:
        check(path.suffix.lower() == ".rfc" and not path.is_symlink())
        check(not path.with_name(path.name + ".patch").exists() and not path.with_suffix(".patch").exists())
        with path.open("rb") as source, tempfile.TemporaryFile(dir=scratch) as stream:
            length = path.stat().st_size
            check(0 < length <= 96*M)
            file_id = hashlib.file_digest(source, "sha256").hexdigest()
            source.seek(0)
            entries, build, size, _ = unpack(source, stream, length)
            legacy = build in ("5.6.7f1", "5.6.3p1")
            check((legacy or build.startswith("2020.3.")) and size <= 256*M)
            (cab, start, span), = [(n, pos, amount) for n, (pos, amount, tag) in entries.items() if tag & 4]
            check(span <= 96*M)
            stream.seek(start)
            data = stream.read(span)
            source.seek(0)
            check(hashlib.file_digest(source, "sha256").hexdigest() == file_id)
        sf = SerializedFile(EndianBinaryReader(data), name=cab)
        check(sf._enable_type_tree and sf.header.version == (17 if legacy else 22) and sf.header.file_size == span)
        check(sf.unity_version == build and len(sf.objects) <= 250000)
        for external in sf.externals:
            check(external.type == 0 and EXTERNALS.get(external.path.lower()) == external.guid.hex())
        shaders = {}
        materials = {}
        for pid, obj in sf.objects.items():
            kind = obj.type.value
            if kind not in (21, 48):
                continue
            check(obj.serialized_type.node is not None and len(obj.serialized_type.old_type_hash) == 16)
            raw = obj.get_raw_data()
            check(len(raw) == obj.byte_size)
            if kind == 48:
                # The exact serialized payload covers the compiled program, import
                # flags and dependency pointers. Also hash their destinations below.
                fields = obj.read_typetree()
                parsed = fields["m_ParsedForm"]
                dep = fields["m_Dependencies"]
                digest = hashlib.sha256(struct.pack("<IIQ", kind, sf.header.version, len(raw)))
                digest.update(obj.serialized_type.old_type_hash)
                digest.update(raw)
                shaders[pid] = (parsed["m_Name"], digest.digest(), dep,
                                not fields.get("m_NonModifiableTextures", None if legacy else True) and not parsed["m_Dependencies"], len(raw))
            else:
                fields = obj.read_typetree()
                name = fields["m_Name"]
                materials[name] = None if name in materials else fields["m_Shader"]
        counts = Counter(value[0] for value in shaders.values())
        memo = {}
        def fingerprint(pid, chain):
            check(pid not in chain and len(chain) < 12)
            if pid in memo:
                return memo[pid]
            name, digest, dependencies, safe, _ = shaders[pid]
            check(safe and name and counts[name] == 1)
            h = hashlib.sha256(build.encode("ascii") + b"\0" + digest)
            for pointer in dependencies:
                fid = pointer["m_FileID"]
                if fid == 0:
                    h.update(b"L" + fingerprint(pointer["m_PathID"], chain + (pid,)))
                else:
                    # Only the known built-in resource table, with the exact
                    # same referenced object, same build and same type tree.
                    check(legacy and 0 < fid <= len(sf.externals))
                    ext = sf.externals[fid - 1]
                    check(ext.path.lower() == "resources/unity_builtin_extra" and pointer["m_PathID"] == 6)
                    h.update(b"B" + ext.path.encode("utf-8") + b"\0" + struct.pack("<q", 6))
            memo[pid] = h.digest()
            return memo[pid]
        result = []
        for name, ref in materials.items():
            if not name or not ref or ref["m_FileID"] != 0:
                continue
            pid = ref["m_PathID"]
            if pid not in shaders:
                continue
            try:
                shader, _, _, _, byte_count = shaders[pid]
                group = fingerprint(pid, ()).hex()
                check(shader in ("Standard", "Standard (Specular setup)") or
                      shader.startswith(("Legacy Shaders/", "Unlit/", "Particles/", "Mobile/", "Sprites/", "UI/")))
                binding = sha((name + "\0" + shader).encode("utf8"))
                result.append((file_id, binding, group, byte_count))
            except (KeyError, ValueError):
                continue
        return result, "ok"
    except Exception as exc:
        return [], type(exc).__name__


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--workers", type=int, choices=range(1, 5), default=2)
    args = parser.parse_args()
    root = args.library.resolve(strict=True)
    output = args.output.resolve()
    check(root.is_dir() and not output.is_relative_to(root))
    targets = [p for p in files(root) if p.suffix.lower() == ".rfc"]
    build(targets, output, args.workers)


def build(targets, output, workers):
    checksum = output.with_name(output.name + ".sha256")
    check(not output.exists() and not checksum.exists())
    output.parent.mkdir(exist_ok=True, parents=True)
    groups, stats, rows = defaultdict(set), Counter(), set()
    with ProcessPoolExecutor(workers) as pool:
        for records, status in pool.map(inspect_file, ((p, output.parent) for p in targets)):
            stats[status] += 1
            for packet, binding, group, size in records:
                groups[group].add(packet)
                rows.add((packet, binding, group, size))
    rows = sorted(r for r in rows if len(groups[r[2]]) >= 2)
    payload = ("RFM-SHADER-1\n" + "".join("%s\t%s\t%s\t%d\n" % r for r in rows)).encode("ascii")
    check(rows and len(payload) <= 16*M)
    with output.open("xb") as f:
        f.write(payload)
    with checksum.open("x", encoding="ascii") as f:
        f.write(sha(payload))
    print(dict(inputs=len(targets), parsed=stats["ok"], matched=len(set(r[0] for r in rows)),
               bindings=len(rows), groups=len(set(r[2] for r in rows)), status=dict(stats)))


if __name__ == "__main__":
    main()
