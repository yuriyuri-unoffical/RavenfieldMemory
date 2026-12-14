"""Read-only M2 catalog feasibility checks for trusted local RFCs.

python -I -B tools/catalog/scan_entries.py path/to/file.rfc path/to/folder
python -I -B tools/catalog/scan_entries.py path/to/folder --entries

The default output is one anonymous JSON summary. --entries emits PRIVATE
JSONL with a row per file followed by the summary. This exposes original
names, descriptions, default values, PPtrs and content hashes, never paths
added by this tool, images, executable scripts or payloads. Do not publish it.
Indexes are zero-based source positions, not game registration order. An
observed field is not a prediction of runtime values. No file can be skipped.
Requires the adjacent cache reader and its UnityPy/lz4 dependencies.
"""
from __future__ import annotations

import argparse
from collections import Counter
from contextlib import redirect_stderr, redirect_stdout
import gc
import hashlib
import json
import math
import os
from pathlib import Path
import stat
import sys


SCHEMA = "rfc-catalog-observation-v1"
MIB = 1 << 20
KINDS = {
    "WeaponContentMod": "entry", "VehicleContentMod": "vehicle",
    "ActorSkinContentMod": "skin", "MutatorContentMod": "mutator",
}
ARRAYS = {"entry": "weaponEntries", "skin": "skins", "mutator": "mutators"}
SLOTS = ("jeep", "jeepMachineGun", "quad", "tank", "apc", "attackBoat",
         "rhib", "attackHelicopter", "transportHelicopter", "attackPlane",
         "bombPlane", "turretMachineGun", "turretAntiTank", "turretAntiAir")
# Observed Assembly-CSharp vehicle component class names. Never infer a
# vehicle's display name from its GameObject or its variant provider.
VEHICLE_COMPONENTS = {"Vehicle", "Airplane", "AnimationDrivenVehicle", "ArcadeCar",
                      "Boat", "Car", "Helicopter", "Plane", "Tank"}
FIELDS = {
    "entry": ("name", "slot", "type", "defaultTier", "distance", "sortPriority",
              "mainRole", "tags", "hidden", "usableByAi", "isAvailableByDefault"),
    "vehicle": ("name", "vehicleType", "turretType", "isTurret", "defaultRarityTier"),
    "skin": ("name",),
    "mutator": ("name", "description", "uniqueMutatorID", "isVisible"),
}


class Reject(Exception):
    pass


def check(condition, reason):
    if not condition:
        raise Reject(reason)


def scalar(value):
    return type(value) in (str, int, bool) or (type(value) is float and math.isfinite(value))


def strings(value):
    return isinstance(value, list) and all(isinstance(item, str) for item in value)


def configuration(data):
    """Copy only declared field definitions. Keep absent values absent."""
    groups = ("labels", "integers", "floats", "ranges", "strings", "bools", "dropdowns")
    check(isinstance(data, dict) and set(data) <= set(groups), "configuration_layout")
    result = {}
    for group, definitions in data.items():
        check(isinstance(definitions, list) and len(definitions) <= 4096, "configuration_layout")
        result[group] = []
        for item in definitions:
            keys = {"id", "displayName", "orderPriority"}
            if group != "labels":
                keys.add("value")
            check(isinstance(item, dict) and set(item) == keys
                  and isinstance(item["id"], str) and isinstance(item["displayName"], str)
                  and type(item["orderPriority"]) is int, "configuration_fields")
            if group in ("ranges", "dropdowns"):
                v = item["value"]
                if group == "ranges":
                    check(isinstance(v, dict) and set(v) == {"min", "max", "value", "wholeNumbers"}
                          and all(scalar(x) for x in v.values()), "range_fields")
                else:
                    check(isinstance(v, dict) and set(v) == {"index", "labels"}
                          and type(v["index"]) is int and strings(v["labels"]), "dropdown_fields")
            elif group != "labels":
                check(scalar(item["value"]), "configuration_value")
            result[group].append(item)
    return result


