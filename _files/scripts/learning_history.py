"""Read Mason's learning journal and forget individual words without stopping Rime."""
from pathlib import Path
import re
import uuid

from update_state import atomic_text, state_lock


HISTORY_NAME = 'mason-learning.tsv'
FORGOTTEN_NAME = 'mason-learning-forgotten.tsv'
KINDS = ('selection', 'autonomous')
SCOPE = re.compile(r'[a-zA-Z0-9_:\-]{1,128}')
CODE = re.compile(r"[a-uw-z][a-z']{0,127}")
DOUBLE_CODE = re.compile(r"[a-z][a-z']{0,127}")
SEMICOLON_CODE = re.compile(r"[a-z][a-z;']{0,127}")
UNPRINTABLE = re.compile(r'[\x00-\x1f\x7f]')
DECIMAL = re.compile(r'[0-9]{1,16}')


def valid_code(scope, code):
    schema = scope.split(':', 1)[0]
    if schema in ('mason_sp_mspy', 'mason_sp_st'):
        return SEMICOLON_CODE.fullmatch(code)
    if schema.startswith('mason_sp_'):
        return DOUBLE_CODE.fullmatch(code)
    return CODE.fullmatch(code)


def valid_field(text, limit):
    try:
        return len(text.encode('utf-8')) <= limit and not UNPRINTABLE.search(text)
    except UnicodeError:
        return False


def read_forgotten(user):
    try:
        rows = (user / FORGOTTEN_NAME).read_text(encoding='utf-8').split('\n')
    except FileNotFoundError:
        return {}
    if not re.fullmatch(r'v1\t[0-9a-fA-F]+', rows[0]):
        raise ValueError('无法识别已删除词汇的记录格式。')
    limits = {}
    for row in rows[1:]:
        fields = row.split('\t')
        if len(fields) != 3:
            continue
        kind, word, offset = fields
        if kind in KINDS and word and valid_field(word, 512) and DECIMAL.fullmatch(offset):
            limits[kind, word] = int(offset)
    return limits


def replay(user, limits):
    try:
        source = (user / HISTORY_NAME).open('rb')
    except FileNotFoundError:
        return {}, 0
    active = {}
    serial, offset = 0, 0
    previous_retraction = None
    with source:
        for raw in source:
            if not raw.endswith(b'\n'):
                break  # An incomplete write is not part of the deletion snapshot.
            offset += len(raw)
            legacy_replacement, previous_retraction = previous_retraction, None
            try:
                fields = raw.removesuffix(b'\n').removesuffix(b'\r').decode('utf-8').split('\t')
            except UnicodeError:
                continue
            if len(fields) < 6:
                continue
            version, scope, code, word, mark, preedit = fields[:6]
            if not (SCOPE.fullmatch(scope) and valid_code(scope, code) and word
                    and valid_field(word, 512) and mark in ('n', 'c') and valid_field(preedit, 256)):
                continue
            if version == 'v2' and len(fields) == 9 and fields[6] == '-1':
                if not all(DECIMAL.fullmatch(value) for value in fields[7:]):
                    continue
                target, previous = map(int, fields[7:])
                if not 0 <= previous < target <= serial:
                    continue
                serial += 1
                # The old engine wrote its explicit retraction and replacement
                # together. A standalone v1 record has no reliable origin.
                previous_retraction = scope, code, mark, preedit
                if target in active and active[target][:3] == (scope, code, word):
                    del active[target]
                continue
            if version == 'v1' and len(fields) == 6:
                kind = 'autonomous' if legacy_replacement == (scope, code, mark, preedit) else 'selection'
            elif version == 'v3' and len(fields) == 7 and fields[6] in KINDS:
                kind = fields[6]
            else:
                continue
            serial += 1
            if offset > limits.get((kind, word), 0):
                active[serial] = scope, code, word, kind
    return active, offset


def learned_mappings(user, kind, forget=None):
    """Return distinct code and word pairs, newest first, for one learning source."""
    if kind not in KINDS:
        raise ValueError('学习类型无效。')
    if forget is not None and (not isinstance(forget, str) or not forget or not valid_field(forget, 512)):
        raise ValueError('请选择要删除的词汇。')
    user = Path(user)
    # The same per-user write lock serializes concurrent settings operations.
    # Rime is the sole writer of the append-only history file.
    with state_lock(user):
        limits = read_forgotten(user)
        active, end = replay(user, limits)
        pairs = dict.fromkeys((code, word) for _, code, word, source in reversed(active.values()) if source == kind)
        if forget is not None and any(word == forget for _, word in pairs):
            limits[kind, forget] = end
            rows = ['v1\t' + uuid.uuid4().hex]
            rows.extend(f'{source}\t{word}\t{offset}' for (source, word), offset in sorted(limits.items()))
            atomic_text(user / FORGOTTEN_NAME, '\n'.join(rows) + '\n')
        return [{'code': code, 'word': word} for code, word in pairs if word != forget]


def learned_words(user, kind, forget=None):
    """Return unique words, newest first, and optionally remove one source's memory."""
    return list(dict.fromkeys(entry['word'] for entry in learned_mappings(user, kind, forget)))
