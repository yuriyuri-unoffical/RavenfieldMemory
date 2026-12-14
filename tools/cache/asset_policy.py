"""Opt-in, offline RFC experiments. Never install these files as v1 cache hits.

Run with Python 3.11, UnityPy 1.25.4 and lz4. Only use trusted local bundles.
  python -I -B tools/cache/asset_policy.py sample.rfc --share --audio
  python -I -B tools/cache/asset_policy.py sample.rfc --audio -o private/sample.bundle

Without -o the same checks and in-memory edits run without publishing a file.
The experimental output retains every original object, including unreferenced
duplicates. Only typed references and two AudioClip flags may change. No
cross-bundle aliasing, replacement of game files or runtime routing is provided.
Static checks cannot establish safety for dynamic scripts or latency at playback.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from contextlib import redirect_stderr, redirect_stdout
from dataclasses import dataclass
import hashlib
import importlib.util
import io
import json
import math
import os
from pathlib import Path
import re
import stat
import struct
import sys
import tempfile


SCHEMA = "rfm-local-asset-experiment-v2"
MIB = 1 << 20
KINDS = {28: "Texture2D", 43: "Mesh", 48: "Shader", 74: "AnimationClip", 83: "AudioClip"}
BUILTINS = {"Resources/unity_builtin_extra": 15, "Library/unity default resources": 14}


class Reject(Exception):
    """Fail closed without substituting a partially verified bundle."""


def require(ok, reason="invalid_layout"):
    if not ok:
        raise Reject(reason)


def codec():
    name = "_rfm_local_unityfs"
    if name not in sys.modules:
        spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name("build_cache.py"))
        helper = importlib.util.module_from_spec(spec)
        sys.modules[name] = helper
        try:
            spec.loader.exec_module(helper)
        except BaseException:
            del sys.modules[name]
            raise
    return sys.modules[name]


def pointers(node, path=()):
    if isinstance(node, dict):
        # AnimatorController states also have a scalar m_PathID hash.
        if "m_FileID" in node:
            require(set(node) == {"m_FileID", "m_PathID"}, "ambiguous_pointer")
            yield path, node
            return
        children = node.items()
    elif isinstance(node, (list, tuple)):
        children = enumerate(node)
    else:
        return
    for key, item in children:
        if isinstance(item, (dict, list, tuple)):
            yield from pointers(item, path + (key,))


def target(node, path):
    for part in path:
        node = node[part]
    return node


@dataclass(frozen=True)
class Reference:
    owner: int
    kind: int
    path: tuple
    automatic: bool = False


def allowed_refs(kind, refs):
    """One private preload entry plus direct, compatible consumers only."""
    preload = direct = 0
    for ref in refs:
        p = ref.path
        if ref.kind == 142 and len(p) == 2 and p[0] == "m_PreloadTable":
            preload += 1
            continue
        if kind == 28:
            ok = (ref.kind == 21 and len(p) == 5 and p[:2] == ("m_SavedProperties", "m_TexEnvs")
                  and isinstance(p[2], int) and p[3:] == (1, "m_Texture"))
        elif kind == 43:
            ok = ref.kind == 33 and p == ("m_Mesh",)
        elif kind == 83:
            ok = ref.kind == 82 and p == ("m_audioClip",) and not ref.automatic
        else:
            ok = False
        if not ok:
            return False
        direct += 1
    return preload == 1 and direct > 0


def audio_tier(t, defer_long=False, *, streaming=False):
    """Return only the changes permitted by the selected audio tier."""
    length = t["m_Length"]
    if (not math.isfinite(length) or not 0 < length <= 3600 or t["m_LoadType"] != 0
            or t["m_PreloadAudioData"] is not True or t["m_LoadInBackground"]
            or t.get("m_Ambisonic", False) or t["m_IsTrackerFormat"] or t["m_SubsoundIndex"] != 0
            or t["m_Channels"] not in (1, 2) or not 8000 <= t["m_Frequency"] <= 96000
            or t["m_BitsPerSample"] != 16 or t["m_CompressionFormat"] != 1):
        return None
    if length < 2:
        return {}
    if length > 10 and streaming:
        return {"m_LoadType": 2}
    changes = {"m_LoadType": 1}
    # Keep preload unless the caller is explicitly testing prewarm/first play.
    if length > 10 and defer_long:
        changes["m_PreloadAudioData"] = False
    return changes


def cache_audio_edit(obj, stream, resource, cab, stream_long=False):
    """A v2 cache may patch only the low byte of a verified little-endian load type."""
    fields = obj.read_typetree(check_read=True)
    changes = audio_tier(fields, streaming=stream_long)
    if not changes or not resource:
        return None
    source = fields["m_Resource"]
    offset, size = source["m_Offset"], source["m_Size"]
    if (source["m_Source"] != f"archive:/{cab}/{cab}.resource"
            or size < 68 or offset < 0 or offset + size > resource[1]):
        return None
    saved = stream.tell()
    stream.seek(resource[0] + offset)
    header = stream.read(68)
    stream.seek(saved)
    if not audio_payload_ok(header, fields, size):
        return None
    raw = obj.get_raw_data()
    nodes = obj.serialized_type.node.m_Children
    require([(n.m_Type, n.m_Name) for n in nodes[:2]] ==
            [("string", "m_Name"), ("int", "m_LoadType")], "audio_type_tree")
    pos = (struct.unpack_from("<I", raw)[0] + 7) & ~3
    new = changes["m_LoadType"]
    require(raw[pos:pos+4] == bytes(4) and typed_bytes(obj, fields) == raw and
            typed_bytes(obj, {**fields, **changes}) == raw[:pos] + bytes([new]) + raw[pos+1:],
            "audio_round_trip")
    pcm = round(fields["m_Length"] * fields["m_Frequency"]) * fields["m_Channels"] * 2
    return obj.byte_start + pos, new, pcm


def texture_ok(t, size):
    w, h, mips = t["m_Width"], t["m_Height"], t["m_MipCount"]
    if (t["m_IsReadable"] or t["m_StreamingMipmaps"] or t["m_MipsStripped"]
            or t["m_IsPreProcessed"] or t["m_PlatformBlob"] or t["image data"]
            or t["m_TextureFormat"] not in (10, 12) or t["m_TextureDimension"] != 2
            or t["m_ImageCount"] != 1 or not 0 < min(w, h) <= max(w, h) <= 16384
            or w & (w-1) or h & (h-1) or mips != max(w, h).bit_length()):
        return False
    block = 8 if t["m_TextureFormat"] == 10 else 16
    required = sum(max(1, w >> (i+2)) * max(1, h >> (i+2)) * block for i in range(mips))
    return required == size == t["m_CompleteImageSize"]


def mesh_ok(t, size):
    # Exclude skinned, collision, compressed and externally streamed layouts.
    if (size or t["m_MeshCompression"] or t["m_IsReadable"] or t["m_KeepVertices"]
            or t["m_KeepIndices"] or t["m_IndexFormat"] not in (0, 1)
            or t["m_BindPose"] or t["m_BoneNameHashes"] or t["m_BonesAABB"]
            or t["m_RootBoneNameHash"] or t["m_VariableBoneCountWeights"]
            or any(t["m_Shapes"].values()) or t["m_BakedConvexCollisionMesh"]
            or t["m_BakedTriangleCollisionMesh"] or not t["m_SubMeshes"]):
        return False
    vertices = t["m_VertexData"]["m_VertexCount"]
    if not 0 < vertices or not t["m_VertexData"]["m_DataSize"]:
        return False
    width = 2 if t["m_IndexFormat"] == 0 else 4
    indices = bytes(t["m_IndexBuffer"])
    end = 0
    for part in t["m_SubMeshes"]:
        count, start = part["indexCount"], part["firstByte"]
        lo, length = part["firstVertex"], part["vertexCount"]
        if (part["topology"] != 0 or part["baseVertex"] or start != end
                or count <= 0 or count % 3 or lo < 0 or length <= 0 or lo+length > vertices):
            return False
        end = start + width*count
        fmt = "<H" if width == 2 else "<I"
        if end > len(indices) or any(not lo <= i < lo+length
                                    for i, in struct.iter_unpack(fmt, indices[start:end])):
            return False
    return end == len(indices)


def audio_payload_ok(payload, t, size=None):
    if len(payload) < 68:
        return False
    magic, version, samples, headers, names, data, encoding = struct.unpack_from("<4s6I", payload)
    # Only accept single-sample FSB5 Vorbis with directly encoded, known
    # sample rate and channel count. A frequency override is not inferred.
    sample, = struct.unpack_from("<Q", payload, 60)
    hz = {3: 11025, 5: 22050, 6: 24000, 7: 32000, 8: 44100, 9: 48000}
    return (magic == b"FSB5" and version == samples == 1 and encoding == 15 and headers >= 8
            and names == 0 and data > 0 and 60 + headers + names + data == (len(payload) if size is None else size)
            and hz.get((sample >> 1) & 15) == t["m_Frequency"]
            and (sample >> 5) & 3 == t["m_Channels"] - 1
            and (sample >> 7) & ((1 << 27)-1) == 0
            and sample >> 34 == round(t["m_Length"] * t["m_Frequency"]) > 0)


def parts(kind, t, raw, cab, nodes, expanded):
    """Normalize only the storage offset. All metadata, names and bytes must match."""
    if kind == 83:
        stream = t["m_Resource"]
        path, pos, size = (stream[k] for k in ("m_Source", "m_Offset", "m_Size"))
        suffix = ".resource"
    else:
        stream = t["m_StreamData"]
        path, pos, size = (stream[k] for k in ("path", "offset", "size"))
        suffix = ".resS"
        if kind == 43 and size == 0:
            require(pos == 0 and not path, "invalid_inline_mesh")
            return raw, b""
    require(path == "archive:/" + cab + "/" + cab + suffix, "external_resource")
    begin, span = nodes[cab + suffix]
    require(0 <= pos < pos + size <= span, "invalid_stream_extent")
    label = path.encode("ascii")
    field = struct.pack("<I", len(label)) + label + bytes(-len(label) % 4)
    record = (field + struct.pack("<QQ", pos, size) if kind == 83 else
              struct.pack("<QI", pos, size) + field)
    start = raw.find(record)
    require(start >= 0 and raw.count(record) == 1, "ambiguous_stream")
    offset = start + (len(field) if kind == 83 else 0)
    payload = expanded[begin+pos:begin+pos+size]
    return raw[:offset]+bytes(8)+raw[offset+8:], payload


def digest(parts):
    h = hashlib.sha256()
    for part in parts:
        h.update(struct.pack("<Q", len(part)))
        h.update(part)
    return h.digest()


def layout(h):
    require(h.version in (7, 8) and re.fullmatch(r"2020\.3\.\d+f\d+(c\d+)?", h.build)
            and h.checksum == bytes(16), "unsupported_header")
    require(0 < h.decoded <= 192*MIB and 1 <= len(h.entries) <= 3, "layout_limit")
    require(all(not tag & ~67 for _, _, tag in h.blocks), "unsupported_blocks")
    pos, size, tag, cab = h.entries[0]
    require(pos == 0 and tag == 4 and 64 <= size <= 48*MIB
            and re.fullmatch(r"CAB-[a-fA-F0-9]{32}", cab))
    nodes = {cab: (0, size)}
    end = size
    for pos, span, tag, name in h.entries[1:]:
        require(name in (cab+".resS", cab+".resource") and name not in nodes and not tag
                and end <= pos < pos+span <= h.decoded)
        nodes[name] = (pos, span)
        end = pos+span
    return cab, nodes


def cabinet(data, name, build):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    require(struct.unpack_from(">I", data, 8)[0] == 22 and data[16] == 0
            and struct.unpack_from(">Q", data, 24)[0] == len(data))
    sf = SerializedFile(EndianBinaryReader(data), name=name)
    require(sf._enable_type_tree and sf.unity_version == build and sf.target_platform == 5
            and all(t.node is not None for t in sf.types) and not sf.ref_types
            and 0 < len(sf.objects) <= 100000, "unsupported_type_tree")
    for ref in sf.externals:
        require(ref.path in BUILTINS and ref.type == 0
                and ref.guid == bytes(8) + bytes([BUILTINS[ref.path]]) + bytes(7),
                "cross_bundle_dependency")
    end = sf.header.data_offset
    for obj in sorted(sf.objects.values(), key=lambda x: x.byte_start):
        require(obj.path_id and end <= obj.byte_start and obj.byte_size > 0
                and 0 <= obj.type_id < len(sf.types)
                and obj.byte_start % 4 == 0 and obj.serialized_type is sf.types[obj.type_id]
                and obj.serialized_type.class_id == obj.type.value)
        end = obj.byte_start + obj.byte_size
        require(end <= len(data))
    return sf


def graph(sf):
    interest = {pid for pid, obj in sf.objects.items() if obj.type.value in (28, 43, 83)}
    refs = defaultdict(list)
    kinds = Counter(obj.type.value for obj in sf.objects.values())
    require(kinds[142] == 1 and not kinds[49], "script_or_nonstandard_root")
    has_pointers = set()
    for ix, typ in enumerate(sf.types):
        names = {n.m_Name for n in typ.node.traverse()}
        require("m_FileID" not in names or "m_PathID" in names, "ambiguous_type_tree")
        if "m_FileID" in names:
            has_pointers.add(ix)
    for pid, obj in sf.objects.items():
        kind = obj.type.value
        if obj.type_id not in has_pointers and kind not in (115, 142):
            continue
        fields = obj.read_typetree(check_read=True)
        if kind == 115:
            require(fields["m_AssemblyName"] == "Assembly-CSharp.dll"
                    and fields["m_ClassName"] != "ScriptedBehaviour", "unverified_script")
        if kind == 142:
            require(not fields["m_IsStreamedSceneAssetBundle"] and not fields["m_Dependencies"]
                    and len(fields["m_Container"]) == 1, "unsupported_root")
            root = fields["m_Container"][0][1]
            root_id = root["asset"]["m_PathID"]
            require(root["preloadIndex"] == 0 and root["preloadSize"] == len(fields["m_PreloadTable"])
                    and not root["asset"]["m_FileID"] and root_id in sf.objects
                    and sf.objects[root_id].type.value == 1)
        for path, ref in pointers(fields):
            fid, to = ref["m_FileID"], ref["m_PathID"]
            require(0 <= fid <= len(sf.externals) and (fid or to == 0 or to in sf.objects),
                    "dangling_pointer")
            if not fid and to in interest:
                auto = kind == 82 and (fields["Loop"] or fields["m_PlayOnAwake"])
                refs[to].append(Reference(pid, kind, path, auto))
    return refs


def typed_bytes(obj, fields):
    from UnityPy.helpers import TypeTreeHelper
    from UnityPy.streams import EndianBinaryWriter
    writer = EndianBinaryWriter(endian=obj.reader.endian)
    TypeTreeHelper.write_typetree(fields, obj.serialized_type.node, writer, obj.assets_file)
    return writer.bytes


def validate_pointer_count(data, start, pid, refs):
    # Raw scans are a veto only. The writer never searches and replaces bytes.
    return (abs(pid) > 2**40 and
            data.count(struct.pack("<iq", 0, pid), start) == len(refs))


def plan(sf, data, cab, nodes, expanded, share, audio, defer_long, stats):
    refs = graph(sf)
    representatives, aliases, changes = {}, {}, {}
    retained = set()
    scan_budget = 1024*MIB
    for pid, obj in sorted(sf.objects.items()):
        kind = obj.type.value
        if kind not in KINDS:
            continue
        label = KINDS[kind]
        stats["objects_"+label] += 1
        # No identity or dynamic-state proof for shaders or animated bindings.
        if kind in (48, 74):
            token = (obj.type_id, digest((obj.get_raw_data(),)))
            stats["raw_duplicate_retained_"+label] += int(token in retained)
            retained.add(token)
            continue
        if not (share or (audio and kind == 83)):
            continue
        if not allowed_refs(kind, refs.get(pid, ())):
            stats["unsafe_references_"+label] += 1
            continue
        fields = obj.read_typetree(check_read=True)
        if any(True for _ in pointers(fields)):
            stats["outgoing_reference"] += 1
            continue
        if kind != 83 and fields["m_IsReadable"]:
            stats["readable_retained"] += 1
            continue
        raw = obj.get_raw_data()
        metadata, payload = parts(kind, fields, raw, cab, nodes, expanded)
        settings = {}
        if kind == 83:
            settings = audio_tier(fields, defer_long)
            suitable = settings is not None and audio_payload_ok(payload, fields)
        elif kind == 28:
            suitable = texture_ok(fields, len(payload))
        else:
            suitable = mesh_ok(fields, len(payload))
        if not suitable:
            stats["unsupported_settings_"+label] += 1
            continue
        token = (kind, obj.type_id, digest((metadata, payload))) if share else None
        if not (share or settings):
            continue
        if scan_budget < len(data):
            stats["scan_limit_retained"] += 1
            continue
        scan_budget -= len(data)
        if not validate_pointer_count(data, sf.header.data_offset, pid, refs[pid]):
            stats["ambiguous_reference"] += 1
            continue
        if share and token in representatives:
            keep = representatives[token]
            other = sf.objects[keep]
            original = parts(kind, other.read_typetree(), other.get_raw_data(), cab, nodes, expanded)
            require((metadata, payload) == original, "digest_collision")
            aliases[pid] = keep
            stats["aliased_"+label] += 1
            continue
        if share:
            representatives[token] = pid
        if audio and settings:
            changes[pid] = settings
            stats["compressed_in_memory"] += 1
            stats["deferred_preload"] += int("m_PreloadAudioData" in settings)
            stats["nominal_pcm16_bytes"] += round(fields["m_Length"] * fields["m_Frequency"]) * fields["m_Channels"] * 2
    return refs, aliases, changes


def apply_plan(sf, data, cab, refs, aliases, changes):
    """Only same-size edits, followed by a new typed read and graph comparison."""
    redirect = defaultdict(list)
    expected = {pid: list(group) for pid, group in refs.items()}
    for old, new in aliases.items():
        require(new != old and new not in aliases and sf.objects[new].type_id == sf.objects[old].type_id)
        expected[new].extend(expected.pop(old))
        for ref in refs[old]:
            redirect[ref.owner].append((ref.path, old, new))
    result = bytearray(data)
    for pid in sorted(set(redirect) | set(changes)):
        obj = sf.objects[pid]
        fields = obj.read_typetree(check_read=True)
        raw = obj.get_raw_data()
        require(typed_bytes(obj, fields) == raw, "non_lossless_type_tree")
        for path, old, new in redirect.get(pid, ()):
            pp = target(fields, path)
            require(pp == {"m_FileID": 0, "m_PathID": old})
            pp["m_PathID"] = new
        if pid in changes:
            require(obj.type.value == 83 and changes[pid] in (
                {"m_LoadType": 1}, {"m_LoadType": 1, "m_PreloadAudioData": False}))
            fields.update(changes[pid])
        encoded = typed_bytes(obj, fields)
        require(len(raw) == len(encoded) == obj.byte_size and raw != encoded, "changed_size")
        if pid in redirect:
            # Independent byte-level whitelist for each owner. Even a typed
            # serializer that alters padding or other flags must be rejected.
            wanted = raw
            for old in {item[1] for item in redirect[pid]}:
                before = struct.pack("<iq", 0, old)
                after = struct.pack("<iq", 0, aliases[old])
                require(wanted.count(before) == sum(x[1] == old for x in redirect[pid]))
                wanted = wanted.replace(before, after)
            require(wanted == encoded, "unintended_edit")
        result[obj.byte_start:obj.byte_start+obj.byte_size] = encoded
    verify = cabinet(bytes(result), cab, sf.unity_version)
    require(sf.objects.keys() == verify.objects.keys())
    actual = graph(verify)
    require(actual.keys() == expected.keys() and all(
        Counter(actual[k]) == Counter(expected[k]) for k in actual), "changed_topology")
    for pid in changes:
        t = verify.objects[pid].read_typetree()
        before = sf.objects[pid].read_typetree()
        require(t == {**before, **changes[pid]}, "audio_round_trip")
    for old in aliases:
        require(validate_pointer_count(result, sf.header.data_offset, old, []), "old_reference")
    return result


def safe_path(path):
    for item in (path, *path.parents):
        s = item.lstat()
        require(not stat.S_ISLNK(s.st_mode) and not getattr(s, "st_file_attributes", 0) & 1024,
                "linked_path")


def check_output(src, dest):
    require(dest.suffix.lower() == ".bundle" and src.parent not in dest.parents
            and not os.path.lexists(dest), "unsafe_destination")
    safe_path(dest.parent)
    require(dest.parent.is_dir(), "unsafe_destination")


def check_source(src):
    safe_path(src)
    require(src.suffix.lower() == ".rfc" and src.is_file(), "not_rfc")
    require(not any(p.suffix.lower() in (".patch", ".dll") for p in src.parent.iterdir()),
            "patch_or_plugin")
    stat_info = src.stat()
    require(0 < stat_info.st_size <= 96*MIB, "size_limit")
    with src.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def publish(raw, h, src, dest, source_hash, helper):
    check_output(src, dest)
    fd, filename = tempfile.mkstemp(prefix=".asset-policy-", dir=dest.parent)
    try:
        with os.fdopen(fd, "w+b") as out:
            expected = helper.write_blocks(raw, out, h)
            out.flush()
            os.fsync(out.fileno())
            out.seek(0)
            helper.verify_output(out, h, expected)
            out.seek(0)
            sha = hashlib.file_digest(out, "sha256").hexdigest()
        require(check_source(src) == source_hash, "source_changed")
        check_output(src, dest)
        # Windows rename rejects an existing destination. POSIX rename would
        # replace it, so use a no-replace link to our own temporary file there.
        if os.name == "nt":
            os.rename(filename, dest)
        else:
            os.link(filename, dest)
        return dict(derived_sha256=sha, decoded_sha256=expected[0], decoded_crc32=expected[1])
    finally:
        Path(filename).unlink(missing_ok=True)


def rewrite_bundle(source, destination=None, *, share=False, audio=False, defer_long=False):
    """Return a JSON-ready audit. Never consume changed data as lossless v1."""
    report = dict(schema=SCHEMA, changed=False, published=False,
                  share=share, audio=audio, defer_long=defer_long)
    stats = Counter()
    try:
        require(share or audio, "no_policy")
        require(not defer_long or audio, "defer_requires_audio")
        src = Path(os.path.abspath(source))
        dest = None if destination is None else Path(os.path.abspath(destination))
        if dest is not None:
            check_output(src, dest)
        src_hash = report["source_sha256"] = check_source(src)
        helper = codec()
        with io.BytesIO() as stream:
            with src.open("rb") as f:
                header = helper.header(f)
                cab, nodes = layout(header)
                helper.decode(f, stream, header)
            stream.seek(0)
            data = stream.read(nodes[cab][1])
            sf = cabinet(data, cab, header.build)
            with stream.getbuffer() as view:
                refs, aliases, changes = plan(sf, data, cab, nodes, view, share, audio, defer_long, stats)
            if not (aliases or changes):
                report["reason"] = "no_candidate"
            else:
                rewritten = apply_plan(sf, data, cab, refs, aliases, changes)
                stream.seek(0)
                stream.write(rewritten)
                require(check_source(src) == src_hash, "source_changed")
                if dest is not None:
                    report.update(publish(stream, header, src, dest, src_hash, helper))
                    report["published"] = True
                report["changed"] = True
    except Reject as exc:
        report["reason"] = str(exc)
    except ImportError:
        report["reason"] = "missing_dependency"
    except Exception as exc:
        report["reason"] = "unsupported_or_failed"
        report["error_type"] = type(exc).__name__
    report["counts"] = dict(stats)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", "-o", type=Path)
    parser.add_argument("--share", action="store_true", help="private typed aliases within this RFC only")
    parser.add_argument("--audio", action="store_true", help="opt in to 2+ second Vorbis changes")
    parser.add_argument("--defer-long", action="store_true", help="test disabling preload above 10 seconds")
    args = parser.parse_args()
    with open(os.devnull, "w") as sink, redirect_stdout(sink), redirect_stderr(sink):
        result = rewrite_bundle(args.source, args.output, share=args.share,
                                audio=args.audio, defer_long=args.defer_long)
    print(json.dumps(result, sort_keys=True))
    return int("reason" in result and result["reason"] != "no_candidate")


if __name__ == "__main__":
    sys.exit(main())
