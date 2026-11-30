"""Exercise post-commit backspace learning with a private Rime text session."""
import argparse
import ctypes
import json
from pathlib import Path
import re
import subprocess
import sys

from rime_runtime import Rime, fixture
from verify_learning import controlled_fixture, choose_text

SOURCE = Path(__file__).resolve().parents[3]
PROGRAM = Path(r'D:\Program Files (x86)\Mason\程序')


def check(value, message):
    if not value:
        raise AssertionError(message)


def counts(user, code, text):
    path = user / 'mason-learning.tsv'
    if not path.exists():
        return 0
    total = 0
    for line in path.read_text(encoding='utf-8').splitlines():
        fields = line.split('\t')
        if len(fields) >= 6 and fields[1].startswith('rime_frost:') and fields[2:4] == [code, text]:
            total += -1 if fields[0] == 'v2' else 1
    return total


def enable(user, enabled=True):
    schema = user / 'build/rime_frost.schema.yaml'
    text = schema.read_text(encoding='utf-8')
    if re.search(r'(?m)^mason_learning:', text):
        text = re.sub(r'(?m)^mason_learning:\s*\n',
                      'mason_learning:\n  autonomous: ' + str(enabled).lower() + '\n', text)
    else:
        text += '\nmason_learning:\n  flexible: false\n  autonomous: ' + str(enabled).lower() + '\n'
    text = re.sub(r'(?m)^  flexible: (?:true|false)[ \t]*$', '  flexible: false', text)
    schema.write_text(text, encoding='utf-8')


def automatic(rime, code, text):
    context = rime.type(code)
    check(context['candidates'][0]['text'] == text, 'Unexpected first candidate for ' + code)
    rime.key(' ')
    check(rime.commit() == text, 'Automatic commit failed.')


def backspace(rime, count=1):
    for _ in range(count):
        check(not rime.key(0xff08), 'Empty-composition backspace was swallowed.')


def replacement(rime, code, text):
    rime.type(code)
    check(choose_text(rime, text) == text, 'Replacement commit failed.')


