"""Standard-library tests. Set RFM_CATALOG_TEST_RFC for a real local input."""
from pathlib import Path
import hashlib
import json
import os
import sys
import tempfile
from types import SimpleNamespace as NS
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "catalog"))
import scan_entries as scan


def pointer(pid, fid=0):
    return {"m_FileID": fid, "m_PathID": pid}


def obj(kind, data=None):
    def read(check_read):
        if not check_read or data is None:
            raise AssertionError("Payload read or unvalidated type tree")
        return data
    return NS(type=NS(value=kind), read_typetree=read)


def go(*children):
    return obj(1, {"m_Component": [{"component": pointer(c)} for c in children],
                   "m_Name": "must not be used as vehicle name"})


def script(cls, assembly="Assembly-CSharp.dll", namespace=""):
    return obj(115, dict(m_ClassName=cls, m_AssemblyName=assembly, m_Namespace=namespace))


def behaviour(owner, cls, **kwargs):
    return obj(114, dict(m_GameObject=pointer(owner), m_Script=pointer(cls), m_Enabled=1, **kwargs))


def sample():
    large = -9007199254741317
    config = {"ranges": [dict(id="range", displayName="", orderPriority=0,
                              value=dict(min=0, max=1, value=0.25, wholeNumbers=0))],
              "dropdowns": [dict(id="selection", displayName="", orderPriority=1,
                                 value=dict(index=0, labels=["A", "B"]))]}
    objects = {
        1: obj(142, {"m_IsStreamedSceneAssetBundle": False, "m_Dependencies": [],
                     "m_Container": [("opaque", {"asset": pointer(2)})]}),
        2: go(3, 4, 5, 6),
        3: behaviour(2, 13, weaponEntries=[
            dict(name="same", tags=["test"], slot=0, hidden=0, prefab=pointer(7)),
            dict(name="same", tags=[], slot=1, prefab=pointer(0))]),
        4: behaviour(2, 14, variants=[dict(name="V", jeep=pointer(0), quad=pointer(8)),
                                       dict(name="W", jeep=pointer(8))]),
        5: behaviour(2, 15, skins=[dict(name="skin", characterSkin={
            "mesh": pointer(17), "materials": [pointer(18)]})]),
        6: behaviour(2, 16, mutators=[dict(name="mut", description="private text",
                                         menuImage=pointer(19), mutatorPrefab=pointer(7),
                                         configuration=config)]),
        7: go(9), 8: go(10, 11),
        9: behaviour(7, 20, uiSprite=pointer(large)),
        10: behaviour(8, 21, name="serialized component"),
        11: behaviour(8, 22, name="provider"),
        13: script("WeaponContentMod"), 14: script("VehicleContentMod"),
        15: script("ActorSkinContentMod"), 16: script("MutatorContentMod"),
        17: obj(43), 18: obj(21), 19: obj(28), 20: script("Component"),
        21: script("Boat"), 22: script("VehicleContentMod"), large: obj(213),
        23: obj(49), 24: script("ScriptedBehaviour", namespace="Lua"),
    }
    return NS(objects=objects, externals=[], unity_version="2020.3.49f1")


class Observations(unittest.TestCase):
    def test_ordinals_without_invented_values(self):
        catalog = scan.Catalog(sample(), "a"*64)
        entries = catalog.extract()
        self.assertEqual([e["kind"] for e in entries],
                         ["entry", "entry", "vehicle", "vehicle", "skin", "mutator"])
        self.assertTrue(all(not x["canSkipOriginal"] and x["sourceSha256"] == "a"*64 for x in entries))
        a, b, x, y, skin, mut = entries
        self.assertEqual((a["sourceIndex"], b["sourceIndex"]), (0, 1))
        self.assertEqual(a["scalars"]["hidden"], 0)
        self.assertIn("hidden", b["missing"])
        self.assertNotIn("hidden", b["scalars"])
        self.assertEqual(b["references"]["prefab"]["status"], "null")
        self.assertEqual(a["references"]["prefabComponent.9.uiSprite"]["m_PathID"], "-9007199254741317")
        self.assertIn("uiSprite", a["missing"])
        self.assertEqual(x["scalars"]["name"], "serialized component")
        self.assertEqual((x["sourceSlot"], x["variantIndex"], x["sourceIndex"]), ("quad", 0, 1))
        self.assertEqual((y["variantIndex"], y["sourceIndex"]), (1, 0))
        self.assertNotIn("vehicleType", x["scalars"])
        self.assertIn("thumbnail", skin["missing"])
        self.assertEqual(skin["references"]["characterSkin.mesh"]["classID"], 43)
        self.assertEqual(mut["configuration"]["ranges"][0]["value"]["value"], 0.25)
        self.assertEqual(mut["references"]["menuImage"]["classID"], 28)
        self.assertIn("uniqueMutatorID", mut["missing"])
        self.assertTrue({"script", "text_asset", "runtime_registration_rejected"} <= catalog.flags)

    def test_legacy_vehicle_and_no_name_fallback(self):
        sf = sample()
        sf.objects[4] = behaviour(2, 14, jeep=pointer(8))
        sf.objects[10] = behaviour(8, 21)
        row = scan.Catalog(sf, "hash").extract()[2]
        self.assertEqual(row["sourceSlot"], "jeep")
        self.assertNotIn("variantIndex", row)
        self.assertIn("name", row["missing"])
        self.assertNotIn("name", row["scalars"])

    def test_unknown_or_foreign_script(self):
        sf = sample()
        sf.objects[13] = script("WeaponContentMod", "unrelated.dll")
        sf.objects[16] = script("CampaignContentMod")
        c = scan.Catalog(sf, "hash")
        self.assertFalse(any(row["kind"] in ("entry", "mutator") for row in c.extract()))
        self.assertTrue({"campaign", "unknown_component", "other_script_type"} <= c.flags)

    def test_pointer_resolution(self):
        c = scan.Catalog(sample(), "hash")
        c.sf.externals.append(None)
        for arg, status in ((pointer(17), "wrong_class"), (pointer(777), "unresolved"),
                            (pointer(0), "null"), (pointer(7, 1), "external"),
                            (pointer(7, 8), "invalid_file")):
            self.assertEqual(c.pointer(arg, (1,))["status"], status)
        with self.assertRaises(scan.Reject):
            c.pointer({"m_PathID": 0}, (1,))

    def test_reject_nonroot_and_bad_owner(self):
        sf = sample()
        sf.objects[2] = go()
        c = scan.Catalog(sf, "hash")
        self.assertEqual(c.extract(), [])
        self.assertIn("no_root_entries", c.flags)
        sf.objects[2] = go(9)
        with self.assertRaisesRegex(scan.Reject, "component_owner"):
            scan.Catalog(sf, "hash").extract()

    def test_unknown_config_is_not_exported(self):
        with self.assertRaises(scan.Reject):
            scan.configuration({"strings": [{"id": "a", "blob": b"x"}]})
        with self.assertRaises(scan.Reject):
            scan.configuration({"other": []})
        self.assertEqual(scan.configuration({"labels": []}), {"labels": []})

    def test_only_cabinet_retained(self):
        sink = scan.CabinetSink(4)
        for part in (b"12", b"34payload", b"more"):
            self.assertEqual(sink.write(part), len(part))
        self.assertEqual(sink.tell(), 15)
        self.assertEqual(sink.data, b"1234")


