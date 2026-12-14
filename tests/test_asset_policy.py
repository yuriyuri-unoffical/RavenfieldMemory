"""Private constants are deliberately absent. Use -I -B to run standalone.

Optionally set RFM_POLICY_TEST_RFC to a local RFC with a known eligible
candidate. The integration test writes only in its own temporary directory.
"""
from collections import Counter
import io
import os
from pathlib import Path
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "cache"))
import asset_policy as policy


def clip(length=3, **kwargs):
    fields = dict(m_Length=length, m_LoadType=0, m_PreloadAudioData=True,
                  m_LoadInBackground=False, m_Ambisonic=False, m_IsTrackerFormat=False,
                  m_SubsoundIndex=0, m_Channels=2, m_Frequency=44100, m_BitsPerSample=16,
                  m_CompressionFormat=1)
    fields.update(kwargs)
    return fields


def fsb(length=3):
    sample = (round(length*44100) << 34) | 1 << 5 | 8 << 1
    return struct.pack("<4s6I32xQ4x", b"FSB5", 1, 1, 8, 0, 4, 15, sample)


class AudioPolicy(unittest.TestCase):
    def test_exact_tiers(self):
        for x in (0.001, 1.999):
            self.assertEqual(policy.audio_tier(clip(x), True), {})
        for x in (2, 2.001, 10):
            self.assertEqual(policy.audio_tier(clip(x), True), {"m_LoadType": 1})
        self.assertEqual(policy.audio_tier(clip(10.001)), {"m_LoadType": 1})
        self.assertEqual(policy.audio_tier(clip(10.001), True),
                         {"m_LoadType": 1, "m_PreloadAudioData": False})

    def test_excluded_settings(self):
        for field, bad in dict(m_LoadType=(1, 2), m_PreloadAudioData=(False,),
                               m_Channels=(0, 6), m_CompressionFormat=(0, 2),
                               m_BitsPerSample=(24,), m_Ambisonic=(True,),
                               m_IsTrackerFormat=(True,), m_LoadInBackground=(True,),
                               m_SubsoundIndex=(1,), m_Frequency=(0, 200000),
                               m_Length=(0, -1, float("inf"), float("nan"))).items():
            for value in bad:
                self.assertIsNone(policy.audio_tier(clip(**{field: value}), True))

    def test_payload_header_size_and_import_settings(self):
        self.assertTrue(policy.audio_payload_ok(fsb(), clip()))
        for bad in (fsb()[:-1], fsb()+b"x", b"F5", fsb(2),
                    b"FSB4" + fsb()[4:], fsb()[:24]+bytes(4)+fsb()[28:]):
            self.assertFalse(policy.audio_payload_ok(bad, clip()))
        self.assertFalse(policy.audio_payload_ok(fsb(), clip(m_Channels=1)))
        self.assertFalse(policy.audio_payload_ok(fsb(), clip(m_Frequency=48000)))


