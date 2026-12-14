"""Synthetic checks. No local bundles, Unity installation or third-party imports."""
import io
import struct
import sys
import unittest
from collections import Counter
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0,str(Path(__file__).resolve().parent))
import inspect_audio as audit


class Eligibility(unittest.TestCase):
    clip = dict(m_LoadType=0,m_PreloadAudioData=True,m_LoadInBackground=False,
                m_CompressionFormat=1,m_IsTrackerFormat=False,m_Ambisonic=False,m_Channels=2)

    def test_reference_rules(self):
        refs = Counter(preload=1,source=2)
        self.assertIsNone(audit.rejection(self.clip,refs))
        for key,value in (("source",0),("preload",0),("preload",2),("loop",1),("awake",1),("other",1)):
            changed = refs.copy()
            changed[key] = value
            self.assertIsNotNone(audit.rejection(self.clip,changed))

    def test_clip_settings(self):
        for key,value in (("m_LoadType",1),("m_LoadType",2),("m_PreloadAudioData",False),
                          ("m_LoadInBackground",True),("m_Channels",6),("m_Ambisonic",True),
                          ("m_IsTrackerFormat",True),("m_CompressionFormat",99)):
            self.assertEqual(audit.rejection(dict(self.clip,**{key:value}),Counter(source=1,preload=1)),
                             "settings")

    def test_nested_reference(self):
        obj={"custom":[{"m_FileID":0,"m_PathID":7},{"m_FileID":1,"m_PathID":7}]}
        self.assertEqual(list(audit.pointers(obj)),[(("custom",0),0,7),(("custom",1),1,7)])

    def test_malformed(self):
        for size,mode,actual in ((2,0,1),(1,1,5),(1,7,1)):
            with self.assertRaises((audit.Skip,struct.error)):
                audit.block(bytes(actual),size,mode)
        head=b"UnityFS\0"+struct.pack(">I",8)+b"engine\0"+"2020.3.1f1".encode()+b"\0"
        data=head+struct.pack(">QIII",len(head)+20,65537,80,64)
        for buf,limit in [(b"",0),(b"bad\0",4),(data,len(data)),(data,audit.MAX_FILE+1)]:
            with self.assertRaises(audit.Skip):
                audit.metadata(io.BytesIO(buf),limit)


if __name__=="__main__":
    unittest.main()