class InputPolicy(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name)
        self.file = self.base / "unique-private-name.rfc"
        self.file.write_bytes(b"local")
        self.sha = hashlib.sha256(b"local").hexdigest()

    def observe(self, path):
        with patch.object(scan, "load", return_value=sample()):
            return scan.file_record(path, 0, None)

    def test_same_bytes_separate_instances(self):
        other = self.base / "other.RFC"
        other.write_bytes(self.file.read_bytes())
        paths = list(scan.sources([self.base, self.file]))
        self.assertEqual(len(paths), 2)
        self.assertEqual({p for p, why in paths if not why}, {self.file, other})
        results = [self.observe(p) for p, _ in paths]
        self.assertEqual([r["sourceSha256"] for r in results], [self.sha]*2)
        summary = scan.summarize(results)
        self.assertEqual(summary["entries"]["mutator"], 2)
        for secret in (self.file.name, self.sha, "private text", "serialized component"):
            self.assertNotIn(secret, json.dumps(summary))
        self.assertFalse(summary["canSkipOriginal"])

    def test_patch_plugin_unreadable_and_corruption(self):
        for suffix, reason in ((".PATCH", "patch"), (".dll", "plugin")):
            marker = self.base / ("sibling"+suffix)
            marker.write_bytes(b"")
            self.assertEqual(self.observe(self.file)["flags"], [reason])
            marker.unlink()
        with patch.object(scan, "load", side_effect=ValueError(str(self.file))):
            result = scan.file_record(self.file, 0, None)
        self.assertEqual(result["status"], "rejected")
        self.assertNotIn(str(self.file), json.dumps(result))
        self.assertEqual(list(scan.sources([self.base / "absent.rfc"]))[0][1], "unreadable")

    def test_source_change_drops_entries(self):
        with patch.object(scan, "load", return_value=sample()), patch.object(
                scan.hashlib, "file_digest", side_effect=[hashlib.sha256(b"a"), hashlib.sha256(b"b")]):
            result = scan.file_record(self.file, 0, None)
        self.assertEqual(result["entries"], [])
        self.assertEqual(result["flags"], ["source_changed"])

    def test_symlink_is_not_visited(self):
        fake = NS(st_mode=0, st_file_attributes=1024)
        with patch.object(Path, "lstat", return_value=fake):
            self.assertEqual(list(scan.sources([self.file]))[0][1], "link")

    @unittest.skipUnless(os.environ.get("RFM_CATALOG_TEST_RFC"), "optional local sample")
    def test_real(self):
        path = Path(os.environ["RFM_CATALOG_TEST_RFC"])
        with path.open("rb") as f:
            sha = hashlib.file_digest(f, "sha256").hexdigest()
        results = []
        summary = scan.run([path], results.append)
        self.assertEqual(summary["files"], 1)
        self.assertGreater(len(results[0]["entries"]), 0)
        self.assertFalse(results[0]["canSkipOriginal"])
        self.assertEqual(results[0]["sourceSha256"], sha)
        self.assertTrue(all(e["sourceSha256"] == sha for e in results[0]["entries"]))
        with path.open("rb") as f:
            self.assertEqual(hashlib.file_digest(f, "sha256").hexdigest(), sha)


if __name__ == "__main__":
    unittest.main()