class ReferencePolicy(unittest.TestCase):
    preload = policy.Reference(1, 142, ("m_PreloadTable", 0))
    direct = policy.Reference(2, 82, ("m_audioClip",))
    mat = policy.Reference(3, 21, ("m_SavedProperties", "m_TexEnvs", 0, 1, "m_Texture"))
    mesh = policy.Reference(4, 33, ("m_Mesh",))

    def test_allowlist(self):
        for kind, ref in ((28, self.mat), (43, self.mesh), (83, self.direct)):
            valid = [self.preload, ref]
            self.assertTrue(policy.allowed_refs(kind, valid))
            for more in (self.preload, policy.Reference(5, 114, ("direct",)),
                         policy.Reference(6, 142, ("m_Container", 0, 1, "asset"))):
                self.assertFalse(policy.allowed_refs(kind, valid + [more]))
            self.assertFalse(policy.allowed_refs(kind, [ref]))
            self.assertFalse(policy.allowed_refs(kind, [self.preload]))
        self.assertFalse(policy.allowed_refs(83, [self.preload,
                         policy.Reference(42, 82, ("m_audioClip",), True)]))
        for kind in (64, 137):
            self.assertFalse(policy.allowed_refs(43, [self.preload,
                             policy.Reference(1, kind, ("m_Mesh",))]))
        for kind in (48, 74):
            self.assertFalse(policy.allowed_refs(kind, [self.preload, self.direct]))

    def test_pointer_walk_and_ambiguity_veto(self):
        pid = 1 << 52
        ptr = dict(m_FileID=0, m_PathID=pid)
        tree = {"states": [{"m_PathID": 8, "entry": (0, ptr)}]}
        self.assertEqual(list(policy.pointers(tree)), [(("states", 0, "entry", 1), ptr)])
        with self.assertRaises(policy.Reject):
            list(policy.pointers({**ptr, "unknown": 1}))
        raw = struct.pack("<iq", 0, pid)
        self.assertTrue(policy.validate_pointer_count(raw, 0, pid, [self.direct]))
        self.assertFalse(policy.validate_pointer_count(raw*2, 0, pid, [self.direct]))
        self.assertFalse(policy.validate_pointer_count(raw, 0, 1, []))

    def test_script_or_dependency(self):
        text = SimpleNamespace(type=SimpleNamespace(value=49))
        bundle = SimpleNamespace(type=SimpleNamespace(value=142))
        with self.assertRaisesRegex(policy.Reject, "script"):
            policy.graph(SimpleNamespace(objects={1: text, 2: bundle}))

    def test_offset_only_normalization(self):
        cab, data = "CAB-test", b"12341234"
        path = f"archive:/{cab}/{cab}.resource"
        label = struct.pack("<I", len(path))+path.encode()+bytes(-len(path) % 4)

        def make(offset, prefix=b"settings", src=data, field=path):
            t = {"m_Resource": dict(m_Source=field, m_Offset=offset, m_Size=4)}
            raw = prefix + label + struct.pack("<QQ", offset, 4)
            return policy.parts(83, t, raw, cab, {cab+".resource": (0, len(src))}, src)

        self.assertEqual(make(0), make(4))
        self.assertNotEqual(make(0), make(4, prefix=b"Settings"))
        self.assertNotEqual(make(0), make(4, src=b"12341235"))
        for args in (dict(offset=5), dict(offset=0, field="other.resource")):
            with self.assertRaises(policy.Reject):
                make(**args)

    def test_same_size_texture_and_mesh(self):
        t = dict(m_Width=4, m_Height=4, m_MipCount=3, m_IsReadable=False,
                 m_MipsStripped=0, m_StreamingMipmaps=False, m_IsPreProcessed=False,
                 m_PlatformBlob=b"", m_TextureFormat=10, m_TextureDimension=2,
                 m_ImageCount=1, m_CompleteImageSize=24)
        t["image data"] = b""
        self.assertTrue(policy.texture_ok(t, 24))
        for field, mismatch in dict(m_Width=3, m_MipsStripped=1, m_IsReadable=True,
                                    m_StreamingMipmaps=True, m_CompleteImageSize=25).items():
            self.assertFalse(policy.texture_ok({**t, field: mismatch}, 24))
        part = dict(firstByte=0, indexCount=3, firstVertex=0, vertexCount=3,
                    topology=0, baseVertex=0)
        m = dict(m_MeshCompression=0, m_IsReadable=False, m_KeepVertices=False,
                 m_KeepIndices=False, m_IndexFormat=0, m_BindPose=[], m_BoneNameHashes=[],
                 m_BonesAABB=[], m_RootBoneNameHash=0, m_VariableBoneCountWeights=[],
                 m_Shapes={}, m_BakedConvexCollisionMesh=[], m_BakedTriangleCollisionMesh=[],
                 m_SubMeshes=[part], m_VertexData=dict(m_VertexCount=3, m_DataSize=bytes(36)),
                 m_IndexBuffer=struct.pack("<3H", 0, 1, 2))
        self.assertTrue(policy.mesh_ok(m, 0))
        for key, invalid in dict(m_BindPose=[1], m_IsReadable=True,
                                 m_IndexBuffer=struct.pack("<3H", 0, 1, 3),
                                 m_SubMeshes=[{**part, "topology": 1}]).items():
            self.assertFalse(policy.mesh_ok({**m, key: invalid}, 0))

    def synthetic_plan(self, second_prefix=b"name", second_type=1, **options):
        # Real FSB header geometry and private pointer slots, no game assets.
        pids = (2**48 + 17, 2**48 + 19)
        raw = b"".join(struct.pack("<iq", 0, pid) * 2 for pid in pids)
        refs = {pid: [self.preload, self.direct] for pid in pids}
        path = "archive:/a/a.resource"
        label = struct.pack("<I", len(path)) + path.encode() + bytes(-len(path) % 4)
        encoded = fsb(3)

        def obj(prefix, pos, type_id):
            t = clip(m_Resource=dict(m_Source=path, m_Offset=pos, m_Size=len(encoded)))
            return SimpleNamespace(type=SimpleNamespace(value=83), type_id=type_id,
                                   get_raw_data=lambda: prefix+label+struct.pack("<QQ", pos, len(encoded)),
                                   read_typetree=lambda **kwargs: t)

        sf = SimpleNamespace(header=SimpleNamespace(data_offset=0),
                             objects={pids[0]: obj(b"name", 0, 1),
                                      pids[1]: obj(second_prefix, len(encoded), second_type)})
        with patch.object(policy, "graph", return_value=refs):
            return policy.plan(sf, raw, "a", {"a.resource": (0, 2*len(encoded))},
                               encoded*2, defer_long=False, stats=Counter(), **options)[1:]

    def test_sharing_is_optional_and_requires_same_type(self):
        self.assertEqual(tuple(map(len, self.synthetic_plan(share=False, audio=True))), (0, 2))
        self.assertEqual(tuple(map(len, self.synthetic_plan(share=True, audio=False))), (1, 0))
        self.assertEqual(tuple(map(len, self.synthetic_plan(share=True, audio=True))), (1, 1))
        self.assertEqual(self.synthetic_plan(share=True, audio=False, second_type=2), ({}, {}))
        self.assertEqual(self.synthetic_plan(share=True, audio=False, second_prefix=b"NAME"), ({}, {}))

    def test_digest_is_not_proof(self):
        with patch.object(policy, "digest", return_value=b"forced collision"):
            with self.assertRaisesRegex(policy.Reject, "digest_collision"):
                self.synthetic_plan(share=True, audio=False, second_prefix=b"NAME")