def controlled(user, enabled=True, flexible=False):
    controlled_fixture(user, False)
    enable(user, enabled)
    (user / 'lua/learning_proof.lua').write_text('''
local M = {}
local words = {youwu={'有无','有误'}, wu={'无','误'}, keyima={'可以吗','可以嘛'},
  ma={'吗','嘛'}, xingma={'行吗','行嘛'}, shihou={'时候','时侯'}, hou={'候','侯'}, qian={'钱'},
  mingtiankeyma={'明天可以吗'}, shiuo={'时候'}}
local spells = {youwu='you wu', keyima='ke yi ma', xingma='xing ma', shihou='shi hou'}
function M.func(input, segment, env)
  for i,text in ipairs(words[input] or {}) do
    local cand=Candidate('table',segment.start,segment._end,text,'')
    cand.preedit,cand.quality=spells[input] or input,1.2-i*.01;yield(cand)
  end
end
return M
''', encoding='utf-8')
    (user / 'lua/auto_proof.lua').write_text('''
local base=require('mason_preedit')
local M={func=base.func,fini=base.fini}
function M.init(env)
  base.init(env)
  env.autonomous_clock=function() return tonumber(env.engine.context:get_property('proof_clock')) or 0 end
end
return M
''', encoding='utf-8')
    schema = user / 'build/rime_frost.schema.yaml'
    schema.write_text(schema.read_text(encoding='utf-8').replace(
        'lua_processor@*mason_preedit', 'lua_processor@*auto_proof'), encoding='utf-8')
    if flexible:
        schema.write_text(schema.read_text(encoding='utf-8').replace('flexible: false', 'flexible: true'), encoding='utf-8')
        translator = user / 'lua/learning_proof.lua'
        translator.write_text(translator.read_text(encoding='utf-8').replace("keyima={'可以吗','可以嘛'}", "keyima={'可以吗'}"), encoding='utf-8')
    rime = Rime(PROGRAM, user)
    try:
        if not enabled:
            automatic(rime, 'youwu', '有无'); backspace(rime); replacement(rime, 'wu', '误')
            check(counts(user, 'youwu', '有误') == 0, 'Disabled feature still learned.')
            return {'disabled_keeps_existing_learning': True}
        if flexible:
            for index in range(7):
                rime.type('keyima'); check(choose_text(rime, '可以吗') == '可以吗', 'Flexible original failed.')
                backspace(rime); replacement(rime, 'ma', '嘛')
                context = rime.type('keyima')
                if index == 1:
                    check(context['candidates'][0]['text'] == '可以吗', 'Flexible mode incorrectly forced two-choice pinning.')
                    check(any(c['text'] == '可以嘛' for c in context['candidates']), 'New phrase never entered flexible menu.')
                rime.clear()
            check(context['candidates'][0]['text'] == '可以嘛', 'Frequency did not promote the new whole phrase.')
            return {'new_phrase_available_with_flexible_learning': True, 'frequency_promotes_without_fixed_pin': True}
        for index in range(2):
            automatic(rime, 'youwu', '有无'); backspace(rime); replacement(rime, 'wu', '误')
            check(counts(user, 'youwu', '有误') == index + 1, 'Full-code correction was not counted once.')
            check(counts(user, 'youwu', '有无') == 0, 'Automatic wrong candidate was learned.')
        check(rime.type('youwu')['candidates'][0]['text'] == '有误', 'Two corrections were not pinned.')
        rime.clear()
        for index in range(2):
            rime.type('keyima'); check(choose_text(rime, '可以吗') == '可以吗', 'Original choice failed.')
            backspace(rime); replacement(rime, 'ma', '嘛')
            check(counts(user, 'keyima', '可以吗') == 0, 'Retracted original choice stayed learned.')
            check(counts(user, 'keyima', '可以嘛') == index + 1, 'Three-character correction failed.')
        automatic(rime, 'xingma', '行吗'); backspace(rime); replacement(rime, 'ma', '嘛')
        backspace(rime); replacement(rime, 'ma', '吗')
        check(counts(user, 'xingma', '行嘛') == 0 and counts(user, 'xingma', '行吗') == 1,
              'Repeated editing of one word was counted more than once.')
        for action in ('arrow', 'ctrl', 'past_commit', 'expired'):
            automatic(rime, 'shihou', '时候')
            if action == 'arrow': rime.key(0xff51); backspace(rime)
            elif action == 'ctrl': rime.key(0xff08, 4)
            elif action == 'past_commit': backspace(rime, 3)
            elif action == 'expired':
                rime.lib.RimeSetProperty.argtypes = [ctypes.c_size_t, ctypes.c_char_p, ctypes.c_char_p]
                rime.lib.RimeSetProperty(rime.session, b'proof_clock', b'100')
                backspace(rime)
            replacement(rime, 'hou', '侯')
            check(counts(user, 'shihou', '时侯') == 0,
                  'Ambiguous operation was incorrectly learned: ' + action)
            if action == 'expired': rime.lib.RimeSetProperty(rime.session, b'proof_clock', b'0')
        automatic(rime, 'mingtiankeyma', '明天可以吗')
        backspace(rime, 3)
        replacement(rime, 'qian', '钱')
        check(counts(user, 'mingtiankeyma', '明天钱') == 1, 'Different-length, different-reading replacement was lost.')
        context = rime.type('mingtiankeyma')
        check(context['candidates'][0]['text'] == '明天可以吗' and
              any(item['text'] == '明天钱' for item in context['candidates']),
              'One correction should be available without being forced first.')
        rime.clear()
        automatic(rime, 'shiuo', '时候')
        backspace(rime, 2)
        replacement(rime, 'youwu', '有误')
        check(counts(user, 'shiuo', '有误') == 1, 'Whole-word correction did not keep the original mistyped code.')
        context = rime.type('shiuo')
        check(any(item['text'] == '有误' for item in context['candidates']), 'Learned spelling did not match its exact raw code.')
        return {'empty_backspace_not_eaten': True, 'whole_code_two_corrections_pin': True,
                'three_character_suffix_and_retraction': True, 'one_edit_chain_one_count': True,
                'cancellation_and_timeout_keep_boundaries': True, 'three_backspaces_and_different_length': True,
                'whole_word_and_mistyped_code': True, 'first_correction_is_available': True}
    finally:
        rime.close()


