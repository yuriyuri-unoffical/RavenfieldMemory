"""Offline fixture tests for block bounds and canonical resource references."""
import io
import lzma
import struct
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from scan import external, inflate, unpack


class ScanTests(unittest.TestCase):
    def test_lzma_bounded(self):
        cfg = dict(id=lzma.FILTER_LZMA1, dict_size=1<<20, lc=3, lp=0, pb=2)
        plain = b'fixture' * 1000000
        packed = struct.pack('<BI',93,1<<20)+lzma.compress(plain,format=lzma.FORMAT_RAW,filters=[cfg])
        out = io.BytesIO()
        inflate(io.BytesIO(packed),out,len(plain),len(packed),1)
        self.assertEqual(plain,out.getvalue())
        for size in (len(plain)-1, len(plain)+1):
            with self.assertRaises(ValueError):
                inflate(io.BytesIO(packed),io.BytesIO(),size,len(packed),1)

    def test_bundle_directory(self):
        payload = b'example'
        table = bytes(16)+struct.pack('>IIIHIQQI',1,7,7,0,1,0,7,4)+b'fixture\0'
        header = b'UnityFS\0'+struct.pack('>I',7)+b'5.x\0fixture\0'
        pos = (len(header)+20+15)&~15
        n = pos+len(table)+len(payload)
        data = (header+struct.pack('>QIII',n,len(table),len(table),64)).ljust(pos,b'\0')+table+payload
        out = io.BytesIO()
        self.assertEqual(unpack(io.BytesIO(data),out,n)[0],{'fixture':(0,7,4)})
        self.assertEqual(out.getvalue(),payload)
        with self.assertRaises(ValueError):
            unpack(io.BytesIO(data[:-1]),io.BytesIO(),n-1)
        with self.assertRaises(ValueError):
            unpack(io.BytesIO(data[:-1]),io.BytesIO(),n)

    def test_storage_normalization(self):
        def candidate(path, offset, data, kind, old=False):
            name = 'archive:/CAB/'+path
            field = struct.pack('<I',len(name))+name.encode()
            field += bytes(-len(field) % 4)
            if kind == 83:
                meta = dict(m_Resource=dict(m_Source=name,m_Offset=offset,m_Size=4))
                seq = field+struct.pack('<QQ',offset,4)
            else:
                meta = dict(m_StreamData=dict(path=name,offset=offset,size=4))
                seq = struct.pack('<II' if old else '<QI',offset,4)+field
            return external(meta,{path:(0,len(data),0)},data,b'settings'+seq+b'tail',kind,17 if old else 22)
        for kind in (28,43,83):
            first = candidate('a',0,b'abcd',kind)
            second = candidate('bb',1,b'Xabcd',kind)
            self.assertEqual(first,second)
            if kind != 83:
                self.assertEqual(first,candidate('a',0,b'abcd',kind,True))
            self.assertNotEqual(first,candidate('a',0,b'abce',kind))
            self.assertEqual(second[0],b'settings\0RESOURCE\0tail')
            with self.assertRaises(ValueError):
                candidate('b',1,b'abcd',kind)


if __name__ == '__main__':
    unittest.main()
