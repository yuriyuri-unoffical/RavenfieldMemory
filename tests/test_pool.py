"""Run with Python -I -B. No installed game or asset reader is required."""
from contextlib import redirect_stderr, redirect_stdout
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "cache"))
import plan_pool as pool

A, B, C, KEY = [c*64 for c in "abcf"]


def asset(kind, n=50, extra=0, readable=None, key=KEY, pcm=0):
    return [kind, n, extra, readable, key, pcm]


def packet(source, *rows, suffix=".rfc"):
    return dict(version=1, suffix=suffix, source=source, rows=list(rows))


class PoolTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        root = Path(work.name)
        self.scan = root / "census.jsonl"
        self.manifest = root / "selection.sha256"
        self.times = root / "duration.jsonl"
        self.private = root / "groups.jsonl"

    def write(self, *packets):
        self.scan.write_text("".join(json.dumps(r) + "\n" for r in packets), encoding="utf-8-sig")

    def test_distinct_sources_choose_whole_rows_and_keep_largest(self):
        a = packet(A, asset("Shader", 90, 20), asset("Shader", 1, 150))
        b = packet(B, asset("Shader", 20, 10))
        c = packet(C, asset("Shader", 100, 30))
        self.write(a, a)
        info = pool.plan(self.scan)["rfc"]
        self.assertEqual(info["repeatedScannedFiles"], 1)
        self.assertEqual(info["types"]["Shader"]["review"]["groups"], 0)
        self.write(c, a, b, a)
        first = pool.plan(self.scan)
        self.write(a, a, b, c)
        self.assertEqual(first, pool.plan(self.scan))
        shader = first["rfc"]["types"]["Shader"]
        self.assertEqual(shader["localRepeats"], 1)
        self.assertEqual(shader["review"]["sourceMemberships"], 3)
        count = shader["review"]["beyondOne"]
        self.assertEqual((count["objects"], count["serializedBytes"], count["externalBytes"]), (2, 110, 30))
        self.assertEqual(count["bytes"], 140)

    def test_readability_unknown_repeated_and_missing(self):
        for kind in ("Texture2D", "Mesh"):
            safe = asset(kind, readable=False)
            self.write(packet(A, safe, asset(kind, readable=True)), packet(B, safe),
                       packet(C, asset(kind), asset(kind, key=None)))
            stats = pool.plan(self.scan)["rfc"]["types"][kind]
            self.assertEqual(stats["missingKey"], 1)
            self.assertEqual(stats["readableExcluded"], 1)
            self.assertEqual(stats["unknownReadabilityExcluded"], 2)
            self.assertEqual(stats["crossSource"]["groups"], 1)
            self.assertEqual(stats["review"]["groups"], 0)
            self.write(packet(A, safe), packet(B, safe), packet(C, asset(kind)))
            stats = pool.plan(self.scan)["rfc"]["types"][kind]
            self.assertEqual(stats["review"]["sourceMemberships"], 2)

    def test_duration_boundaries_missing_pcm_and_mixed_group(self):
        keys = [str(i)*64 for i in range(6)]
        clips = [asset("AudioClip", n=16, extra=32, key=k, pcm=901) for k in keys]
        clips[-1].pop()
        self.write(packet(A, *clips), packet(B, *clips))
        info = pool.plan(self.scan)["rfc"]["types"]["AudioClip"]
        self.assertEqual(info["reviewByDuration"]["unknown"]["groups"], 6)
        amount = info["review"]["beyondOne"]
        self.assertEqual(amount["bytes"], 6*48)
        self.assertEqual(amount["nominalPcm16Bytes"], 5*901)
        self.assertEqual(amount["unknownPcm16Objects"], 1)
        entries = [dict(source=s, key=k, seconds=t)
                   for s in (A, B) for k, t in zip(keys, (1.999, 2, 10, 10.001, 0, None))]
        self.times.write_text("".join(json.dumps(e)+"\n" for e in entries), encoding="utf-8")
        group = pool.plan(self.scan, audio_times=self.times)["rfc"]["types"]["AudioClip"]
        self.assertEqual([group["reviewByDuration"][b]["groups"] for b in pool.BANDS], [1, 2, 1, 2])
        entries[0]["seconds"] = 55
        self.times.write_text("".join(json.dumps(e)+"\n" for e in entries), encoding="utf-8")
        group = pool.plan(self.scan, audio_times=self.times)["rfc"]["types"]["AudioClip"]
        self.assertEqual(group["reviewByDuration"]["unknown"]["groups"], 3)

    def test_manifest_multiplicity_extension_and_error_accounting(self):
        a, b = packet(A, asset("AnimationClip")), packet(B, asset("AnimationClip"))
        rfl = packet(C, asset("AnimationClip"), suffix=".rfl")
        self.write(a, b, rfl, dict(version=1, suffix=".rfl", error="private"))
        result = pool.plan(self.scan)
        self.assertEqual(result["rfl"]["failedFiles"], 1)
        self.assertEqual(result["rfl"]["types"]["AnimationClip"]["crossSource"]["groups"], 0)
        self.manifest.write_text(A.upper()+"  user/one.RFC\n"+A+" *alias.rfc\n", encoding="utf-8-sig")
        with self.assertRaisesRegex(ValueError, "multiplicity"):
            pool.plan(self.scan, self.manifest)
        self.write(a, a, b, rfl)
        result = pool.plan(self.scan, self.manifest, expected_files=2)
        self.assertEqual(result["rfc"]["distinctScannedSources"], 1)
        self.assertEqual(result["rfc"]["types"]["AnimationClip"]["review"]["groups"], 0)
        with self.assertRaisesRegex(ValueError, "count"):
            pool.plan(self.scan, self.manifest, expected_files=3)
        self.manifest.write_text(A+"  alias.rfl\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "multiplicity"):
            pool.plan(self.scan, self.manifest)

    def test_anonymous_by_default_and_exclusive_private_output(self):
        self.write(packet(A, asset("AnimationClip")), packet(B, asset("AnimationClip")))
        out = io.StringIO()
        with redirect_stdout(out):
            self.assertEqual(pool.main([str(self.scan)]), 0)
        for private in (A, B, KEY, str(self.scan)):
            self.assertNotIn(private, out.getvalue())
        self.assertFalse(self.private.exists())
        pool.plan(self.scan, private=self.private)
        row = json.loads(self.private.read_text(encoding="utf8"))
        self.assertEqual(row["key"], KEY)
        self.assertEqual([r["source"] for r in row["sources"]], [A, B])
        with self.assertRaises(FileExistsError):
            pool.plan(self.scan, private=self.private)

    def test_conflicting_sources_invalid_rows_and_private_error(self):
        self.write(packet(A, asset("Shader")), packet(A, asset("Shader", n=40)))
        with self.assertRaises(ValueError):
            pool.plan(self.scan)
        for entry in (asset("Mesh", readable=1), asset("AudioClip", pcm=-2),
                      asset("Shader", key="private"), asset("AnimationClip", n=-1)):
            self.write(packet(A, entry))
            stderr = io.StringIO()
            with redirect_stderr(stderr):
                self.assertNotEqual(pool.main([str(self.scan)]), 0)
            self.assertNotIn("private", stderr.getvalue())
            self.assertNotIn(str(self.scan), stderr.getvalue())


if __name__ == "__main__":
    unittest.main()
