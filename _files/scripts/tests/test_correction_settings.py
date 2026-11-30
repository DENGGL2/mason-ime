import unittest
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import correction_settings as settings


class CorrectionSettingsTests(unittest.TestCase):
    def test_both_modes_round_trip_and_preserve_user_patches(self):
        original = 'patch:\n  switches/@1/reset: 0\n  speller/algebra/+:\n    - fuzz/en/eng/\n  engine/filters/@next: lua_filter@*mason_candidates\n'
        for enabled in (True,False):
            for flexible in (True,False):
                for autonomous in (True,False):
                    config=dict(settings.DEFAULTS,correction_enabled=enabled,learning_flexible=flexible,learning_autonomous=autonomous)
                    merged=settings.build_yaml(original,config)
                    self.assertTrue(merged.startswith(original))
                    self.assertEqual(settings.load(merged),config)
                    self.assertEqual(settings.build_yaml(merged,config),merged)

    def test_legacy_config_migrates_without_changing_correction_choice(self):
        original='patch:\n# mason-correction-settings-begin\n  mason_correction/enabled: false\n# mason-correction-settings-end\n'
        values=settings.load(original)
        self.assertEqual(values,dict(settings.DEFAULTS,correction_enabled=False))
        merged=settings.build_yaml(original,values)
        self.assertEqual(merged.count(settings.BEGIN),1)
        self.assertIn('mason_correction/enabled: false',merged)
        self.assertIn('mason_learning/flexible: false',merged)
        self.assertIn('mason_learning/autonomous: false',merged)

    def test_rejects_ambiguous_config_and_wrong_boolean(self):
        for key in settings.KEYS.values():
            with self.assertRaises(ValueError):
                settings.build_yaml('patch:\n  '+key+': true\n  '+key+': false\n',{})
        with self.assertRaises(ValueError):
            settings.build_yaml('patch: {foo: 1}\n',{})
        with self.assertRaises(ValueError):
            settings.validate(dict(learning_flexible=1))

    def test_input_content_defaults_and_legacy_emoji_choice(self):
        self.assertFalse(settings.load('patch:\n')['cloud_enabled'])
        state='var:\n  option:\n    emoji: false\n'
        config=settings.load('patch:\n', state)
        self.assertFalse(config['emoji_enabled'])
        config['cloud_enabled']=True
        config['emoji_enabled']=True
        merged=settings.build_yaml('patch:\n  switches/@1/reset: 0\n',config)
        self.assertEqual(settings.load(merged,state),config)
        self.assertEqual(settings.build_yaml(merged,config),merged)
        for name in ('cloud_enabled','emoji_enabled'):
            with self.assertRaises(ValueError):
                settings.validate({name:'true'})

if __name__=='__main__':
    unittest.main()
