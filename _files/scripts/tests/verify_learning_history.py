"""Exercise both kinds of forgetting against a running, private Rime engine."""
import argparse
import json
from pathlib import Path
import sys

from rime_runtime import Rime
from verify_learning import PROGRAM, choose_text, controlled_fixture

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from dictionary_exporter import personal_items
from learning_history import FORGOTTEN_NAME, HISTORY_NAME, learned_mappings, learned_words


def verify(user, program):
    controlled_fixture(user, False)
    original = (
        'v1\trime_frost:0000\tshh\t常用词\tn\tshh\n' * 2
        + 'v3\trime_frost:0000\tshh\t常用词\tn\tshh\tautonomous\n'
        + 'v1\trime_frost:0000\tshid\t备选010\tn\tshid\n'
        + 'v2\trime_frost:0000\tshid\t备选010\tn\tshid\t-1\t4\t0\n'
        + 'v1\trime_frost:0000\tshid\t备选012\tn\tshid\n'
        + 'v3\trime_frost:0000\tshid\t备选012\tn\tshid\tautonomous\n'
        + 'v1\trime_frost:0000\tshh\t备选001\tn\tshh\n'
    ).encode('utf-8')
    journal = user / HISTORY_NAME
    journal.write_bytes(original)
    assert learned_words(user, 'selection') == ['备选001', '常用词']
    assert learned_words(user, 'autonomous') == ['备选012', '常用词']
    assert learned_mappings(user, 'selection') == [
        {'code': 'shh', 'word': '备选001'},
        {'code': 'shh', 'word': '常用词'},
    ]
    assert learned_mappings(user, 'autonomous') == [
        {'code': 'shid', 'word': '备选012'},
        {'code': 'shh', 'word': '常用词'},
    ]

    def first(rime, code, expected):
        candidates = rime.type(code)['candidates']
        assert candidates and candidates[0]['text'] == expected, (code, expected, candidates)
        rime.clear()

    engine = Rime(program, user)
    try:
        first(engine, 'shh', '常用词')
        assert learned_words(user, 'selection', '常用词') == ['备选001']
        assert learned_words(user, 'autonomous') == ['备选012', '常用词']
        assert journal.read_bytes() == original
        first(engine, 'shh', '默认词')
        first(engine, 'shid', '备选012')

        engine.type('shh')
        assert choose_text(engine, '常用词') == '常用词'
        assert learned_words(user, 'selection') == ['常用词', '备选001']
        first(engine, 'shh', '常用词')
        assert learned_words(user, 'autonomous', '常用词') == ['备选012']
        first(engine, 'shh', '默认词')
        engine.type('shh')
        assert choose_text(engine, '常用词') == '常用词'
        assert learned_words(user, 'autonomous', '备选012') == []
        first(engine, 'shid', '默认词')
    finally:
        engine.close()

    engine = Rime(program, user)
    try:
        first(engine, 'shh', '常用词')
        first(engine, 'shid', '默认词')
        assert learned_words(user, 'selection') == ['常用词', '备选001']
        assert learned_words(user, 'autonomous') == []
        assert {file.name for file in personal_items(user)[1]} >= {HISTORY_NAME, FORGOTTEN_NAME}
    finally:
        engine.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--user', type=Path, required=True)
    parser.add_argument('--program', type=Path, default=PROGRAM)
    args = parser.parse_args()
    verify(args.user, args.program)
    print(json.dumps(dict(status='passed', legacy_history=True, source_isolation=True,
                          live_ranking=True, relearning=True, restart=True, export=True)))