class Catalog:
    def __init__(self, sf, sha):
        self.sf = sf
        self.sha = sha
        self.rows = []
        self.flags = set()
        self.scripts = {}
        self.behaviours = {}

    def read(self, pid):
        return self.sf.objects[pid].read_typetree(check_read=True)

    def pointer(self, value, accepted):
        check(isinstance(value, dict) and set(value) == {"m_FileID", "m_PathID"}
              and type(value["m_FileID"]) is int and type(value["m_PathID"]) is int,
              "invalid_pointer")
        fid, pid = value["m_FileID"], value["m_PathID"]
        p = {"m_FileID": fid, "m_PathID": str(pid)}  # lossless in JavaScript
        if fid:
            p["status"] = "external" if 0 < fid <= len(self.sf.externals) else "invalid_file"
        elif not pid:
            p["status"] = "null"
        elif pid not in self.sf.objects:
            p["status"] = "unresolved"
        else:
            p["classID"] = self.sf.objects[pid].type.value
            p["status"] = "local" if p["classID"] in accepted else "wrong_class"
        return p

    def observe(self, row, key, value, accepted):
        p = self.pointer(value, accepted)
        row["references"][key] = p
        if p["status"] not in ("local", "null"):
            self.flags.add("unresolved_reference")
        return int(p["m_PathID"]) if p["status"] == "local" else None

    def components(self, pid):
        if pid in self.behaviours:
            return self.behaviours[pid]
        go = self.read(pid)
        result = []
        for position, component in enumerate(go["m_Component"]):
            link = component["component"]
            if link["m_FileID"] or link["m_PathID"] not in self.sf.objects:
                self.flags.add("unknown_component")
                continue
            cid = link["m_PathID"]
            if self.sf.objects[cid].type.value != 114:
                continue
            node = self.read(cid)
            check(node["m_GameObject"] == {"m_FileID": 0, "m_PathID": pid}, "component_owner")
            script = node["m_Script"]
            name = None if script["m_FileID"] else self.scripts.get(script["m_PathID"])
            if not name:
                self.flags.add("unknown_component")
                continue
            result.append((position, cid, name, node))
        self.behaviours[pid] = result
        return result

    def registration(self, root, ci, cid, kind, i):
        check(len(self.rows) < 10000, "entry_limit")
        row = dict(sourceSha256=self.sha, kind=kind, rootPathID=str(root),
                   componentIndex=ci, componentPathID=str(cid), sourceIndex=i,
                   scalars={}, references={}, missing=[], canSkipOriginal=False)
        self.rows.append(row)
        return row

    @staticmethod
    def copy_fields(row, node):
        for key in FIELDS[row["kind"]]:
            if key not in node:
                row["missing"].append(key)
            else:
                value = node[key]
                check(strings(value) if key == "tags" else scalar(value), "unknown_scalar")
                if key in ("name", "description"):
                    check(isinstance(value, str), "invalid_name_or_description")
                row["scalars"][key] = value

    def prefab(self, row, node, key):
        if key not in node:
            row["missing"].append(key)
            return None
        pid = self.observe(row, key, node[key], (1,))
        if pid is None:
            self.flags.add("prefab_unavailable")
        return pid

    def entry(self, row, node):
        self.copy_fields(row, node)
        pid = self.prefab(row, node, "prefab")
        if "uiSprite" in node:
            self.observe(row, "uiSprite", node["uiSprite"], (213,))
        elif pid:
            # The entry's own serialized UI field is often absent. Preserve
            # prefab observations separately, never synthesize the entry field.
            for _, cid, _, comp in self.components(pid):
                if "uiSprite" in comp:
                    self.observe(row, "prefabComponent."+str(cid)+".uiSprite", comp["uiSprite"], (213,))
        if "uiSprite" not in node:
            row["missing"].append("uiSprite")

    def mutator(self, row, node):
        self.copy_fields(row, node)
        self.prefab(row, node, "mutatorPrefab")
        if "menuImage" in node:
            self.observe(row, "menuImage", node["menuImage"], (28, 213))
        else:
            row["missing"].append("menuImage")
        if "configuration" in node:
            try:
                row["configuration"] = configuration(node["configuration"])
            except Reject:
                self.flags.add("unsupported_configuration")
        else:
            row["missing"].append("configuration")

    def skin(self, row, node):
        self.copy_fields(row, node)
        self.prefab(row, node, "prefab")
        if "thumbnail" in node:
            self.observe(row, "thumbnail", node["thumbnail"], (28, 213))
        else:
            row["missing"].append("thumbnail")
        for part in ("characterSkin", "armSkin", "kickLegSkin"):
            if part not in node:
                row["missing"].append(part)
                continue
            fields = node[part]
            if "mesh" in fields:
                self.observe(row, part+".mesh", fields["mesh"], (43,))
            else:
                row["missing"].append(part+".mesh")
            if "materials" in fields:
                for i, mat in enumerate(fields["materials"]):
                    self.observe(row, f"{part}.materials[{i}]", mat, (21,))

    def vehicles(self, root, ci, cid, node):
        modern = "variants" in node
        sections = node["variants"] if modern else [node]
        check(isinstance(sections, list) and len(sections) <= 1024, "vehicle_variants")
        if modern and any(key in node for key in SLOTS):
            self.flags.add("mixed_vehicle_layout")
        for variant, section in enumerate(sections):
            check(isinstance(section, dict), "vehicle_layout")
            if set(SLOTS) - section.keys():
                self.flags.add("unknown_slot_layout")
            # Keep positions in the original field list, including gaps for
            # null slots. Never map slot names to guessed integer enum values.
            fields = [(k, v) for k, v in section.items() if k in SLOTS]
            for i, (key, ptr) in enumerate(fields):
                if ptr == {"m_FileID": 0, "m_PathID": 0}:
                    continue
                row = self.registration(root, ci, cid, "vehicle", i)
                row["sourceSlot"] = key
                if modern:
                    row["variantIndex"] = variant
                    if "name" in section and isinstance(section["name"], str):
                        row["variantName"] = section["name"]
                pid = self.observe(row, "prefab", ptr, (1,))
                matching = [] if not pid else [
                    (component, data) for _, component, name, data in self.components(pid)
                    if name in VEHICLE_COMPONENTS]
                if len(matching) != 1:
                    self.flags.add("unresolved_vehicle_component")
                    data = {}
                else:
                    component, data = matching[0]
                    row["prefabComponentPathID"] = str(component)
                self.copy_fields(row, data)
                if "texture" in data:
                    self.observe(row, "texture", data["texture"], (28, 213))
                else:
                    row["missing"].append("texture")

    def extract(self):
        bundles = []
        for pid, obj in self.sf.objects.items():
            kind = obj.type.value
            if kind == 49:
                self.flags.add("text_asset")
            elif kind == 115:
                meta = self.read(pid)
                cls = meta["m_ClassName"]
                if cls == "ScriptedBehaviour":
                    self.flags.add("script")
                if cls == "CampaignContentMod":
                    self.flags.add("campaign")
                if meta["m_AssemblyName"] != "Assembly-CSharp.dll" or meta["m_Namespace"]:
                    self.flags.add("other_script_type")
                else:
                    self.scripts[pid] = cls
            elif kind == 142:
                bundles.append(pid)
        check(len(bundles) == 1, "bundle_count")
        bundle = self.read(bundles[0])
        check(not bundle["m_IsStreamedSceneAssetBundle"] and not bundle["m_Dependencies"]
              and len(bundle["m_Container"]) == 1, "unsupported_container")
        obj = bundle["m_Container"][0][1]["asset"]
        check(self.pointer(obj, (1,))["status"] == "local", "missing_root")
        root = obj["m_PathID"]
        for ci, cid, cls, node in self.components(root):
            if cls not in KINDS:
                if cls.endswith("ContentMod"):
                    self.flags.add("unknown_content")
                continue
            kind = KINDS[cls]
            if not node.get("m_Enabled"):
                self.flags.add("component_not_enabled")
            if kind == "vehicle":
                self.vehicles(root, ci, cid, node)
                continue
            items = node.get(ARRAYS[kind])
            check(isinstance(items, list), "unsupported_collection")
            for i, value in enumerate(items):
                check(isinstance(value, dict), "unsupported_entry")
                row = self.registration(root, ci, cid, kind, i)
                getattr(self, kind)(row, value)
        if self.flags.intersection({"script", "campaign", "unknown_content", "other_script_type"}):
            self.flags.add("runtime_registration_rejected")
        if not self.rows:
            self.flags.add("no_root_entries")
        if any(row["missing"] for row in self.rows):
            self.flags.add("missing_fields")
        return self.rows


