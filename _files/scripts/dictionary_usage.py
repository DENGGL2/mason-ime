"""Conservative dependency check for unused upstream legacy dictionaries."""
from pathlib import Path
import re

LEGACY = frozenset({'cangjie5.dict.yaml', 'luna_pinyin.dict.yaml', 'stroke.dict.yaml'})
NAME = r'[A-Za-z0-9_/-]+'


def header(path):
    lines = []
    with path.open(encoding='utf-8-sig') as stream:
        for index, line in enumerate(stream):
            if index > 2000: raise ValueError('Unrecognized dictionary header.')
            lines.append(line)
            if line.strip() == '...': break
    return ''.join(lines)


def sequence(text, key, schema=False):
    found = re.search(r'(?m)^([ \t]*)[\'"]?' + re.escape(key) + r'[\'"]?:[ \t]*(?:#.*)?$', text)
    if not found: return None
    indent = len(found[1]); items = []
    for line in text[found.end():].splitlines():
        if not line.strip() or line.lstrip().startswith('#'): continue
        if len(line) - len(line.lstrip()) <= indent: break
        match = re.match(r'\s*-\s*' + (r'schema:\s*' if schema else '') +
                         r'[\'"]?(' + NAME + r')[\'"]?(?:\s+#.*)?\s*$', line)
        if match: items.append(match[1])
        else: raise ValueError('Unrecognized dependency syntax.')
    return items


def dictionaries(text):
    return re.findall(r'(?m)^[ \t]+(?:[\'"]?[^:\n]*/)?dictionary[\'"]?:[ \t]*[\'"]?(' + NAME + ')', text)


def unused_legacy(user):
    """If configuration cannot be resolved, retain all legacy files."""
    root = Path(user).resolve()
    try:
        selection = root / 'default.custom.yaml'
        selected = sequence(selection.read_text(encoding='utf-8-sig'), 'schema_list', True)
        if not selected: return frozenset()
        schemas, dicts, seen_schemas, seen_dicts = list(selected), [], set(), set()
        def file(name, suffix):
            value = (root / (name + suffix)).resolve()
            if root not in value.parents: raise ValueError('Dependency outside user data.')
            return value
        while schemas:
            name = schemas.pop()
            if name in seen_schemas: continue
            seen_schemas.add(name)
            text = file(name, '.schema.yaml').read_text(encoding='utf-8-sig')
            custom = file(name, '.custom.yaml')
            if custom.is_file(): text += '\n' + custom.read_text(encoding='utf-8-sig')
            schemas.extend(sequence(text, 'dependencies') or [])
            dicts.extend(dictionaries(text))
        while dicts:
            name = dicts.pop()
            if name in seen_dicts: continue
            seen_dicts.add(name)
            text = header(file(name, '.dict.yaml'))
            dicts.extend(sequence(text, 'import_tables') or [])
        required = {name + '.dict.yaml' for name in seen_dicts}
        # Custom Lua may open a reverse dictionary directly, outside the schema.
        for lua in (root / 'lua').rglob('*.lua'):
            text = lua.read_text(encoding='utf-8-sig')
            for legacy in LEGACY:
                if re.search(r'\b' + re.escape(legacy.removesuffix('.dict.yaml')) + r'\b', text):
                    required.add(legacy)
        return LEGACY - required
    except (OSError, UnicodeError, ValueError):
        return frozenset()
