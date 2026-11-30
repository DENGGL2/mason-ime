"""Exports only private fixtures. Test directories are retained, never deleted."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import dictionary_exporter as exporter


class ExportTests(unittest.TestCase):
    def fixture(self):
        work=Path(tempfile.mkdtemp(prefix='mason-export-proof-'))
        user=work/'安装'/'用户数据';user.mkdir(parents=True)
        out=work/'导出';out.mkdir()
        for name,content in {'rime_frost.userdb/CURRENT':b'MANIFEST-000001\n',
                             'rime_frost.userdb/LOCK':b'',
                             'rime_frost.userdb/MANIFEST-000001':b'private manifest',
                             'rime_frost.userdb/000007.log':b'private WAL',
                             'luna_pinyin.userdb/000008.ldb':b'legacy personal dictionary',
                             'mason-learning.tsv':'v1\tshh\t时候\t2\n'.encode(),
                             'rime_frost.custom.yaml':b'patch:\n  mason_correction/enabled: false\n  mason_learning/flexible: true\n  mason_learning/autonomous: true\n  mason_input/emoji: false\n  mason_cloud/enabled: true\n',
                             'custom_phrase.txt':'我的短语\twdduanyu\t1\n'.encode(),
                             'weasel.custom.yaml':b'patch:\n',
                             'rime_frost.dict.yaml':b'public dictionary',
                             'lua/test.lua':b'not a dictionary',
                             'build/test.bin':b'cache'}.items():
            path=user/name;path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(content)
        return user,out

    def run_export(self,user,out):
        events=[]
        result=exporter.export_dictionary(user,out,'private-engine',
            stop_fn=lambda _:events.append('stop'),start_fn=lambda _:events.append('start'),
            suspend_fn=lambda _:events.append('suspend'),resume_fn=lambda _:events.append('resume'))
        self.assertEqual(events,['suspend','stop','start','resume'])
        return result

    def test_snapshot_preserves_every_personal_file_and_never_overwrites(self):
        user,out=self.fixture()
        originals={path.relative_to(user):path.read_bytes() for path in user.rglob('*') if path.is_file()}
        first=Path(self.run_export(user,out)['path'])
        self.assertEqual(first.name,'用户数据')
        exported={path.relative_to(first):path.read_bytes() for path in first.rglob('*') if path.is_file()}
        expected={path:data for path,data in originals.items()
                  if '.userdb/' in path.as_posix() or path.name in ('mason-learning.tsv','custom_phrase.txt')}
        self.assertEqual(exported.pop(Path(exporter.FORGOTTEN_NAME))[:3],b'v1\t')
        exported.pop(Path(exporter.correction_settings.PORTABLE_NAME))
        self.assertEqual(exported,expected)
        self.assertEqual(exporter.correction_settings.load_portable(first),
                         dict(correction_enabled=False, learning_flexible=True,
                              learning_autonomous=True, emoji_enabled=False))
        second=Path(self.run_export(user,out)['path'])
        self.assertNotEqual(first,second)
        self.assertTrue(second.name.startswith('用户数据-'))
        self.assertEqual({path.relative_to(user):path.read_bytes() for path in user.rglob('*') if path.is_file()},originals)

    def test_copy_error_restores_service_and_marks_incomplete_copy(self):
        user,out=self.fixture()
        events=[]
        with mock.patch.object(exporter.shutil,'copy2',side_effect=OSError('private copy failure')):
            with self.assertRaises(OSError):
                exporter.export_dictionary(user,out,'private-engine',
                    stop_fn=lambda _:events.append('stop'),start_fn=lambda _:events.append('start'),
                    suspend_fn=lambda _:events.append('suspend'),resume_fn=lambda _:events.append('resume'))
        self.assertEqual(events,['suspend','stop','start','resume'])
        self.assertFalse((out/'用户数据').exists())
        self.assertEqual(len(list(out.glob('[[]可删除]用户数据-导出未完成-*'))),1)

    def test_rejects_an_export_inside_live_data(self):
        user,_=self.fixture()
        with self.assertRaises(RuntimeError):
            exporter.export_dictionary(user,user,'private-engine')


if __name__=='__main__':unittest.main()
