"""Read-only, version-bounded UnityFS inventory. Writes private, line-delimited JSON outside the library."""
import argparse
from collections import Counter
import concurrent.futures
from contextlib import redirect_stdout, redirect_stderr
import gc
import hashlib
import io
import json
import lzma
import mmap
import os
from pathlib import Path
import stat
import struct
import tempfile
import time

M = 1 << 20
KINDS = {28: 'Texture2D', 83: 'AudioClip', 43: 'Mesh', 74: 'AnimationClip', 48: 'Shader', 84: 'RenderTexture'}
VERSION = 1


def check(ok):
    if not ok:
        raise ValueError('invalid bounds or unsupported layout')


def get(f, fmt):
    return struct.unpack(fmt, f.read(struct.calcsize(fmt)))


def cstr(f):
    s = bytearray()
    for _ in range(1024):
        b = f.read(1)
        if b == b'\0':
            return s.decode('utf-8')
        check(b)
        s += b
    raise ValueError('string')


def inflate(f, out, raw, stored, mode):
    check(0 < raw <= 4*1024*M and 0 < stored <= 2*1024*M)
    start = out.tell()
    if mode in (2, 3):
        import lz4.block
        check(max(raw, stored) <= 64*M)
        out.write(lz4.block.decompress(f.read(stored), uncompressed_size=raw))
    elif mode == 0:
        check(stored == raw)
        while stored:
            data = f.read(min(stored, M))
            check(data)
            stored -= len(data)
            out.write(data)
    elif mode == 1:
        prop, size = get(f, '<BI')
        check(prop < 225 and 4096 <= size <= 128*M)
        params = dict(id=lzma.FILTER_LZMA1, dict_size=size, lc=prop%9, lp=prop//9%5, pb=prop//45)
        decoder = lzma.LZMADecompressor(format=lzma.FORMAT_RAW, filters=[params])
        stored -= 5
        while not decoder.eof and (stored or not decoder.needs_input):
            data = f.read(min(M, stored)) if decoder.needs_input else b''
            check(not decoder.needs_input or data)
            stored -= len(data)
            buf = decoder.decompress(data, max_length=2*M)
            check(out.tell()-start + len(buf) <= raw)
            out.write(buf)
            check(data or buf or decoder.needs_input or decoder.eof)
        check(not stored and not decoder.unused_data)
    else:
        raise ValueError('codec')
    check(out.tell()-start == raw)


def unpack(f, out, length):
    check(cstr(f) == 'UnityFS')
    version, = get(f, '>I')
    check(version in (6, 7, 8))
    cstr(f)
    build = cstr(f)
    total, packed, plain, flags = get(f, '>QIII')
    check(total == length and 0 < packed <= 4*M and 20 <= plain <= 4*M and flags & 64)
    pos = (f.tell()+15)&~15 if version >= 7 else f.tell()
    tail = bool(flags & 128)
    f.seek(length-packed if tail else pos)
    table = io.BytesIO()
    inflate(f, table, plain, packed, flags & 63)
    table.seek(16)
    count, = get(table, '>I')
    check(0 < count <= 100000)
    blocks = [get(table, '>IIH') for _ in range(count)]
    size = sum(x[0] for x in blocks)
    check(0 < size <= 4096*M)
    n, = get(table, '>I')
    check(0 < n <= 10000)
    entries = {}
    end = 0
    for _ in range(n):
        begin, span, tag = get(table, '>QQI')
        name = cstr(table)
        check(begin >= end and begin + span <= size and name not in entries)
        entries[name] = (begin, span, tag)
        end = begin + span
    check(table.tell() == plain)
    pos += 0 if tail else packed
    if flags & 512:
        pos = (pos+15)&~15
    check(pos + sum(x[1] for x in blocks) == length-(packed if tail else 0))
    f.seek(pos)
    for raw, stored, mode in blocks:
        inflate(f, out, raw, stored, mode & 63)
    return entries, build, size, sorted(set(x[2] & 63 for x in blocks))


def external(meta, entries, data, raw, kind, version):
    # Address normalization only. Include all settings, names, resource bytes
    # and any trailing fields. Never infer equality from a name or size.
    if kind == 83:
        res = meta.get('m_Resource', {})
        path, pos, size = (res.get(k) for k in ('m_Source','m_Offset','m_Size'))
    else:
        res = meta.get('m_StreamData', {})
        path, pos, size = (res.get(k) for k in ('path','offset','size'))
    if not size:
        return raw, b''
    check(path and path.startswith('archive:/'))
    off, span, tag = entries[path.rsplit('/', 1)[-1]]
    check(not tag and 0 <= pos < pos+size <= span)
    encoded = path.encode('utf8')
    field = struct.pack('<I', len(encoded)) + encoded
    field += b'\0' * (-len(field) % 4)
    seq = field + struct.pack('<QQ',pos,size) if kind == 83 else (
        struct.pack('<QI' if version >= 22 else '<II',pos,size) + field)
    check(raw.count(seq) == 1)
    return raw.replace(seq, b'\0RESOURCE\0', 1), data[off+pos:off+pos+size]


def collect(data, entries):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    totals, durations, issues = Counter(), Counter(), Counter()
    rows = []
    cabinets = 0
    for label,(start,length,tag) in entries.items():
        if not tag & 4:
            continue
        cabinets += 1
        buf = data[start:start+length]
        check(length >= 48 and buf[16] == 0 and struct.unpack_from('>I',buf,8)[0] in (17, 22))
        sf = SerializedFile(EndianBinaryReader(buf), name=label)
        check(sf.header.file_size == length and len(sf.objects) <= 1000000)
        end = sf.header.data_offset
        for obj in sorted(sf.objects.values(),key=lambda o:o.byte_start):
            off, size, kind = obj.byte_start, obj.byte_size, obj.type.value
            check(end <= off and off + size <= length)
            end = off + size
            if kind not in KINDS:
                totals['otherObjectBytes'] += size
                totals['otherObjects'] += 1
                continue
            before = time.perf_counter_ns()
            raw = buf[off:end]
            extra, readable, key, pcm = b'', None, None, 0
            try:
                check(sf._enable_type_tree and obj.serialized_type.node is not None)
                if kind in (28,43,83):
                    check(size <= 128*M)
                    meta = obj.read_typetree()
                    if kind in (28,43):
                        readable = bool(meta['m_IsReadable'])
                    else:
                        pcm = round(meta['m_Length']*meta['m_Frequency']*meta['m_Channels']*2)
                        check(0 <= pcm <= 128*1024*M)
                    raw, extra = external(meta, entries, data, bytes(raw), kind, sf.header.version)
                h = hashlib.sha256(struct.pack('<IIQ',kind,sf.header.version,len(raw)))
                h.update(obj.serialized_type.old_type_hash)
                h.update(raw)
                h.update(extra)
                key = h.hexdigest()
            except Exception as exc:
                issues[KINDS[kind]+'_'+type(exc).__name__] += 1
            rows.append([KINDS[kind], size, len(extra), readable, key, pcm])
            durations[KINDS[kind]] += time.perf_counter_ns()-before
    check(cabinets)
    return dict(rows=rows, other=totals, scanNs=durations, issues=issues, cabinets=cabinets)


def scan(job):
    path, folder = job
    start = time.perf_counter()
    result = dict(version=VERSION, suffix=path.suffix.lower())
    try:
        with path.open('rb') as reader, tempfile.TemporaryFile(dir=folder) as scratch:
            info = os.fstat(reader.fileno())
            result['sourceBytes'] = info.st_size
            result['source'] = hashlib.file_digest(reader, 'sha256').hexdigest()
            reader.seek(0)
            entries, build, size, modes = unpack(reader, scratch, info.st_size)
            result.update(decoded=size, build=build, codecs=modes)
            result['decodeMs'] = round((time.perf_counter()-start)*1000, 2)
            scratch.flush()
            mapped = mmap.mmap(scratch.fileno(), 0, access=mmap.ACCESS_READ)
            try:
                with redirect_stderr(io.StringIO()), redirect_stdout(io.StringIO()):
                    result.update(collect(memoryview(mapped), entries))
            finally:
                gc.collect()
                try:
                    mapped.close()
                except BufferError:
                    pass
            after = os.fstat(reader.fileno())
            check(info.st_mtime_ns == after.st_mtime_ns and info.st_size == after.st_size)
    except Exception as exc:
        result.pop('rows', None)
        result['error'] = type(exc).__name__
    result['totalMs'] = round((time.perf_counter()-start)*1000,2)
    gc.collect()
    return result


def linked(path):
    return path.is_symlink() or bool(getattr(path.lstat(),'st_file_attributes',0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def files(root):
    for base,dirs,names in os.walk(root):
        dirs[:] = sorted(d for d in dirs if not linked(Path(base)/d))
        for name in sorted(names):
            p = Path(base)/name
            if p.suffix.lower() in ('.rfc','.rfl') and not linked(p):
                yield p


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('library', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--workers',type=int,choices=range(1,7),default=2)
    parser.add_argument('--only',choices=['rfc','rfl'])
    parser.add_argument('--limit',type=int)
    args = parser.parse_args()
    root = args.library.resolve(strict=True)
    out = args.output.resolve()
    check(root.is_dir() and not out.is_relative_to(root) and not out.exists())
    check(args.limit is None or args.limit > 0)
    import UnityPy, lz4.block  # Fail before creating output if local dependencies are absent.
    targets = [p for p in files(root) if not args.only or p.suffix.lower()=='.'+args.only]
    targets.sort(key=lambda p:(p.suffix.lower(),-p.stat().st_size))
    if args.limit:
        targets = targets[:args.limit]
    with out.open('x',encoding='utf8') as writer, concurrent.futures.ProcessPoolExecutor(args.workers) as pool:
        futures = [pool.submit(scan,(p,out.parent)) for p in targets]
        for n,f in enumerate(concurrent.futures.as_completed(futures),1):
            row=f.result()
            print(json.dumps(row, separators=(',',':')), file=writer,flush=True)
            if n % 25 == 0 or n==len(targets):
                print(n,'/',len(targets),flush=True)


if __name__ == '__main__':
    main()
