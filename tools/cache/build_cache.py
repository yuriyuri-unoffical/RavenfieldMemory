"""Build local 128 KiB UnityFS caches. Use Python 3.11+ with -I -B.

The source library is read-only. Keep the cache private and outside the
library. A new entry is published only after a second pass over its decoded
blocks. Existing entries use the source and cache SHA-256; --verify also
rechecks their decompressed bytes and type trees. v1 is lossless. Opting in
to --audio-tiers publishes RFCs separately in v2 with AudioClip load edits.
"""
import argparse
import collections
import concurrent.futures
import gc
import hashlib
import io
import itertools
import os
from pathlib import Path
import re
import struct
import sys
import tempfile
from typing import NamedTuple
import zlib

import lz4.block
from UnityPy.files import SerializedFile
from UnityPy.streams import EndianBinaryReader

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "census"))
from scan import cstr, files, get, inflate, linked
sys.path.insert(0, str(Path(__file__).resolve().parent))
from asset_policy import cache_audio_edit, Reject

M = 1 << 20
CHUNK = 128 * 1024
LEGACY = {"5.6.2f1", "5.6.3f1", "5.6.3p1", "5.6.7f1"}
CURRENT = re.compile(r"2020\.3\.(?:[0-9]|[1-4][0-9])f1(?:c[12])?")
PACK = struct.pack


class Skip(ValueError):
    pass


def require(condition, reason):
    if not condition:
        raise Skip(reason)


class Header(NamedTuple):
    version: int
    target: str
    build: str
    flags: int
    checksum: bytes
    blocks: tuple
    entries: tuple

    @property
    def decoded(self):
        return sum(block[0] for block in self.blocks)


def header(f):
    """Parse the two supported layouts, leaving the stream at its payload."""
    length = f.seek(0, 2)
    f.seek(0)
    require(cstr(f) == "UnityFS", "signature")
    version, = get(f, ">I")
    target, build = cstr(f), cstr(f)
    require(target == "5.x.x" and ((version == 6 and build in LEGACY) or
            (version in (7, 8) and CURRENT.fullmatch(build))), "version")
    total, packed, plain, flags = get(f, ">QIII")
    require(total == length and flags in (0x40, 0x43, 0x240, 0x243)
            and 0 < packed <= 4*M and 24 <= plain <= 4*M, "layout")
    if version >= 7:
        f.seek((f.tell()+15) & ~15)
    table = io.BytesIO()
    inflate(f, table, plain, packed, flags & 63)
    if flags & 512:
        f.seek((f.tell()+15) & ~15)
    table.seek(0)
    checksum = table.read(16)
    count, = get(table, ">I")
    require(0 < count <= 32768, "blocks")
    blocks = tuple(get(table, ">IIH") for _ in range(count))
    decoded = sum(n for n, _, _ in blocks)
    require(0 < decoded <= 4096*M and all(n and stored for n, stored, _ in blocks)
            and f.tell() + sum(b[1] for b in blocks) == length, "payload")
    count, = get(table, ">I")
    require(0 < count <= 10000, "nodes")
    entries, names, end = [], set(), 0
    for _ in range(count):
        start, size, tag = get(table, ">QQI")
        name = cstr(table)
        require(start >= end and start + size <= decoded and tag in (0, 4)
                and name and name not in names, "directory")
        names.add(name)
        entries.append((start, size, tag, name))
        end = start + size
    require(table.tell() == plain and any(row[2] == 4 for row in entries), "directory")
    return Header(version, target, build, flags, checksum, blocks, tuple(entries))


class CheckedWriter:
    """Hash at inflate time, before any read back from the scratch disk."""
    def __init__(self, raw):
        self.raw = raw
        self.sha = hashlib.sha256()
        self.crc = 0

    def tell(self):
        return self.raw.tell()

    def write(self, data):
        require(self.raw.write(data) == len(data), "short-write")
        self.sha.update(data)
        self.crc = zlib.crc32(data, self.crc)


def decode(f, raw, h):
    """Read one UnityFS payload into a seekable scratch stream, never a bundle-sized buffer."""
    checked = CheckedWriter(raw)
    for size, stored, flags in h.blocks:
        inflate(f, checked, size, stored, flags & 63)
    require(raw.tell() == h.decoded, "length")
    return checked.sha.hexdigest(), checked.crc


def audio_block(data, edits, reverse=False):
    if not edits:
        return data
    block = bytearray(data)
    for offset, value in edits:
        require(value in (1, 2) and 0 <= offset < len(block) and
                block[offset] == (value if reverse else 0), "audio-edit")
        block[offset] = 0 if reverse else value
    return block


