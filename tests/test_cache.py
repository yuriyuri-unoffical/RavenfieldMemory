"""Synthetic UnityFS and serialized assets. Run with Python 3.11+ -I -B."""
import hashlib
import io
import lzma
import os
from pathlib import Path
import random
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch
import zlib

import lz4.block

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "cache"))
import build_cache as cache

P = struct.pack


def pad(data, size=4):
    return data + bytes(-len(data) % size)


def script(build, name, tree=True):
    """One MonoScript with real class/name fields in a small type tree."""
    modern = build.startswith("2020.")
    version, start = (22, 48) if modern else (17, 20)
    body = b"".join(pad(P("<I", len(s)) + s) for s in (b"script", name))
    meta = build.encode() + b"\0" + P("<i?i", 19, tree, 1)
    meta += P("<i?h", 115, False, -1) + bytes(range(16))
    if tree:
        names = b"MonoScript\0Base\0string\0m_Name\0m_ClassName\0"
        nodes = [(0, 0, 11), (1, 16, 23), (1, 16, 30)]
        meta += P("<ii", len(nodes), len(names))
        for index, (level, kind, label) in enumerate(nodes):
            meta += P("<hBBIIiii", 1, level, 0, kind, label, -1, index, 0) + bytes(8 if modern else 0)
        meta += names + bytes(4 if modern else 0)
    meta = pad(meta + P("<i", 1))
    meta += P("<qqIi" if modern else "<qIIi", 1, 0, len(body), 0)
    meta += bytes(13 if modern else 9)
    offset = (start + len(meta) + 15) & ~15
    length = offset + len(body)
    if modern:
        head = P(">IIIIIIqqq", 0, 0, version, 0, 0, len(meta), length, offset, 0)
    else:
        head = P(">IIIII", len(meta), length, version, offset, 0)
    return pad(head + meta, 16) + body


def audio_cabinet(build, durations):
    """Real little-endian AudioClip type tree with a streamed FSB5 resource."""
    fields = [
        (0, "AudioClip", "Base"), (1, "string", "m_Name"), (1, "int", "m_LoadType"),
        (1, "int", "m_Channels"), (1, "int", "m_Frequency"), (1, "int", "m_BitsPerSample"),
        (1, "float", "m_Length"), (1, "bool", "m_IsTrackerFormat"), (1, "bool", "m_Ambisonic"),
        (1, "int", "m_SubsoundIndex"), (1, "bool", "m_PreloadAudioData"), (1, "bool", "m_LoadInBackground"),
        (1, "StreamedResource", "m_Resource"), (2, "string", "m_Source"), (2, "UInt64", "m_Offset"),
        (2, "UInt64", "m_Size"), (1, "int", "m_CompressionFormat")]
    labels, nodes = b"", b""
    for i, (level, typ, name) in enumerate(fields):
        a, b = len(labels), len(labels) + len(typ) + 1
        labels += (typ + "\0" + name + "\0").encode()
        flags = 0x4000 if name in ("m_Ambisonic", "m_LoadInBackground") else 0
        nodes += P("<hBBIIiii8x", 1, level, 0, a, b, -1, i, flags)
    meta = build.encode() + b"\0" + P("<i?ii?h", 5, True, 1, 83, False, -1) + bytes(range(16))
    meta += P("<ii", len(fields), len(labels)) + nodes + labels + P("<ii", 0, len(durations))
    body, audio = b"", b""
    path = b"archive:/CAB-a/CAB-a.resource"
    for pid, seconds in enumerate(durations, 1):
        sample = (round(seconds*44100) << 34) | 1 << 5 | 8 << 1
        payload = P("<4s6I32xQ4x", b"FSB5", 1, 1, 8, 0, 4, 15, sample)
        clip = P("<I4siiiif??2xi??2x", 4, b"clip", 0, 2, 44100, 16, seconds, False, False, 0, True, False)
        clip += pad(P("<I", len(path)) + path) + P("<QQi", len(audio), len(payload), 1)
        meta = pad(meta) + P("<qqIi", pid, len(body), len(clip), 0)
        body += clip
        audio += payload
    meta += bytes(13)
    start = (48 + len(meta) + 15) & ~15
    head = P(">IIIIIIqqq", 0, 0, 22, 0, 0, len(meta), start+len(body), start, 0)
    return pad(head + meta, 16) + body, audio


