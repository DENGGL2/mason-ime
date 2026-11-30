"""Verify literal-u preedit/commit and preserve radical lookup in a private Rime session."""
import argparse
import json
from pathlib import Path
import re
from rime_runtime import Rime, fixture

SOURCE = Path(__file__).resolve().parents[3]
APP = Path(r'D:\Program Files (x86)\Mason')


def check(value, message):
    if not value: raise AssertionError(message)


def run(user, correction=True):
    fixture(user, APP, SOURCE)
    (user / 'rime.lua').write_text('cloud_pinyin_processor=function() return 2 end\ncloud_pinyin_translator=function() end\n', encoding='utf-8')
    if not correction:
        schema = user / 'build/rime_frost.schema.yaml'
        text = schema.read_text(encoding='utf-8')
        text = re.sub(r'(?m)^(mason_correction:\n  enabled:) true', r'\1 false', text)
        schema.write_text(text, encoding='utf-8')
    rime = Rime(APP / '程序', user)
    try:
        words = ('u', 'uu', 'ub', 'us', 'use', 'user', 'update', 'ubuntu', 'union', 'uname', 'uhello')
        for word in words:
            for key in (0xff0d, 0xff8d):
                rime.clear()
                typed = ''
                for letter in word:
                    typed += letter; rime.key(letter)
                    check(rime.context()['preedit'] == typed, 'Preedit dropped a letter: ' + typed)
                check(rime.key(key), 'Literal Enter was not handled.')
                check(rime.commit() == word, 'Literal commit omitted the prefix: ' + word)
        rime.clear(); context = rime.type('user')
        check(context['candidates'] and context['candidates'][0]['text'] == 'user',
              'Unmatched reverse lookup has no full literal candidate.')
        rime.key(' '); check(rime.commit() == 'user', 'Space literal fallback lost u.')
        for code in ('hello', 'nihao'):
            rime.clear(); rime.type(code); rime.key(0xff0d)
            check(rime.commit() == code, 'Non-u Enter behavior changed.')
        rime.clear(); context = rime.type('uriyue')
        index = next(i for i, candidate in enumerate(context['candidates']) if candidate['text'] == '明')
        check(rime.lib.RimeSelectCandidate(rime.session, index), 'Radical selection failed.')
        check(rime.commit() == '明', 'Radical lookup no longer commits the selected Han character.')
        history = user / 'mason-learning.tsv'
        check(not history.exists() or not history.read_text(encoding='utf-8').strip(),
              'Literal English was recorded as a Chinese word preference.')
        return dict(correction_enabled=correction, words=len(words), each_letter_preserved=True,
                    main_and_keypad_enter=True, literal_space=True, radical_lookup=True,
                    unrelated_enter_preserved=True, literal_not_learned=True)
    finally:
        rime.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(); parser.add_argument('--output', required=True)
    parser.add_argument('--correction-off', action='store_true'); args = parser.parse_args()
    result = run(Path(args.output), not args.correction_off)
    (Path(args.output) / 'literal-result.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(result, ensure_ascii=False))
