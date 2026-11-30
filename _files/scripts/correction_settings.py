"""Persist correction and selection-learning toggles without replacing user patches."""
from pathlib import Path
import re

DEFAULTS = {'correction_enabled': True, 'learning_flexible': False, 'learning_autonomous': False,
            'cloud_enabled': False, 'emoji_enabled': True}
KEY = 'mason_correction/enabled'
KEYS = {'correction_enabled': KEY, 'learning_flexible': 'mason_learning/flexible',
        'learning_autonomous': 'mason_learning/autonomous',
        'cloud_enabled': 'mason_cloud/enabled', 'emoji_enabled': 'mason_input/emoji'}
BEGIN = '# mason-correction-settings-begin'
END = '# mason-correction-settings-end'
PORTABLE_NAME = 'mason-learning-options.ini'
PORTABLE_FIELDS = ('correction_enabled', 'learning_flexible', 'learning_autonomous', 'emoji_enabled')
ENTRY = re.compile(r'^  [\"\']?(mason_correction/enabled|mason_learning/(?:flexible|autonomous)|mason_cloud/enabled|mason_input/emoji)[\"\']?\s*:\s*(.*?)\s*$')


def validate(cfg):
    for field, label in (('correction_enabled', '输入纠错标红'), ('learning_flexible', '柔性词频学习'),
                         ('learning_autonomous', '键入自主学习'), ('cloud_enabled', '云候选'),
                         ('emoji_enabled', '表情')):
        if field in cfg and not isinstance(cfg[field], bool):
            raise ValueError(label + '选项必须为开启或关闭。')


def load(text, saved_state=''):
    values = DEFAULTS.copy()
    saved_emoji = re.search(r'(?m)^    emoji:[ \t]*(true|false)[ \t]*$', saved_state)
    if saved_emoji:
        values['emoji_enabled'] = saved_emoji[1] == 'true'
    for line in text.splitlines():
        match = ENTRY.match(line)
        if match:
            value = re.split(r'\s+#', match[2], maxsplit=1)[0].strip().lower()
            field = next(field for field, key in KEYS.items() if key == match[1])
            if value in ('true', 'false'):
                values[field] = value == 'true'
    return values


def portable_text(cfg):
    validate(cfg)
    lines = ['[mason-learning]', 'version=1']
    lines.extend(KEYS[field] + '=' + str(cfg.get(field, DEFAULTS[field])).lower()
                 for field in PORTABLE_FIELDS)
    return '\n'.join(lines) + '\n'


def load_portable(root):
    """Read just the settings that determine how the exported records are used."""
    try:
        with (Path(root) / PORTABLE_NAME).open(encoding='ascii') as source:
            text = source.read(513)
    except (FileNotFoundError, UnicodeError):
        return {}
    if len(text) > 512:
        return {}
    rows = text.splitlines()
    if rows[:2] != ['[mason-learning]', 'version=1'] or len(rows) != 2 + len(PORTABLE_FIELDS):
        return {}
    raw = dict(row.split('=', 1) for row in rows[2:] if '=' in row)
    if any(raw.get(KEYS[field]) not in ('true', 'false') for field in PORTABLE_FIELDS):
        return {}
    return {field: raw[KEYS[field]] == 'true' for field in PORTABLE_FIELDS}


def load_user(root, input_text=None):
    root = Path(root)
    def read(name):
        try:
            return (root / name).read_text(encoding='utf-8-sig')
        except FileNotFoundError:
            return ''
    if input_text is None:
        input_text = read('rime_frost.custom.yaml')
    values = load(input_text, read('user.yaml'))
    values.update(load_portable(root))
    return values


def build_yaml(existing, cfg):
    validate(cfg)
    lines = existing.splitlines()
    patches = [i for i, line in enumerate(lines) if re.fullmatch(r'patch:\s*(?:#.*)?', line)]
    if len(patches) > 1 or (not patches and re.search(r'(?m)^patch:', existing)):
        raise ValueError('现有输入配置的 patch 写法不能安全合并，原配置已保留。')
    if not patches:
        if lines and lines[-1].strip():
            lines.append('')
        lines.append('patch:')
        patches = [len(lines) - 1]
    start = patches[0] + 1
    end = start
    while end < len(lines) and (not lines[end].strip() or lines[end].startswith((' ', '#'))):
        end += 1
    additions = []
    for field, key in KEYS.items():
        entries = [i for i in range(start, end)
                   if (match := ENTRY.match(lines[i])) and match[1] == key]
        if len(entries) > 1:
            raise ValueError('现有输入配置存在重复的纠错或学习开关，原配置已保留。')
        entry = '  ' + key + ': ' + str(cfg.get(field, DEFAULTS[field])).lower()
        if entries:
            lines[entries[0]] = entry
        else:
            additions.append(entry)
    if additions:
        block_end = next((i for i in range(start, end) if lines[i] == END), None)
        if block_end is not None:
            lines[block_end:block_end] = additions
        else:
            lines[end:end] = [BEGIN, *additions, END]
    return '\n'.join(lines).rstrip() + '\n'
