"""Local, read-only RFC audio reference census. No dependency on the plugin."""
import gc
import io
import json
import lzma
import math
import os
from pathlib import Path
import re
import stat
import struct
import sys
from collections import Counter
from contextlib import redirect_stderr, redirect_stdout

sys.dont_write_bytecode = True
MIB = 1 << 20
MAX_FILE, MAX_DECODED, MAX_TABLE = 96*MIB, 192*MIB, 65536


class Skip(Exception):
    pass


def require(ok, reason="unsupported_or_damaged"):
    if not ok:
        raise Skip(reason)


def unpack(f, fmt):
    return struct.unpack(fmt, f.read(struct.calcsize(fmt)))


def string(f):
    buf = bytearray()
    for _ in range(128):
        b = f.read(1)
        if b == b"\0":
            return buf.decode("ascii")
        require(b)
        buf.extend(b)
    raise Skip("unsupported_or_damaged")


def block(data, size, mode):
    if mode == 0:
        require(len(data) == size)
        return data
    if mode in (2,3):
        import lz4.block
        result = lz4.block.decompress(data, uncompressed_size=size)
    elif mode == 1:
        prop, dictionary = struct.unpack_from("<BI", data)
        require(4096 <= dictionary <= 8*MIB and prop < 225)
        spec = dict(id=lzma.FILTER_LZMA1, dict_size=dictionary,
                    lc=prop%9, lp=(prop//9)%5, pb=prop//45)
        decoder = lzma.LZMADecompressor(format=lzma.FORMAT_RAW, filters=[spec])
        result = decoder.decompress(memoryview(data)[5:], max_length=size+1)
        require(not decoder.unused_data)
    else:
        raise Skip("unsupported_or_damaged")
    require(len(result) == size)
    return result


def metadata(f, length):
    require(0 < length <= MAX_FILE, "size_limit_or_empty")
    require(string(f) == "UnityFS")
    version, = unpack(f, ">I")
    require(version in (7,8), "unsupported_version")
    string(f)
    build = string(f)
    require(re.fullmatch(r"2020\.3\.\d+f\d+(c\d+)?", build), "unsupported_version")
    declared, packed, plain, flags = unpack(f, ">QIII")
    require(declared == length and 0 < packed <= MAX_TABLE and 24 <= plain <= MAX_TABLE)
    require(flags & 64 and not flags & ~0x2ff and flags & 63 in (0,2,3))
    start = (f.tell()+15)&~15
    require(start+packed < length)
    tail = bool(flags & 128)
    f.seek(length-packed if tail else start)
    table = io.BytesIO(block(f.read(packed), plain, flags & 63))
    table.seek(16)
    count, = unpack(table, ">I")
    require(0 < count <= 4096)
    blocks = [unpack(table, ">IIH") for _ in range(count)]
    require(all(n and z and not tag & ~67 for n,z,tag in blocks))
    total = sum(n for n,_,_ in blocks)
    require(total <= MAX_DECODED, "decode_limit")
    start += 0 if tail else packed
    if flags & 512:
        start = (start+15)&~15
    require(start+sum(z for _,z,_ in blocks) == length-(packed if tail else 0))
    nodes, = unpack(table, ">I")
    require(nodes in (2,3))
    entries = [(*unpack(table, ">QQI"),string(table)) for _ in range(nodes)]
    require(table.tell() == plain)
    zero, span, flag, name = entries[0]
    require(zero == 0 and flag == 4 and 0 < span <= 48*MIB and re.fullmatch("CAB-[a-fA-F0-9]{32}",name))
    end = span
    for pos, size, kind, label in entries[1:]:
        require(pos >= end and size > 0 and pos+size <= total and kind == 0)
        end = pos+size
    require(entries[-1][3] == name+".resource" and (nodes == 2 or entries[1][3] == name+".resS"))
    f.seek(start)
    # Validate every block length but retain only serialized metadata and objects.
    cab = bytearray()
    for size, stored, tag in blocks:
        data = f.read(stored)
        require(len(data) == stored)
        decoded = block(data,size,tag&63)
        cab.extend(memoryview(decoded)[:span-len(cab)])
        del decoded, data
    require(len(cab) == span and span >= 64 and struct.unpack_from(">I",cab,8)[0] == 22)
    require(cab[16] == 0 and struct.unpack_from(">Q",cab,24)[0] == span)
    require(cab.startswith(build.encode()+b"\0",48) and cab[53+len(build)] == 1)
    return cab, build, name, entries[-1][1]


def pointers(node, path=()):
    if isinstance(node,dict):
        if "m_FileID" in node and "m_PathID" in node:
            yield path,node["m_FileID"],node["m_PathID"]
            return
        children = node.items()
    elif isinstance(node,(list,tuple)):
        children = enumerate(node)
    else:
        return
    for tag,value in children:
        if isinstance(value,(dict,list,tuple)):
            yield from pointers(value,path+(tag,))


def rejection(clip, refs):
    if (clip["m_LoadType"] != 0 or not clip["m_PreloadAudioData"] or clip["m_LoadInBackground"]
            or clip["m_CompressionFormat"] not in (0,1,2) or clip["m_IsTrackerFormat"]
            or clip["m_Ambisonic"] or clip["m_Channels"] not in (1,2)):
        return "settings"
    if refs["other"] or refs["preload"] != 1 or not refs["source"]:
        return "indirect_or_unresolved"
    if refs["loop"] or refs["awake"]:
        return "loop_or_auto"
    return None


def analyze(f, length):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    raw, build, name, size = metadata(f,length)
    sf = SerializedFile(EndianBinaryReader(raw),name=name)
    require(sf.header.version == 22 and sf._enable_type_tree and sf.unity_version == build)
    require(all(t.node is not None for t in sf.types))
    require(len(sf.objects) <= 100000)
    typed = {id(t) for t in sf.types if any(n.m_Name=="m_FileID" for n in t.node.traverse())}
    refs = {pid:Counter() for pid,obj in sf.objects.items() if obj.type.value==83}
    require(len(refs) <= 4096)
    clips = {}
    end = sf.header.data_offset
    for obj in sorted(sf.objects.values(),key=lambda o:o.byte_start):
        require(end <= obj.byte_start and obj.byte_size > 0)
        end = obj.byte_start+obj.byte_size
        require(end <= sf.header.file_size)
        if obj.type.value == 83:
            clip = obj.read_typetree()
            span = clip["m_Resource"]
            require(span["m_Source"] == f"archive:/{name}/{name}.resource")
            require(0 <= span["m_Offset"] < span["m_Offset"]+span["m_Size"] <= size)
            require(0 < clip["m_Frequency"] <= 384000 and math.isfinite(clip["m_Length"])
                    and 0 < clip["m_Length"] <= 86400)
            clips[obj.path_id] = clip
        if id(obj.serialized_type) not in typed:
            continue
        fields = obj.read_typetree()
        for path,fid,pid in pointers(fields):
            if fid or pid not in refs:
                continue
            r = refs[pid]
            if obj.type.value == 142 and len(path)==2 and path[0]=="m_PreloadTable":
                r["preload"] += 1
            elif obj.type.value == 82 and path==("m_audioClip",):
                r["source"] += 1
                r["loop"] += bool(fields["Loop"])
                r["awake"] += bool(fields["m_PlayOnAwake"])
            else:
                r["other"] += 1
    counts, pcm = Counter(),Counter()
    work = 0
    for pid,clip in clips.items():
        counts["inspected"] += 1
        reason = rejection(clip,refs[pid])
        if not reason:
            work += len(raw)
            require(work <= 1024*MIB,"scan_limit")
            seen = raw.count(struct.pack("<iq",0,pid),sf.header.data_offset)
            if seen != 1+refs[pid]["source"]:
                reason = "ambiguous_bytes"
        if reason:
            counts[reason] += 1
            continue
        estimate = round(clip["m_Length"]*clip["m_Frequency"])*clip["m_Channels"]*2
        counts["candidate"] += 1
        pcm["candidate"] += estimate
        if estimate >= MIB:
            counts["candidate_at_least_1_MiB"] += 1
            pcm["candidate_at_least_1_MiB"] += estimate
    return counts,pcm


def linked(path):
    status = path.lstat()
    return stat.S_ISLNK(status.st_mode) or bool(getattr(status,"st_file_attributes",0) & 1024)


def census(arguments):
    packages = Counter(checked=0)
    clips = Counter(inspected=0,candidate=0,candidate_at_least_1_MiB=0)
    estimate = Counter(candidate=0,candidate_at_least_1_MiB=0)
    seen = set()
    stack = [Path(os.path.abspath(p)) for p in arguments]
    while stack:
        path = stack.pop()
        try:
            require(not any(linked(x) for x in (path,*path.parents)), "link")
            info = path.stat()
            identity = info.st_dev,info.st_ino
            if identity in seen:
                continue
            seen.add(identity)
            if stat.S_ISDIR(info.st_mode):
                stack.extend(path.iterdir())
                continue
            if path.suffix.lower() != ".rfc" or not stat.S_ISREG(info.st_mode):
                continue
            require(not any(p.suffix.lower()==".patch" for p in path.parent.iterdir()),"patch")
            with path.open("rb") as f:
                counts,sizes = analyze(f,info.st_size)
            after = path.stat()
            require((after.st_ino,after.st_size,after.st_mtime_ns)==(info.st_ino,info.st_size,info.st_mtime_ns))
            clips.update(counts)
            estimate.update(sizes)
            packages["checked"] += 1
        except Skip as exc:
            packages[exc.args[0]] += 1
        except Exception:
            packages["unreadable_or_invalid"] += 1
        finally:
            if path.suffix.lower()==".rfc":
                gc.collect()
    return dict(inputs=packages,clips=clips,nominal_pcm16_bytes=estimate,
                scope="Static references only. No runtime compatibility or memory savings inferred.")


if __name__=="__main__":
    report={"error":"provide trusted local RFC files or directories"}
    if sys.argv[1:]:
        try:
            with open(os.devnull,"w") as sink, redirect_stdout(sink), redirect_stderr(sink):
                import UnityPy, lz4.block
                report=census(sys.argv[1:])
        except ImportError:
            report={"error":"requires UnityPy and lz4"}
        except Exception:
            report={"error":"scan aborted"}
    print(json.dumps(report,sort_keys=True))
    sys.exit(int("error" in report))