class CabinetSink:
    """Discard external resources while the codec validates all block sizes."""
    def __init__(self, limit):
        self.limit = limit
        self.data = bytearray()
        self.position = 0

    def tell(self):
        return self.position

    def write(self, chunk):
        n = min(self.limit - len(self.data), len(chunk))
        if n:
            self.data.extend(memoryview(chunk)[:n])
        self.position += len(chunk)
        return len(chunk)


def load(stream, codec):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    try:
        h = codec.header(stream)
    except codec.Skip as exc:
        raise Reject("unsupported_header") from exc
    check(h.decoded <= 192*MIB and 1 <= len(h.entries) <= 3, "decode_limit")
    start, span, tag, cab = h.entries[0]
    check(start == 0 and 64 <= span <= 48*MIB and tag == 4, "unsupported_cabinet")
    check(all(not flags and label in (cab+".resS", cab+".resource")
              for _, _, flags, label in h.entries[1:]), "extra_cabinet")
    sink = CabinetSink(span)
    codec.decode(stream, sink, h)
    check(len(sink.data) == span, "short_cabinet")
    sf = SerializedFile(EndianBinaryReader(sink.data), name=cab)
    check(sf.unity_version == h.build and sf.header.version in (17, 22)
          and sf.header.endian == "<" and sf.target_platform == 5 and sf._enable_type_tree
          and all(t.node is not None for t in sf.types), "unsupported_type_tree")
    check(0 < len(sf.objects) <= 100000, "object_limit")
    end = sf.header.data_offset
    for o in sorted(sf.objects.values(), key=lambda x: x.byte_start):
        check(o.byte_start >= end and o.byte_size > 0 and o.path_id
              and o.serialized_type.class_id == o.type.value, "object_layout")
        end = o.byte_start + o.byte_size
        check(end <= span, "object_bounds")
    return sf