def real(user):
    fixture(user, PROGRAM.parent, SOURCE)
    enable(user)
    (user / 'rime.lua').write_text('cloud_pinyin_processor=function() return 2 end\ncloud_pinyin_translator=function() end\n', encoding='utf-8')
    rime = Rime(PROGRAM, user)
    result = {}
    try:
        for code, wrong, tail_code, tail, correct in (
                ('youwu', '有无', 'wu', '误', '有误'),
                ('keyima', '可以吗', 'ma', '嘛', '可以嘛')):
            for index in range(2):
                rime.type(code); check(choose_text(rime, wrong) == wrong, 'Actual original phrase missing.')
                backspace(rime); replacement(rime, tail_code, tail)
                check(counts(user, code, correct) == index + 1,
                      'Actual dictionary suffix correction failed: ' + code + '\n' +
                      (user / 'mason-learning.tsv').read_text(encoding='utf-8'))
                check(counts(user, code, wrong) == 0, 'Actual wrong choice was not retracted.')
            context = rime.type(code)
            check(context['candidates'][0]['text'] == correct, 'Actual learned phrase was not first.')
            check('\u2063' not in context['preedit'], 'Valid pinyin was marked as a typo.')
            result[code] = {'first': correct, 'corrections': 2, 'preedit': context['preedit']}
            rime.clear()
        rime.type('nigapsuwo')
        check(choose_text(rime, '你告诉我') == '你告诉我', 'Original mistyped pinyin was not accepted.')
        backspace(rime)
        replacement(rime, 'women', '我们')
        check(counts(user, 'nigapsuwo', '你告诉我们') == 1, 'Actual typo was not associated with the edited phrase.')
        context = rime.type('nigapsuwo')
        check(any(candidate['text'] == '你告诉我们' for candidate in context['candidates']),
              'Actual first-observation typo candidate is missing.')
        result['retains_original_mistyped_code'] = True
        return result
    finally:
        rime.close()


def restart(user):
    rime = Rime(PROGRAM, user)
    try:
        check(rime.type('youwu')['candidates'][0]['text'] == '有误', 'Learning did not survive restart.')
        rime.clear()
        check(rime.type('keyima')['candidates'][0]['text'] == '可以嘛', 'Retraction did not survive restart.')
        return {'positive_and_retraction_records_survive_restart': True}
    finally:
        rime.close()


def main():
    global PROGRAM
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    parser.add_argument('--program', default=str(PROGRAM))
    parser.add_argument('--case', choices=('controlled', 'disabled', 'flexible', 'real', 'restart'))
    args = parser.parse_args(); PROGRAM = Path(args.program)
    root = Path(args.output)
    if args.case:
        functions = {'controlled': lambda: controlled(root / 'controlled'),
                     'disabled': lambda: controlled(root / 'disabled', False),
                     'flexible': lambda: controlled(root / 'flexible', True, True),
                     'real': lambda: real(root / 'real'), 'restart': lambda: restart(root / 'real')}
        print(json.dumps(functions[args.case](), ensure_ascii=False)); return
    check(not root.exists(), 'Choose a new proof directory; existing files are preserved.')
    root.mkdir(parents=True)
    result = {}
    for case in ('controlled', 'disabled', 'flexible', 'real', 'restart'):
        child = subprocess.run([sys.executable, '-X', 'utf8', '-B', str(Path(__file__)),
                                '--output', str(root), '--program', str(PROGRAM), '--case', case],
                               capture_output=True, text=True, encoding='utf-8')
        (root / (case + '-stderr.txt')).write_text(child.stderr, encoding='utf-8')
        if child.returncode: raise RuntimeError(case + ': ' + child.stdout + '\n' + child.stderr)
        result[case] = json.loads(child.stdout)
    (root / 'result.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