def fixture(version=8, name=b"Example", tree=True, build=None, second=False, audio=None):
    build = build or ("5.6.7f1" if version == 6 else "2020.3.49f1")
    one, clips = audio_cabinet(build, audio) if audio else (script(build, name, tree), b"")
    nodes = [(0, len(one), 4, b"CAB-a")]
    raw = one
    if clips:
        nodes.append((len(raw), len(clips), 0, b"CAB-a.resource"))
        raw += clips
    if second:
        two = script(build, b"CampaignContentMod")
        nodes.append((len(raw), len(two), 4, b"CAB-b"))
        raw += two
    data = bytes(cache.CHUNK*2) + random.Random(10).randbytes(cache.CHUNK*2 + 31)
    nodes.append((len(raw), len(data), 0, b"CAB-a.resS"))
    raw += data
    props = dict(id=lzma.FILTER_LZMA1, dict_size=1 << 20, lc=3, lp=0, pb=2)
    packed = P("<BI", 93, 1 << 20) + lzma.compress(raw, format=lzma.FORMAT_RAW, filters=[props])
    table = bytes(range(16)) + P(">IIIHI", 1, len(raw), len(packed), 65, len(nodes))
    table += b"".join(P(">QQI", pos, size, tag) + key + b"\0" for pos, size, tag, key in nodes)
    encoded = lz4.block.compress(table, store_size=False)
    first = b"UnityFS\0" + P(">I", version) + b"5.x.x\0" + build.encode() + b"\0"
    flags = 0x243 if version == 8 else 0x43
    head = first + P(">QIII", 0, len(encoded), len(table), flags)
    prefix = (pad(head, 16) if version >= 7 else head) + encoded
    if flags & 512:
        prefix = pad(prefix, 16)
    blob = bytearray(prefix + packed)
    struct.pack_into(">Q", blob, len(first), len(blob))
    return bytes(blob), raw


class CacheTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.library = self.root / "library"
        self.folder = self.root / "cache" / "v1"
        self.library.mkdir()
        self.folder.mkdir(parents=True)

    def put(self, suffix=".rfc", **options):
        self.src = self.library / ("example" + suffix)
        blob, raw = fixture(**options)
        self.src.write_bytes(blob)
        key = hashlib.sha256(blob).hexdigest()
        self.dest = self.folder / (key + ".bundle")
        self.receipt = self.folder / (key + ".sha256")
        return blob, raw

    def test_lossless_incremental(self):
        for ver in (6, 7, 8):
            blob, raw = self.put(suffix=".rfl" if ver == 7 else ".rfc", version=ver)
            self.assertEqual("built", cache.process(self.src, self.folder))
            expected = hashlib.sha256(raw).hexdigest(), zlib.crc32(raw)
            source = cache.header(io.BytesIO(blob))
            with self.dest.open("rb") as f:
                actual = cache.header(f)
                self.assertEqual(actual.checksum, bytes(range(16)))
                self.assertEqual({tag for _, _, tag in actual.blocks}, {0, 2})
                decoded = io.BytesIO()
                cache.decode(f, decoded, actual)
                self.assertEqual(raw, decoded.getvalue())
                cache.verify_output(f, source, expected)
                with self.assertRaisesRegex(cache.Skip, "decoded-mismatch"):
                    cache.verify_output(f, source, (expected[0], expected[1] ^ 1))
            self.assertEqual(self.receipt.read_bytes(), cache.digest(self.dest).encode("ascii"))
            stamp = self.dest.stat().st_mtime_ns
            with patch.object(cache, "decode", side_effect=AssertionError("re-inflated a hit")):
                self.assertEqual("reused", cache.process(self.src, self.folder))
            self.assertEqual("verified", cache.process(self.src, self.folder, True))
            self.assertEqual(self.dest.stat().st_mtime_ns, stamp)
            self.assertEqual(self.src.read_bytes(), blob)

    def test_skip_unknown_campaign_or_stripped_types(self):
        for args, reason in ((dict(build="2022.3.5f1"), "version"), (dict(tree=False), "type-tree"),
                             (dict(name=b"CampaignContentMod"), "campaign"), (dict(second=True), "campaign")):
            blob, _ = self.put(**args)
            with self.assertRaisesRegex(cache.Skip, reason):
                cache.process(self.src, self.folder)
            self.assertFalse(list(self.folder.iterdir()))
            self.assertEqual(self.src.read_bytes(), blob)

    def test_patch_rejected_even_on_hit(self):
        self.put()
        cache.process(self.src, self.folder)
        for suffix in (".patch", ".rfc.patch"):
            path = self.src.with_suffix(suffix)
            path.touch()
            with self.assertRaisesRegex(cache.Skip, "patch"):
                cache.process(self.src, self.folder)
            path.unlink()

    def test_corrupt_receipt_or_payload(self):
        self.put()
        cache.process(self.src, self.folder)
        good = self.dest.read_bytes()
        self.receipt.write_bytes(b"000")
        self.assertEqual("built", cache.process(self.src, self.folder))
        self.dest.write_bytes(good[:-1])
        self.assertEqual("built", cache.process(self.src, self.folder))
        self.assertEqual(self.dest.read_bytes(), good)
        # Even a self-consistent replacement with a fresh receipt must fail
        # the explicit comparison against the source's decoded payload.
        with self.dest.open("rb") as f:
            layout = cache.header(f)
            start = f.tell()
        pos = start
        for _, stored, tag in layout.blocks:
            if tag == 0:
                break
            pos += stored
        damaged = bytearray(good)
        damaged[pos] ^= 1
        self.dest.write_bytes(damaged)
        self.receipt.write_bytes(cache.digest(self.dest).encode("ascii"))
        self.assertEqual("built", cache.process(self.src, self.folder, True))
        self.assertEqual(self.dest.read_bytes(), good)

    def test_bad_scratch_output_is_never_published(self):
        self.put()
        original = cache.write_blocks

        def mutate(raw, out, header):
            raw.seek(-1, 2)
            value = raw.read(1)[0]
            raw.seek(-1, 2)
            raw.write(bytes([value ^ 1]))
            return original(raw, out, header)

        with patch.object(cache, "write_blocks", side_effect=mutate):
            with self.assertRaisesRegex(cache.Skip, "scratch-mismatch"):
                cache.process(self.src, self.folder)
        self.assertFalse(list(self.folder.iterdir()))

    def test_interruption_and_source_change(self):
        blob, _ = self.put()
        with patch.object(cache, "verify_output", side_effect=OSError()):
            with self.assertRaises(OSError):
                cache.process(self.src, self.folder)
        self.assertEqual(self.src.read_bytes(), blob)
        with patch.object(cache, "digest", side_effect=["a"*64, "b"*64, "c"*64]):
            with self.assertRaisesRegex(cache.Skip, "source-changed"):
                cache.process(self.src, self.folder)
        self.assertFalse(list(self.folder.iterdir()))
        with self.assertRaisesRegex(cache.Skip, "separate-cache-required"):
            cache.run(self.library, self.library / "bad")
        with self.assertRaisesRegex(cache.Skip, "separate-cache-required"):
            cache.run(self.library, self.library.parent)

    def test_bad_header(self):
        blob, _ = self.put()
        for data in (blob[:-1], b"BadSign\0" + blob[8:], blob + b"\0"):
            with self.assertRaises(cache.Skip):
                cache.header(io.BytesIO(data))

    def test_audio_tiers_and_exact_decoded_edits(self):
        blob, raw = self.put(audio=(1.999, 2., 10., 10.001))
        cache.process(self.src, self.folder)
        old = {p: p.read_bytes() for p in self.folder.iterdir()}
        normal = cache.run(self.library, self.folder.parent, workers=1, audio_tiers=True)
        self.assertEqual((normal["compressed_in_memory"], normal["streaming"]), (3, 0))
        normal_dest = self.folder.with_name("v2") / self.dest.name
        safe = normal_dest.read_bytes()
        stats = cache.run(self.library, self.folder.parent, workers=1, audio_tiers=True, stream_long=True)
        self.assertEqual((stats["compressed_in_memory"], stats["streaming"]), (2, 1))
        self.assertEqual(old, {p: p.read_bytes() for p in self.folder.iterdir()})
        self.assertEqual(normal_dest.read_bytes(), safe)
        v2 = self.folder.parent / "streaming" / "v2"
        dest = v2 / self.dest.name
        self.assertEqual(self.src.read_bytes(), blob)
        expected = bytearray(raw)
        with dest.open("rb") as f:
            h = cache.verify_layout(f, cache.header(io.BytesIO(blob)))
            self.assertEqual(h.blocks[0][2], 0)
            self.assertEqual(h.blocks[1][2], 2)
            decoded = io.BytesIO()
            cache.decode(f, decoded, h)
        sf = cache.SerializedFile(cache.EndianBinaryReader(raw[:h.entries[0][1]]), name="CAB-a")
        for obj, target in zip(sf.objects.values(), (0, 1, 1, 2)):
            expected[obj.byte_start + 8] = target
        self.assertEqual(decoded.getvalue(), expected)
        self.assertEqual(cache.process(self.src, v2, True, True, True), "verified")
        self.assertEqual(cache.process(self.src, normal_dest.parent, True, True), "verified")
        # A v1 copy has a matching layout and checksum but misses the planned changes.
        dest.write_bytes(self.dest.read_bytes())
        (v2 / self.receipt.name).write_bytes(self.receipt.read_bytes())
        self.assertEqual(cache.process(self.src, v2, audio_tiers=True, stream_long=True), "built")
        with self.assertRaisesRegex(cache.Skip, "audio-v2-only"):
            cache.process(self.src, self.folder, audio_tiers=True)

    def test_streamed_resource_contiguous_across_shared_boundary_blocks(self):
        block = cache.CHUNK
        raw = bytes(6 * block)
        entries = ((0, block + 11, 4, "CAB-a"), (block + 11, 3*block - 10, 0, "CAB-a.resource"),
                   (4*block + 1, 2*block - 1, 0, "CAB-a.resS"))
        source = cache.Header(8, "5.x.x", "2020.3.49f1", 0x243, bytes(16),
                              ((len(raw), len(raw), 65),), entries)
        out = io.BytesIO()
        edits = {0: [(12, 2)]}
        expected = cache.write_blocks(io.BytesIO(raw), out, source, edits)
        cache.verify_output(out, source, expected, edits)
        layout = cache.header(out)
        self.assertEqual([tag for _, _, tag in layout.blocks], [2, 0, 0, 0, 0, 2])
        out.seek(layout.blocks[0][1] + 11, 1)
        self.assertEqual(out.read(entries[1][1]), bytes(entries[1][1]))
        # Same decoded audio, but an old v2 stored as LZ4 must be rebuilt.
        old = io.BytesIO()
        cache.write_blocks(io.BytesIO(raw[:12] + b"\x02" + raw[13:]), old, source)
        with self.assertRaisesRegex(cache.Skip, "compressed-audio-resource"):
            cache.verify_output(old, source, expected, edits)
        self.assertFalse(cache.resource_blocks(source, {0: [(12, 1)]}))

    def test_parallel_duplicates_share_one_payload(self):
        blob, _ = self.put(audio=(4., 17.))
        twin = self.library / "copy.rfc"
        twin.write_bytes(blob)
        ns = self.src.stat().st_mtime_ns - 1000000000
        os.utime(twin, ns=(ns, ns))
        stats = cache.run(self.library, self.folder.parent, workers=2, audio_tiers=True)
        self.assertEqual((stats["built"], stats["verified"]), (1, 1))
        v2 = self.folder.with_name("v2")
        dest, = v2.glob("*.bundle")
        for path in (self.src, twin):
            key, record = cache.index_entry(path, dest, cache.digest(path), cache.digest(dest))
            self.assertEqual((v2 / (key + ".source")).read_bytes(), record)
            self.assertEqual(cache.process(path, v2, audio_tiers=True), "reused")

    def test_path_independent_source_index(self):
        blob, _ = self.put()
        cache.process(self.src, self.folder)
        index, = self.folder.glob("*.source")
        src, cached, size, ticks, a, b, checksum = index.read_text("ascii").split(" ")
        self.assertEqual(src, hashlib.sha256(blob).hexdigest())
        self.assertEqual(cached, cache.digest(self.dest))
        self.assertEqual(int(size, 16), self.dest.stat().st_size)
        self.assertEqual(int(ticks, 16), self.dest.stat().st_mtime_ns//100 + 621355968000000000)
        self.assertEqual(index.stem, cache.stamp(self.src) + "-" + hashlib.sha256(blob[:16384]).hexdigest()[:32])
        for path, want in ((self.src, a), (self.dest, b)):
            with path.open("rb") as stream:
                cache.header(stream)
                self.assertEqual(hashlib.sha256(path.read_bytes()[:stream.tell()]).hexdigest(), want)
        signed = index.stem.encode() + b" " + index.read_bytes().rsplit(b" ", 1)[0]
        self.assertEqual(hashlib.sha256(signed).hexdigest(), checksum)
        moved = self.src.rename(self.library / "moved.rfc")
        self.assertEqual(cache.index_entry(moved, self.dest, src, cached), (index.stem, index.read_bytes()))
        ns = moved.stat().st_mtime_ns + 1000000000
        os.utime(moved, ns=(ns, ns))
        self.assertNotEqual(cache.index_entry(moved, self.dest, src, cached)[0], index.stem)


if __name__ == "__main__":
    unittest.main()
