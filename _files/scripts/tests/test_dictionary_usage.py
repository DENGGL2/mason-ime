from pathlib import Path
import sys
import tempfile
import unittest
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import dictionary_usage as usage
import dictionary_updater as updater


class UsageTests(unittest.TestCase):
    def fixture(self):
        root=Path(tempfile.mkdtemp(prefix='mason-dictionary-usage-'))
        (root/'default.custom.yaml').write_text('patch:\n  schema_list:\n    - schema: rime_frost\n',encoding='utf-8')
        (root/'rime_frost.schema.yaml').write_text('schema:\n  schema_id: rime_frost\ntranslator:\n  dictionary: rime_frost\n',encoding='utf-8')
        (root/'rime_frost.dict.yaml').write_text('---\nname: rime_frost\n...\n',encoding='utf-8')
        return root.resolve()

    def test_unused_files_are_not_restored_by_an_update(self):
        root=self.fixture()
        self.assertEqual(usage.unused_legacy(root),usage.LEGACY)
        value=updater._hash(root/'rime_frost.dict.yaml')
        state={'file_hashes':{'rime_frost.dict.yaml':value,'luna_pinyin.dict.yaml':'unused'}}
        self.assertTrue(updater._current_matches(root,state,usage.unused_legacy(root)))

    def test_referenced_legacy_dictionary_is_kept(self):
        root=self.fixture()
        (root/'rime_frost.dict.yaml').write_text('---\nname: rime_frost\nimport_tables:\n  - luna_pinyin\n...\n',encoding='utf-8')
        (root/'luna_pinyin.dict.yaml').write_text('---\nname: luna_pinyin\n...\n',encoding='utf-8')
        self.assertEqual(usage.unused_legacy(root),usage.LEGACY-{'luna_pinyin.dict.yaml'})
        (root/'default.custom.yaml').write_text('patch:\n  schema_list:\n    - schema: an_unknown_scheme\n',encoding='utf-8')
        self.assertEqual(usage.unused_legacy(root),frozenset())


if __name__=='__main__':unittest.main()