def resource_blocks(h, edits):
    # A streamed clip must be readable as one contiguous span. Include both
    # boundary blocks, even when a cabinet or another resource shares them.
    if not edits or not any(value == 2 for group in edits.values() for _, value in group):
        return set()
    return {block for pos, size, tag, name in h.entries
            if not tag and size and name.endswith(".resource")
            for block in range(pos // CHUNK, (pos + size + CHUNK - 1) // CHUNK)}


def write_blocks(raw, out, h, edits=None):
    count = (h.decoded + CHUNK - 1) // CHUNK
    nodes = PACK(">I", len(h.entries)) + b"".join(
        PACK(">QQI", pos, size, tag) + name.encode("utf8") + b"\0"
        for pos, size, tag, name in h.entries)
    fixed = b"UnityFS\0" + PACK(">I", h.version) + h.target.encode() + b"\0" + h.build.encode() + b"\0"
    directory = len(fixed) + 20
    if h.version >= 7:
        directory = (directory+15) & ~15
    table_size = 20 + count*10 + len(nodes)
    require(table_size <= 4*M and 0 < count <= 32768, "table")
    payload = directory + table_size
    if h.flags & 512:
        payload = (payload+15) & ~15
    out.seek(payload)
    rows, digest, crc = bytearray(), hashlib.sha256(), 0
    direct = resource_blocks(h, edits)
    raw.seek(0)
    for i in range(count):
        chunk = raw.read(CHUNK)
        require(len(chunk) == min(CHUNK, h.decoded-i*CHUNK), "length")
        digest.update(chunk)
        crc = zlib.crc32(chunk, crc)
        if edits:
            chunk = audio_block(chunk, edits.get(i))
        packed = chunk if i in direct else lz4.block.compress(chunk, store_size=False)
        packed, codec = (packed, 2) if len(packed) < len(chunk) else (chunk, 0)
        out.write(packed)
        rows.extend(PACK(">IIH", len(chunk), len(packed), codec))
    require(not raw.read(1), "length")
    length = out.tell()
    out.seek(0)
    out.write(fixed + PACK(">QIII", length, table_size, table_size, h.flags & ~63))
    out.seek(directory)
    out.write(h.checksum + PACK(">I", count) + rows + nodes)
    return digest.hexdigest(), crc


def verify_layout(f, original):
    h = header(f)
    require(h[:3] == original[:3] and h.flags == original.flags & ~63
            and h.entries == original.entries and h.checksum == original.checksum
            and h.decoded == original.decoded, "changed-layout")
    for i, (size, stored, tag) in enumerate(h.blocks):
        require(size == min(CHUNK, h.decoded-i*CHUNK) and
                ((tag == 2 and stored < size) or (tag == 0 and stored == size)), "output-block")
    return h


def verify_output(f, original, expected, edits=None):
    h = verify_layout(f, original)
    direct = resource_blocks(h, edits)
    digest, crc = hashlib.sha256(), 0
    for i, (size, stored, tag) in enumerate(h.blocks):
        require(i not in direct or tag == 0, "compressed-audio-resource")
        data = f.read(stored)
        if tag == 2:
            data = lz4.block.decompress(data, uncompressed_size=size)
        require(len(data) == size, "truncated")
        # Restore only the exact planned bytes, then prove equality to the
        # digest computed during source inflation, including external streams.
        if edits:
            data = audio_block(data, edits.get(i), reverse=True)
        digest.update(data)
        crc = zlib.crc32(data, crc)
    require((digest.hexdigest(), crc) == expected, "decoded-mismatch")


class Cabinet:
    """Seekable view of one serialized file, including external scene cabinets."""
    def __init__(self, stream, start, length):
        self.stream, self.start, self.length = stream, start, length
        self.seek(0)

    def seek(self, pos, whence=0):
        pos += (0, self.tell(), self.length)[whence]
        require(0 <= pos <= self.length, "cabinet-seek")
        return self.stream.seek(self.start + pos) - self.start

    def tell(self):
        return self.stream.tell() - self.start

    def read(self, size=-1):
        require(0 <= size <= 32*M and size <= self.length-self.tell(), "cabinet-read")
        return self.stream.read(size)


def inspect_cabinet(view, name, build, edits=None, resource=None, stats=None, stream_long=False):
    data = view.read(48)
    version, = struct.unpack_from(">I", data, 8)
    require(data[16] == 0 and version == (17 if build in LEGACY else 22), "serialized-version")
    meta, = struct.unpack_from(">I", data, 0 if version == 17 else 20)
    require(0 < meta <= min(32*M, view.length), "metadata")
    view.seek(0)
    sf = SerializedFile(EndianBinaryReader(view), name=name)
    require(sf.header.file_size == view.length and sf.unity_version == build and
            0 < len(sf.objects) <= 1000000 and sf.header.data_offset <= view.length, "serialized-file")
    require(sf._enable_type_tree and sf.types and all(t.node is not None and
            t.node.m_Type and len(t.old_type_hash) == 16 for t in sf.types), "type-tree")
    end = sf.header.data_offset
    for obj in sorted(sf.objects.values(), key=lambda v: v.byte_start):
        require(end <= obj.byte_start and obj.byte_start + obj.byte_size <= view.length
                and obj.serialized_type.node is not None, "object")
        end = obj.byte_start + obj.byte_size
        if obj.type.value == 115:
            require(obj.byte_size <= M, "script")
            script = obj.read_typetree()
            require(script["m_ClassName"] != "CampaignContentMod" and
                    script["m_Name"] != "CampaignContentMod", "campaign")
        if obj.type.value == 83 and edits is not None:
            stats["audio_clips"] += 1
            require(obj.byte_size <= M, "audio-record")
            try:
                edit = cache_audio_edit(obj, view.stream, resource, name, stream_long)
            except (Reject, KeyError):
                continue
            if edit:
                pos, value, pcm = edit
                block, offset = divmod(view.start + pos, CHUNK)
                edits[block].append((offset, value))
                stats["compressed_in_memory" if value == 1 else "streaming"] += 1
                stats["nominal_pcm16_bytes"] += pcm


def check_assets(raw, h, stats=None, stream_long=False):
    edits = collections.defaultdict(list) if stats is not None else None
    streams = {name: (pos, size) for pos, size, tag, name in h.entries if tag == 0}
    for pos, size, tag, name in h.entries:
        if tag == 4:
            inspect_cabinet(Cabinet(raw, pos, size), name, h.build, edits, streams.get(name+".resource"), stats, stream_long)
            # UnityPy creates reader cycles. Bound them for maps with hundreds of cabinets.
            gc.collect(1)
    if edits:
        stats["audio_packages"] += 1
        if stats["streaming"]:
            stats["streaming_packages"] += 1
    return edits


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check_source(path):
    require(path.is_file() and not linked(path) and path.suffix.lower() in (".rfl", ".rfc"), "source")
    for patch in (path.with_name(path.name + ".patch"), path.with_suffix(".patch")):
        require(not os.path.lexists(patch), "patch")


def stamp(path):
    stat = path.stat()
    return f"{stat.st_size:x}-{621355968000000000 + stat.st_mtime_ns // 100:x}"


def index_entry(path, dest, source, cached):
    # Keep lookups independent of drive letters, staging paths and RFC names.
    with path.open("rb") as f:
        prefix = hashlib.sha256(f.read(16384)).hexdigest()[:32]
        header(f)
        size = f.tell()
        f.seek(0)
        original = hashlib.sha256(f.read(size)).hexdigest()
    with dest.open("rb") as f:
        header(f)
        size = f.tell()
        f.seek(0)
        packed = hashlib.sha256(f.read(size)).hexdigest()
    key = stamp(path) + "-" + prefix
    text = " ".join((source, cached, *stamp(dest).split("-"), original, packed))
    checksum = hashlib.sha256((key + " " + text).encode("ascii")).hexdigest()
    return key, (text + " " + checksum).encode("ascii")


def publish_index(path, dest, source, cached, check_only=False):
    key, data = index_entry(path, dest, source, cached)
    index = dest.parent / (key + ".source")
    if os.path.lexists(index):
        require(not linked(index) and index.is_file(), "cache-link")
        if index.stat().st_size == len(data) and index.read_bytes() == data:
            return True
    if check_only:
        return False
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix=".index-") as work:
        temp = Path(work) / "index"
        temp.write_bytes(data)
        temp.replace(index)
    return True


def process(path, folder, verify=False, audio_tiers=False, stream_long=False, stats=None):
    check_source(path)
    if audio_tiers:
        require(path.suffix.lower() == ".rfc" and folder.name == "v2", "audio-v2-only")
        if stats is None:
            stats = collections.Counter()
    initial = stamp(path)
    with path.open("rb") as stream:
        h = header(stream)
        require(len(h.blocks) == 1 and h.blocks[0][2] == 65 and h.flags & 63 == 3, "not-solid-lzma")
        body = stream.tell()
        stream.seek(0)
        source = hashlib.file_digest(stream, "sha256").hexdigest()
        stream.seek(body)
        dest = folder / (source + ".bundle")
        side = folder / (source + ".sha256")
        for p in (dest, side):
            if os.path.lexists(p):
                require(not linked(p) and p.is_file(), "cache-link")
        reuse = False
        if dest.is_file() and side.is_file() and side.stat().st_size == 64:
            cached_sha = digest(dest)
            if side.read_bytes() == cached_sha.encode("ascii"):
                try:
                    with dest.open("rb") as cached:
                        verify_layout(cached, h)
                    reuse = True
                except (ValueError, struct.error, RuntimeError, lz4.block.LZ4BlockError):
                    pass
        if reuse and not verify:
            check_source(path)
            require(initial == stamp(path), "source-changed")
            # Don't bless a copied v1 payload as a v2 hit. Recheck typed
            # edits if this source stamp has no corresponding v2 receipt.
            if publish_index(path, dest, source, cached_sha, check_only=audio_tiers):
                return "reused"
        with tempfile.TemporaryDirectory(dir=folder, prefix=".build-") as work:
            staged = Path(work) / "entry"
            receipt = Path(work) / "receipt"
            with tempfile.TemporaryFile(dir=work) as raw:
                expected = decode(stream, raw, h)
                edits = check_assets(raw, h, stats if audio_tiers else None, stream_long)
                if reuse:
                    try:
                        with dest.open("rb") as cached:
                            verify_output(cached, h, expected, edits)
                    except (ValueError, RuntimeError, struct.error, lz4.block.LZ4BlockError):
                        pass
                    else:
                        require(digest(path) == source and initial == stamp(path), "source-changed")
                        check_source(path)
                        publish_index(path, dest, source, cached_sha)
                        return "verified"
                with staged.open("xb") as out:
                    proof = write_blocks(raw, out, h, edits) if edits else write_blocks(raw, out, h)
                    require(proof == expected, "scratch-mismatch")
            with staged.open("rb") as cached:
                verify_output(cached, h, proof, edits)
            cached_sha = digest(staged)
            receipt.write_bytes(cached_sha.encode("ascii"))
            require(digest(path) == source and initial == stamp(path), "source-changed")
            check_source(path)
            staged.replace(dest)
            receipt.replace(side)
            publish_index(path, dest, source, cached_sha)
    return "built"


def job(args):
    try:
        stats = collections.Counter()
        return process(*args, stats=stats), stats
    except Skip as exc:
        return "skip-" + str(exc), {}
    except Exception as exc:
        return "error-" + type(exc).__name__, {}
    finally:
        gc.collect()


def same_size_jobs(group):
    # Duplicate source files share a single .bundle timestamp. Publish them
    # serially so parallel replacements cannot stale each other's indexes.
    return [job(args) for args in group]


def run(library, cache_root, workers=2, only=None, verify=False, audio_tiers=False, stream_long=False):
    root = library.resolve(strict=True)
    cache = cache_root.resolve()
    require(root.is_dir() and not cache.is_relative_to(root) and not root.is_relative_to(cache) and
            cache == cache_root.absolute() and not linked(library), "separate-cache-required")
    if audio_tiers:
        require(only in (None, "rfc"), "audio-v2-only")
        only = "rfc"
    # This Unity build fails to open some embedded FSB streams. Keep
    # experimental bundles out of the normal lookup and reuse paths.
    if stream_long:
        require(audio_tiers, "streaming-needs-tiers")
        cache = cache / "streaming"
        require(cache.resolve() == cache, "cache-link")
    folder = cache / ("v2" if audio_tiers else "v1")
    folder.mkdir(parents=True, exist_ok=True)
    require(not linked(folder) and folder.resolve() == folder, "cache-link")
    targets = [p for p in files(root) if not only or p.suffix.lower() == "." + only]
    targets.sort(key=lambda p: -p.stat().st_size)
    stats = collections.Counter()

    def consume(results):
        for n, (result, counts) in enumerate(results, 1):
            stats[result] += 1
            stats.update(counts)
            if n % 25 == 0 or n == len(targets):
                print(n, "/", len(targets), dict(stats), flush=True)

    jobs = ((path, folder, verify, audio_tiers, stream_long) for path in targets)
    if workers == 1:
        consume(map(job, jobs))
    else:
        with concurrent.futures.ProcessPoolExecutor(workers) as pool:
            groups = itertools.groupby(jobs, key=lambda task: task[0].stat().st_size)
            pending = [pool.submit(same_size_jobs, list(group)) for _, group in groups]
            consume(result for task in concurrent.futures.as_completed(pending) for result in task.result())
    return stats


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("cache_root", type=Path)
    parser.add_argument("--workers", type=int, choices=range(1, 5), default=2)
    parser.add_argument("--only", choices=("rfc", "rfl"))
    parser.add_argument("--verify", action="store_true")
    parser.add_argument("--audio-tiers", action="store_true",
                        help="RFCs only, v2 cache. Keep clips under 2s, use compressed memory for longer clips.")
    parser.add_argument("--stream-long", action="store_true",
                        help="Experimental >10s streaming in streaming/v2. Some RFCs fail FMOD playback.")
    args = parser.parse_args()
    if args.stream_long and not args.audio_tiers:
        parser.error("--stream-long requires --audio-tiers")
    stats = run(**vars(args))
    if not stats or any(k.startswith("error-") for k in stats):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