def safe_path(path):
    for item in (path, *path.parents):
        status = item.lstat()
        check(not stat.S_ISLNK(status.st_mode)
              and not getattr(status, "st_file_attributes", 0) & 1024, "link")


def sources(arguments):
    # Only repeated paths are deduplicated. Equal bytes in separate
    # directories remain distinct instances of the original file.
    seen = set()
    pending = [(Path(os.path.abspath(p)), True) for p in reversed(arguments)]
    while pending:
        path, explicit = pending.pop()
        if path in seen:
            continue
        seen.add(path)
        try:
            safe_path(path)
            if path.is_dir():
                pending.extend((p, False) for p in sorted(path.iterdir(), reverse=True)
                               if p.suffix.lower() == ".rfc" or p.is_dir())
            elif path.suffix.lower() == ".rfc" and path.is_file():
                yield path, None
            elif explicit:
                yield path, "not_rfc"
        except Reject as exc:
            yield path, str(exc)
        except OSError:
            yield path, "unreadable"


def verify_project(path):
    safe_path(path)
    suffixes = {p.suffix.lower() for p in path.parent.iterdir()}
    check(".patch" not in suffixes, "patch")
    check(".dll" not in suffixes, "plugin")


def file_record(path, sequence, codec, reason=None):
    result = dict(schema=SCHEMA, record="file", instance=sequence, entries=[],
                  canSkipOriginal=False, status="rejected", flags=[])
    try:
        if reason:
            raise Reject(reason)
        verify_project(path)
        before = path.stat()
        check(0 < before.st_size <= 96*MIB, "size_limit")
        with path.open("rb") as stream:
            sha = hashlib.file_digest(stream, "sha256").hexdigest()
            result["sourceSha256"] = sha
            stream.seek(0)
            sf = load(stream, codec)
        result["build"] = sf.unity_version
        catalog = Catalog(sf, sha)
        entries = catalog.extract()
        verify_project(path)
        with path.open("rb") as f:
            check(hashlib.file_digest(f, "sha256").hexdigest() == sha, "source_changed")
        after = path.stat()
        check((before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns) ==
              (after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns), "source_changed")
        result["entries"] = entries
        result["flags"] = sorted(catalog.flags)
        result["status"] = "partial" if catalog.flags else "observed"
    except Reject as exc:
        result["flags"] = [str(exc)]
    except Exception:
        # Third-party error text may contain local paths or serialized data.
        result["flags"] = ["malformed_or_unsupported"]
    return result


def summarize(records, emit=None):
    statuses, flags, kinds, missing, refs = (Counter() for _ in range(5))
    for record in records:
        statuses[record["status"]] += 1
        flags.update(record["flags"])
        for row in record["entries"]:
            kind = row["kind"]
            kinds[kind] += 1
            missing.update(kind+"."+name for name in row["missing"])
            for key, pointer in row["references"].items():
                label = key.split(".")[-1].split("[")[0]
                if key.startswith("prefabComponent."):
                    label = "prefabComponent."+label
                refs[kind+"."+label+"."+pointer["status"]] += 1
        if emit:
            emit(record)
    return dict(record="summary", schema=SCHEMA, files=sum(statuses.values()),
                status=dict(statuses), fileFlags=dict(flags), entries=dict(kinds),
                missing=dict(missing), references=dict(refs), canSkipOriginal=False,
                scope="Serialized observations only. No runtime registration or loading decisions.")


def run(paths, emit=None):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "cache"))
    with open(os.devnull, "w") as sink:
        with redirect_stderr(sink), redirect_stdout(sink):
            import build_cache as codec

        def records():
            for seq, (path, reason) in enumerate(sources(paths)):
                with redirect_stderr(sink), redirect_stdout(sink):
                    record = file_record(path, seq, codec, reason)
                    gc.collect()
                yield record
        return summarize(records(), emit)


def output(record):
    print(json.dumps(record, ensure_ascii=True, allow_nan=False, sort_keys=True), flush=True)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("paths", nargs="+", type=Path)
    p.add_argument("--entries", action="store_true", help="include private metadata as JSONL on stdout")
    args = p.parse_args()
    try:
        summary = run(args.paths, output if args.entries else None)
    except ImportError:
        output(dict(error="requires cache reader, UnityPy and lz4", canSkipOriginal=False))
        return 2
    output(summary)
    return int(not summary["files"] or bool(summary["status"].get("rejected")))


if __name__ == "__main__":
    sys.exit(main())
