"""Synthetic checks for report.py. No game, Workshop files or parser required."""
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('census_report', Path(__file__).with_name('report.py'))
report = importlib.util.module_from_spec(spec)
spec.loader.exec_module(report)

A, B, FP = 'a' * 64, 'b' * 64, 'c' * 64


def package(source=A, ext='.rfc', rows=()):
    return dict(version=1, source=source, suffix=ext, sourceBytes=400, decoded=800,
                build='2020.3.49f1', codecs=[1], cabinets=1, rows=rows, other={}, issues={},
                totalMs=5.52, decodeMs=3.25, scanNs={'Mesh': 500000})


class ReportChecks(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.input = Path(folder.name) / 'private.jsonl'
        self.manifest = Path(folder.name) / 'staging.sha256'

    def write(self, *records):
        self.input.write_text(''.join(json.dumps(r)+'\n' for r in records), encoding='utf8')

    def test_multiple_installations_and_within_file_duplicates(self):
        first = package(rows=[['Mesh', 9, 11, True, FP, 0], ['Mesh', 11, 12, True, FP, 0]])
        second = package(B, rows=[['Mesh', 40, 60, False, FP, 0]])
        isolated = package(A, '.rfl', [['Mesh', 4, 4, True, FP, 0]])
        for batch in ((first, first, second, isolated), (isolated, second, first, first)):
            self.write(*batch)
            result = report.aggregate(self.input, expected_files=4)
            stats = result['rfc']['types']['Mesh']
            self.assertEqual(result['rfc']['repeatedFileDigests'], 1)
            self.assertEqual(stats['objects'], 5)
            self.assertEqual(stats['bytes'], 186)
            self.assertEqual(stats['withinFileExtraCopies'], 2)
            self.assertEqual(stats['crossFileGroups'], 1)
            self.assertEqual(stats['crossFileExtraCopies'], 2)
            self.assertEqual(stats['crossFileCandidateBytes'], 40)
            self.assertEqual(stats['readableOfKnownPct'], 80)
            self.assertEqual(stats['sumObjectScanMs'], 1.5)
            self.assertEqual(result['rfl']['types']['Mesh']['crossFileExtraCopies'], 0)

    def test_digest_multiplicity_path_duplicates_and_suffix(self):
        self.write(package(), package(), package(B), package(A, '.rfl'))
        self.manifest.write_text(A+'  first/same.rfc\n'+A.upper()+' *second/same.RFC\n', encoding='utf-8-sig')
        sel = report.aggregate(self.input, self.manifest, 2)
        self.assertEqual(sel['rfc']['files'], 2)
        self.assertEqual(sel['rfl']['files'], 0)
        self.assertNotIn(A, json.dumps(sel))
        self.assertNotIn('same.rfc', json.dumps(sel))
        with self.assertRaises(ValueError):
            report.aggregate(self.input, self.manifest, 3)
        for bad in (A+'  a.rfc\n'+A+'  b.rfc\n'+A+'  c.rfc', B+'  b.rfl',
                    B+'  root/X.rfc\n'+A+'  ROOT\\x.rfc', '', 'x'*64+'  file.rfc',
                    A+'  ../outside.rfc', A+'  ignored.exe'):
            self.manifest.write_text(bad, encoding='utf8')
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                report.aggregate(self.input, self.manifest)

    def test_partial_metadata_errors_and_ratios(self):
        rec = package(rows=[['Mesh', 25, 0, None, None, 0], ['Mesh', 10, 15, False, FP, 0],
                            ['AudioClip', 10, 40, None, FP, 32000]])
        rec.update(build='private/path', issues={'Mesh_KeyError': 1, 'private/path': 1})
        self.write(rec, dict(version=1, suffix='.rfc', error='private/path', totalMs=2.25))
        result = report.aggregate(self.input)
        group = result['rfc']
        mesh = group['types']['Mesh']
        self.assertEqual(group['fileCoveragePct'], 50)
        self.assertEqual(group['sumTotalMs'], 7.77)
        self.assertEqual(group['failed'], 1)
        self.assertEqual(mesh['targetBytesPct'], 50)
        self.assertEqual(mesh['fingerprintCoveragePct'], 50)
        self.assertEqual(mesh['readabilityCoveragePct'], 50)
        self.assertEqual(mesh['readableOfKnownPct'], 0)
        self.assertEqual(group['types']['AudioClip']['nominalPcm16Bytes'], 32000)
        self.assertIsNone(result['rfl']['types']['Texture2D']['readableOfKnownPct'])
        self.assertNotIn('private/path', json.dumps(result))

    def test_malformed_or_partial_input_fails_without_path(self):
        for data in ('{"source": "private', json.dumps(dict(package(), version=99)),
                     json.dumps(package(rows=[['Mesh', -1, 0, None, FP, 0]]))):
            self.input.write_text(data, encoding='utf8')
            out, err = StringIO(), StringIO()
            with redirect_stdout(out), redirect_stderr(err):
                rc = report.main([str(self.input)])
            self.assertEqual(rc, 1)
            self.assertEqual(out.getvalue(), '')
            self.assertNotIn('private', err.getvalue())
            self.assertIn('error', json.loads(err.getvalue()))


if __name__ == '__main__':
    unittest.main()
