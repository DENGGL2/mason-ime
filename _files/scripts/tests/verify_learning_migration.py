"""Export private learning data and compare candidate ranks in another Rime process."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys

from rime_runtime import Rime
from verify_learning import PROGRAM, controlled_fixture

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import correction_settings
from dictionary_exporter import export_dictionary
from learning_history import FORGOTTEN_NAME, HISTORY_NAME, learned_words
from settings_core import load_config, save_config


def order(user, program):
    engine = Rime(program, user)
    try:
        result = {}
        for code in ('shh', 'shid', 'abc'):
            result[code] = [item['text'] for item in engine.type(code)['candidates']]
            engine.clear()
        return result
    finally:
        engine.close()


def candidate_order(user, program):
    result = subprocess.run([sys.executable, '-X', 'utf8', '-B', __file__, '--user', str(user),
                             '--program', str(program), '--order'], check=True,
                            capture_output=True, text=True, encoding='utf-8')
    return json.loads(result.stdout)


def configure(user, flexible, emoji):
    config = dict(correction_settings.DEFAULTS, learning_flexible=flexible,
                  learning_autonomous=flexible, emoji_enabled=emoji, cloud_enabled=not flexible)
    path = user / 'rime_frost.custom.yaml'
    path.write_text(correction_settings.build_yaml('patch:\n', config), encoding='utf-8')
    schema = user / 'build/rime_frost.schema.yaml'
    with schema.open('a', encoding='utf-8') as file:
        file.write('\nmason_input:\n  emoji: ' + str(emoji).lower() + '\n')
    return config


def verify(root, program):
    user, target = root / 'original', root / 'target'
    controlled_fixture(user, True)
    controlled_fixture(target, False)
    expected_options = configure(user, True, False)
    configure(target, False, True)
    (user / HISTORY_NAME).write_bytes((
        'v3\trime_frost:0000\tshh\t备选030\tn\tshh\tselection\n' * 2
        + 'v3\trime_frost:0000\tshid\t备选030\tn\tshid\tautonomous\n' * 42
        + 'v3\trime_frost:0000\tabc\t备选030\tn\tabc\tselection\n' * 42
    ).encode('utf-8'))
    learned_words(user, 'selection', '备选030')
    # Relearn only the short sequence after deletion, leaving abc forgotten.
    with (user / HISTORY_NAME).open('ab') as file:
        file.write(('v3\trime_frost:0000\tshh\t备选030\tn\tshh\tselection\n' * 2).encode('utf-8'))
    before = candidate_order(user, program)
    assert before['shh'][0] == '默认词'
    assert before['shid'][0] == '备选030'
    assert before['abc'][0] == '默认词'
    assert candidate_order(target, program)['shid'][0] == '默认词'

    output = root / 'export'
    output.mkdir()
    folder = Path(export_dictionary(user, output, 'private engine',
        stop_fn=lambda _: None, start_fn=lambda _: None,
        suspend_fn=lambda _: None, resume_fn=lambda _: None)['path'])
    for name in (HISTORY_NAME, FORGOTTEN_NAME):
        assert (folder / name).read_bytes() == (user / name).read_bytes()
    for path in folder.iterdir():
        assert path.is_file()
        shutil.copy2(path, target / path.name)
    restored = load_config(str(target))
    assert all(restored[name] == expected_options[name] for name in correction_settings.PORTABLE_FIELDS)
    assert restored['cloud_enabled']
    assert candidate_order(target, program) == before

    restored['learning_flexible'] = False
    save_config(str(target), restored)
    assert not load_config(str(target))['learning_flexible']
    assert candidate_order(target, program)['shh'][0] == '备选030'


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--user', type=Path, required=True)
    parser.add_argument('--program', type=Path, default=PROGRAM)
    parser.add_argument('--order', action='store_true')
    args = parser.parse_args()
    if args.order:
        print(json.dumps(order(args.user, args.program), ensure_ascii=True))
    else:
        verify(args.user, args.program)
        print(json.dumps(dict(status='passed', separate_rime_process=True, ranks_equal=True,
                              deletion_retained=True, options_restored=True, settings_still_editable=True)))