class Publication(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.src = root / "input" / "source.rfc"
        self.src.parent.mkdir()
        self.src.write_bytes(b"opaque")
        self.dst = root / "derived.bundle"
        self.sha = policy.check_source(self.src)

    def publish(self, verify, sha=None):
        def write(raw, out, h):
            out.write(b"validated")
            return "digest", 567

        helper = SimpleNamespace(write_blocks=write, verify_output=verify)
        policy.publish(None, None, self.src, self.dst, sha or self.sha, helper)

    def test_stale_hash_and_failed_verification(self):
        with self.assertRaisesRegex(policy.Reject, "source_changed"):
            self.publish(lambda *args: None, "different")
        with self.assertRaises(OSError):
            self.publish(lambda *args: (_ for _ in ()).throw(OSError("injected")))
        self.assertEqual(list(self.dst.parent.iterdir()), [self.src.parent])
        self.assertEqual(self.src.read_bytes(), b"opaque")

    def test_output_is_exclusive(self):
        self.publish(lambda *args: None)
        with self.assertRaisesRegex(policy.Reject, "unsafe_destination"):
            self.publish(lambda *args: None)
        for p in (self.src, self.src.with_suffix(".bundle"), self.dst.with_suffix(".rfc")):
            with self.assertRaises(policy.Reject):
                policy.check_output(self.src, p)
        self.assertEqual(self.src.read_bytes(), b"opaque")
        self.assertEqual(self.dst.read_bytes(), b"validated")

    def test_opt_in_and_rejections(self):
        self.assertEqual(policy.rewrite_bundle(self.src)["reason"], "no_policy")
        self.assertEqual(policy.rewrite_bundle(self.src, share=True, defer_long=True)["reason"],
                         "defer_requires_audio")
        with patch.object(policy, "codec", side_effect=ValueError("malformed")):
            self.assertFalse(policy.rewrite_bundle(self.src, self.dst, share=True)["published"])
        self.src.with_suffix(".PATCH").write_bytes(b"")
        self.assertEqual(policy.rewrite_bundle(self.src, self.dst, audio=True)["reason"], "patch_or_plugin")
        self.assertFalse(self.dst.exists())

    @unittest.skipUnless(os.environ.get("RFM_POLICY_TEST_RFC"), "optional local candidate")
    def test_real_bundle(self):
        source = Path(os.environ["RFM_POLICY_TEST_RFC"])
        sha = policy.check_source(source)
        result = policy.rewrite_bundle(source, self.dst, share=True, audio=True, defer_long=True)
        self.assertTrue(result["published"], result)
        self.assertEqual(policy.check_source(source), sha)

        def unpack(path):
            helper = policy.codec()
            raw = io.BytesIO()
            with path.open("rb") as stream:
                h = helper.header(stream)
                helper.decode(stream, raw, h)
            cab, nodes = policy.layout(h)
            size = nodes[cab][1]
            sf = policy.cabinet(raw.getvalue()[:size], cab, h.build)
            return h.entries, sf, raw.getvalue()[size:]

        before, old, streams = unpack(source)
        after, new, checked_streams = unpack(self.dst)
        self.assertEqual(before, after)
        self.assertEqual(streams, checked_streams)
        self.assertEqual(old.objects.keys(), new.objects.keys())
        touched = Counter()
        for pid, obj in old.objects.items():
            other = new.objects[pid]
            kind = obj.type.value
            self.assertEqual((obj.byte_size, obj.byte_start, obj.type_id),
                             (other.byte_size, other.byte_start, other.type_id))
            if obj.get_raw_data() == other.get_raw_data():
                continue
            touched[kind] += 1
            a, b = obj.read_typetree(), other.read_typetree()
            if kind == 83:
                self.assertEqual(b, {**a, **policy.audio_tier(a, True)})
            else:
                self.assertIn(kind, (142, 21, 33, 82))
                for path, ptr in policy.pointers(a):
                    current = policy.target(b, path)
                    if current != ptr:
                        self.assertEqual(current["m_FileID"], 0)
                        self.assertIn(current["m_PathID"], new.objects)
                        current["m_PathID"] = ptr["m_PathID"]
                self.assertEqual(a, b)
        self.assertTrue(touched)


if __name__ == "__main__":
    unittest.main()
