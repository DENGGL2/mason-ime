"""Mason double-pinyin settings and independent Rime schemas.

The six algebra and preedit tables come from rime/rime-double-pinyin as
contributed in Mason PR #1. See THIRD_PARTY_NOTICES.md.
"""
import json
from pathlib import Path
import re

import fuzzy_settings
import punctuation_settings

SCHEMES = {}


def _scheme(identifier, name, algebra, preedit):
    SCHEMES[identifier] = dict(name=name,
                               algebra=[line.strip() for line in algebra.strip().splitlines() if line.strip()],
                               preedit=[line.strip() for line in preedit.strip().splitlines() if line.strip()])


_scheme(
    "natural", "自然码",
    r"""
erase/^xx$/
derive/^([jqxy])u$/$1v/
derive/^([aoe])([ioun])$/$1$1$2/
xform/^([aoe])(ng)?$/$1$1$2/
xform/iu$/Q/
xform/[iu]a$/W/
xform/[uv]an$/R/
xform/[uv]e$/T/
xform/ing$|uai$/Y/
xform/^sh/U/
xform/^ch/I/
xform/^zh/V/
xform/uo$/O/
xform/[uv]n$/P/
xform/i?ong$/S/
xform/[iu]ang$/D/
xform/(.)en$/$1F/
xform/(.)eng$/$1G/
xform/(.)ang$/$1H/
xform/ian$/M/
xform/(.)an$/$1J/
xform/iao$/C/
xform/(.)ao$/$1K/
xform/(.)ai$/$1L/
xform/(.)ei$/$1Z/
xform/ie$/X/
xform/ui$/V/
xform/(.)ou$/$1B/
xform/in$/N/
xlit/QWRTYUIOPSDFGHMJCKLZXVBN/qwrtyuiopsdfghmjcklzxvbn/
""",
    r"""
xform/([bpmnljqxy])n/$1in/
xform/(\w)g/$1eng/
xform/(\w)q/$1iu/
xform/([gkhvuirzcs])w/$1ua/
xform/(\w)w/$1ia/
xform/([dtnlgkhjqxyvuirzcs])r/$1uan/
xform/(\w)t/$1ve/
xform/([gkhvuirzcs])y/$1uai/
xform/(\w)y/$1ing/
xform/([dtnlgkhvuirzcs])o/$1uo/
xform/(\w)p/$1un/
xform/([jqx])s/$1iong/
xform/(\w)s/$1ong/
xform/([jqxnl])d/$1iang/
xform/(\w)d/$1uang/
xform/(\w)f/$1en/
xform/(\w)h/$1ang/
xform/(\w)j/$1an/
xform/(\w)k/$1ao/
xform/(\w)l/$1ai/
xform/(\w)z/$1ei/
xform/(\w)x/$1ie/
xform/(\w)c/$1iao/
xform/([dtgkhvuirzcs])v/$1ui/
xform/(\w)b/$1ou/
xform/(\w)m/$1ian/
xform/([aoe])\1(\w)/$1$2/
xform/(^|[ '])v/$1zh/
xform/(^|[ '])i/$1ch/
xform/(^|[ '])u/$1sh/
xform/([jqxy])v/$1u/
xform/([nl])v/$1ü/
""")

_scheme(
    "flypy", "小鹤双拼",
    r"""
erase/^xx$/
derive/^([jqxy])u$/$1v/
derive/^([aoe])([ioun])$/$1$1$2/
xform/^([aoe])(ng)?$/$1$1$2/
xform/iu$/Q/
xform/(.)ei$/$1W/
xform/uan$/R/
xform/[uv]e$/T/
xform/un$/Y/
xform/^sh/U/
xform/^ch/I/
xform/^zh/V/
xform/uo$/O/
xform/ie$/P/
xform/i?ong$/S/
xform/ing$|uai$/K/
xform/(.)ai$/$1D/
xform/(.)en$/$1F/
xform/(.)eng$/$1G/
xform/[iu]ang$/L/
xform/(.)ang$/$1H/
xform/ian$/M/
xform/(.)an$/$1J/
xform/(.)ou$/$1Z/
xform/[iu]a$/X/
xform/iao$/N/
xform/(.)ao$/$1C/
xform/ui$/V/
xform/in$/B/
xlit/QWRTYUIOPSDFGHJKLZXCVBNM/qwrtyuiopsdfghjklzxcvbnm/
""",
    r"""
xform/([bpmfdtnljqx])n/$1iao/
xform/(\w)g/$1eng/
xform/(\w)q/$1iu/
xform/(\w)w/$1ei/
xform/([dtnlgkhjqxyvuirzcs])r/$1uan/
xform/(\w)t/$1ve/
xform/(\w)y/$1un/
xform/([dtnlgkhvuirzcs])o/$1uo/
xform/(\w)p/$1ie/
xform/([jqx])s/$1iong/
xform/(\w)s/$1ong/
xform/(\w)d/$1ai/
xform/(\w)f/$1en/
xform/(\w)h/$1ang/
xform/(\w)j/$1an/
xform/([gkhvuirzcs])k/$1uai/
xform/(\w)k/$1ing/
xform/([jqxnl])l/$1iang/
xform/(\w)l/$1uang/
xform/(\w)z/$1ou/
xform/([gkhvuirzcs])x/$1ua/
xform/(\w)x/$1ia/
xform/(\w)c/$1ao/
xform/([dtgkhvuirzcs])v/$1ui/
xform/(\w)b/$1in/
xform/(\w)m/$1ian/
xform/([aoe])\1(\w)/$1$2/
xform/(^|[ '])v/$1zh/
xform/(^|[ '])i/$1ch/
xform/(^|[ '])u/$1sh/
xform/([jqxy])v/$1u/
xform/([nl])v/$1ü/
""")

_scheme(
    "mspy", "微软双拼",
    r"""
erase/^xx$/
derive/^([jqxy])u$/$1v/
derive/^([aoe].*)$/o$1/
xform/^([ae])(.*)$/$1$1$2/
xform/iu$/Q/
xform/[iu]a$/W/
xform/er$|[uv]an$/R/
xform/[uv]e$/T/
xform/v$|uai$/Y/
xform/^sh/U/
xform/^ch/I/
xform/^zh/V/
xform/uo$/O/
xform/[uv]n$/P/
xform/i?ong$/S/
xform/[iu]ang$/D/
xform/(.)en$/$1F/
xform/(.)eng$/$1G/
xform/(.)ang$/$1H/
xform/ian$/M/
xform/(.)an$/$1J/
xform/iao$/C/
xform/(.)ao$/$1K/
xform/(.)ai$/$1L/
xform/(.)ei$/$1Z/
xform/ie$/X/
xform/ui$/V/
derive/T$/V/
xform/(.)ou$/$1B/
xform/in$/N/
xform/ing$/;/
xlit/QWRTYUIOPSDFGHMJCKLZXVBN/qwrtyuiopsdfghmjcklzxvbn/
""",
    r"""
xform/([aoe])(\w)/0$2/
xform/([bpmnljqxy])n/$1in/
xform/(\w)g/$1eng/
xform/(\w)q/$1iu/
xform/([gkhvuirzcs])w/$1ua/
xform/(\w)w/$1ia/
xform/([dtnlgkhjqxyvuirzcs])r/$1uan/
xform/0r/er/
xform/([dtgkhvuirzcs])v/$1ui/
xform/(\w)v/$1ve/
xform/(\w)t/$1ve/
xform/([gkhvuirzcs])y/$1uai/
xform/(\w)y/$1v/
xform/([dtnlgkhvuirzcs])o/$1uo/
xform/(\w)p/$1un/
xform/([jqx])s/$1iong/
xform/(\w)s/$1ong/
xform/([jqxnl])d/$1iang/
xform/(\w)d/$1uang/
xform/(\w)f/$1en/
xform/(\w)h/$1ang/
xform/(\w)j/$1an/
xform/(\w)k/$1ao/
xform/(\w)l/$1ai/
xform/(\w)z/$1ei/
xform/(\w)x/$1ie/
xform/(\w)c/$1iao/
xform/(\w)b/$1ou/
xform/(\w)m/$1ian/
xform/(\w);/$1ing/
xform/0(\w)/$1/
xform/(^|[ '])v/$1zh/
xform/(^|[ '])i/$1ch/
xform/(^|[ '])u/$1sh/
xform/([jqxy])v/$1u/
xform/([nl])v/$1ü/
""")

_scheme(
    "abc", "智能 ABC",
    r"""
erase/^xx$/
derive/^([jqxy])u$/$1v/
xform/^zh/A/
xform/^ch/E/
xform/^sh/V/
xform/^([aoe].*)$/O$1/
xform/ei$/Q/
xform/ian$/W/
xform/er$|iu$/R/
xform/[iu]ang$/T/
xform/ing$/Y/
xform/uo$/O/
xform/uan$/P/
xform/i?ong$/S/
xform/[iu]a$/D/
xform/en$/F/
xform/eng$/G/
xform/ang$/H/
xform/an$/J/
xform/iao$/Z/
xform/ao$/K/
xform/in$|uai$/C/
xform/ai$/L/
xform/ie$/X/
xform/ou$/B/
xform/un$/N/
xform/[uv]e$|ui$/M/
xlit/QWERTYOPASDFGHJKLZXCVBNM/qwertyopasdfghjklzxcvbnm/
""",
    r"""
xform/o(\w)/0$1/
xform/(\w)q/$1ei/
xform/(\w)n/$1un/
xform/(\w)g/$1eng/
xform/(\w)w/$1ian/
xform/([dtnljqx])r/$1iu/
xform/0r/0er/
xform/([nljqx])t/$1iang/
xform/(\w)t/$1uang/
xform/(\w)y/$1ing/
xform/([dtnlgkhaevrzcs])o/$1uo/
xform/(\w)p/$1uan/
xform/([jqx])s/$1iong/
xform/(\w)s/$1ong/
xform/([gkhaevrzcs])d/$1ua/
xform/(\w)d/$1ia/
xform/(\w)f/$1en/
xform/(\w)h/$1ang/
xform/(\w)j/$1an/
xform/(\w)k/$1ao/
xform/(\w)l/$1ai/
xform/(\w)z/$1iao/
xform/(\w)x/$1ie/
xform/([gkhaev])c/$1uai/
xform/(\w)c/$1in/
xform/(\w)b/$1ou/
xform/([nl])m/$1ve/
xform/([jqxy])m/$1ue/
xform/(\w)m/$1ui/
xform/(^|[ '])a/$1zh/
xform/(^|[ '])e/$1ch/
xform/(^|[ '])v/$1sh/
xform/0(\w)/$1/
xform/([nl])v/$1ü/
xform/([jqxy])v/$1u/
""")

_scheme(
    "pyjj", "拼音加加",
    r"""
erase/^xx$/
derive/^([jqxy])u$/$1v/
derive/^([aoe].*)$/o$1/
xform/^([ae])(.*)$/$1$1$2/
xform/iu$/N/
xform/[iu]a$/B/
xform/er$|ing$/Q/
xform/[uv]an$/C/
xform/[uv]e$|uai$/X/
xform/^sh/I/
xform/^ch/U/
xform/^zh/V/
xform/uo$/O/
xform/[uv]n$/Z/
xform/i?ong$/Y/
xform/[iu]ang$/H/
xform/(.)en$/$1R/
xform/(.)eng$/$1T/
xform/(.)ang$/$1G/
xform/ian$/J/
xform/(.)an$/$1F/
xform/iao$/K/
xform/(.)ao$/$1D/
xform/(.)ai$/$1S/
xform/(.)ei$/$1W/
xform/ie$/M/
xform/ui$/V/
xform/(.)ou$/$1P/
xform/in$/L/
xlit/QWRTYUIOPSDFGHMJCKLZXVBN/qwrtyuiopsdfghmjcklzxvbn/
""",
    r"""
xform/([aoe])(\w)/0$2/
xform/([bpmnljqxy])l/$1IN/
xform/(\w)t/$1ENG/
xform/(\w)n/$1IU/
xform/([gkhvuirzcs])b/$1UA/
xform/(\w)b/$1IA/
xform/([dtnlgkhjqxyvuirzcs])c/$1UAN/
xform/([dtgkhvuirzcs])v/$1UI/
xform/(\w)v/$1V/
xform/([gkhvuirzcs])x/$1UAI/
xform/(\w)x/$1VE/
xform/([dtnlgkhvuirzcs])o/$1UO/
xform/(\w)z/$1UN/
xform/([jqx])y/$1IONG/
xform/(\w)y/$1ONG/
xform/([jqxnl])h/$1IANG/
xform/(\w)h/$1UANG/
xform/(\w)r/$1EN/
xform/(\w)g/$1ANG/
xform/(\w)f/$1AN/
xform/(\w)d/$1AO/
xform/(\w)s/$1AI/
xform/(\w)w/$1EI/
xform/(\w)m/$1IE/
xform/(\w)k/$1IAO/
xform/(\w)p/$1OU/
xform/(\w)j/$1IAN/
xform/0q/ER/
xform/(\w)q/$1ING/
xform/0(\w)/$1/
xlit/QWRTYUIOPSDFGHMJCKLZXVBNAEIOU/qwrtyuiopsdfghmjcklzxvbnaeiou/
xform/(^|[ '])v/$1zh/
xform/(^|[ '])u/$1ch/
xform/(^|[ '])i/$1sh/
xform/([jqxy])v/$1u/
xform/([nl])v/$1ü/
""")

_scheme(
    "st", "四通双拼",
    r"""
erase/^xx$/
derive/^([jqxy])u$/$1v/
xform/^([aoe].*)$/o$1/
xform/^sh/I/
xform/^ch/U/
xform/^zh/A/
xform/er$/Q/
xform/ei$/W/
xform/en$/R/
xform/eng$/T/
xform/i?ong$/Y/
xform/uo$/O/
xform/ou$/P/
xform/[iu]ang$/H/
xform/ian$/J/
xform/iao$/K/
xform/in$/L/
xform/ing$/;/
xform/[uv]n$/Z/
xform/v$|uai$/X/
xform/[uv]an$/C/
xform/ui$|[uv]e$/V/
xform/[iu]a$/B/
xform/iu$/N/
xform/ie$/M/
xform/ai$/S/
xform/ao$/D/
xform/an$/F/
xform/ang$/G/
xlit/QWERTYUIOPASDFGHJKLZXCVBNM/qwertyuiopasdfghjklzxcvbnm/
""",
    r"""
xform/oq/ER/
xform/(\w)w/$1EI/
xform/(\w)r/$1EN/
xform/(\w)t/$1ENG/
xform/([jqx])y/$1IONG/
xform/(\w)y/$1ONG/
xform/([dtnlgkhvuirzcs])o/$1UO/
xform/(\w)p/$1OU/
xform/([jqxnl])h/$1IANG/
xform/(\w)h/$1UANG/
xform/(\w)j/$1IAN/
xform/(\w)k/$1IAO/
xform/(\w)l/$1IN/
xform/(\w);/$1ING/
xform/(\w)z/$1UN/
xform/([gkhvuirzcs])x/$1UAI/
xform/(\w)x/$1V/
xform/(\w)c/$1UAN/
xform/([dtgkhvuirzcs])v/$1UI/
xform/(\w)v/$1VE/
xform/([gkhvuirzcs])b/$1UA/
xform/(\w)b/$1IA/
xform/(\w)n/$1IU/
xform/(\w)m/$1IE/
xform/(\w)s/$1AI/
xform/(\w)d/$1AO/
xform/(\w)f/$1AN/
xform/(\w)g/$1ANG/
xform/(^|[ '])a/$1zh/
xform/(^|[ '])u/$1ch/
xform/(^|[ '])i/$1sh/
xform/o(\w)/$1/
xlit/QWERTYUIOPASDFGHJKLZXCVBNM/qwertyuiopasdfghjklzxcvbnm/
xform/([jqxy])v/$1u/
xform/([nl])v/$1ü/
""")

def _parse_rule(rule):
    kind, _, rest = rule.partition("/")
    parts, buffer, escaped = [], [], False
    for char in rest:
        if escaped:
            buffer.append(char)
            escaped = False
        elif char == "\\":
            buffer.append(char)
            escaped = True
        elif char == "/":
            parts.append("".join(buffer))
            buffer = []
        else:
            buffer.append(char)
    parts.append("".join(buffer))
    return kind, parts


def _replacement(value):
    return re.sub(r"\$(\d)", r"\\\1", value)


def _apply(rules, syllable):
    """把全拼音节按方案规则折叠为双拼码，保留 derive 产生的所有分支。"""
    currents = {syllable}
    for kind, parts in rules:
        if kind == "erase":
            currents = {item for item in currents if not re.search(parts[0], item)}
        elif kind == "derive":
            currents |= {re.sub(parts[0], _replacement(parts[1]), item)
                         for item in currents if re.search(parts[0], item)}
        elif kind == "xform":
            currents = {re.sub(parts[0], _replacement(parts[1]), item) if re.search(parts[0], item) else item
                        for item in currents}
        elif kind == "xlit":
            table = str.maketrans(parts[0], parts[1])
            currents = {item.translate(table) for item in currents}
        else:
            raise ValueError("未知的拼写规则：" + kind)
        if not currents:
            return set()
    return {item for item in currents if item}


DEFAULTS = dict(shuangpin_enabled=False, shuangpin_scheme="natural")
SCHEMA_PREFIX = "mason_sp_"
DEFAULT_FILE = "default.custom.yaml"
META = "# mason-shuangpin: "
SCHEMA_ENTRY = "schema_list/@before 0"
ENTRY_MARK = "# mason-shuangpin-active"
SINGLE_LETTER_FOLD = "xform/^([a-z])$/$1$1/"


def read(path):
    try:
        return path.read_text(encoding="utf-8-sig")
    except FileNotFoundError:
        return ""


def validate(cfg):
    if not isinstance(cfg.get("shuangpin_enabled", False), bool):
        raise ValueError("请选择全拼或双拼。")
    scheme = cfg.get("shuangpin_scheme", DEFAULTS["shuangpin_scheme"])
    if not isinstance(scheme, str) or scheme not in SCHEMES:
        raise ValueError("双拼键位方案无效。")


def load(text):
    cfg = DEFAULTS.copy()
    match = re.search(r"(?m)^" + re.escape(META) + r"(.+)$", text)
    if match:
        try:
            value = json.loads(match[1])
            validate(value)
            cfg.update({key: value[key] for key in cfg if key in value})
        except (AttributeError, ValueError, TypeError):
            pass
    return cfg


def schema_id(cfg):
    if cfg.get("shuangpin_enabled", False):
        return SCHEMA_PREFIX + cfg.get("shuangpin_scheme", DEFAULTS["shuangpin_scheme"])
    return "rime_frost"


def _block(lines, key):
    """Find a top-level block map and the indentation of its direct entries."""
    starts = [i for i, line in enumerate(lines) if re.match(r"^" + key + ":", line)]
    if not starts:
        if lines and lines[-1].strip():
            lines.append("")
        lines.append(key + ":")
        starts = [len(lines) - 1]
    if len(starts) != 1 or not re.fullmatch(key + r":[ \t]*(?:#.*)?", lines[starts[0]]):
        raise ValueError("现有 " + key + " 配置需要使用分行格式，才能保存输入方式。")
    start = starts[0] + 1
    end = start
    while end < len(lines) and (not lines[end].strip() or lines[end].startswith((" ", "#"))):
        end += 1
    indent = min((len(line) - len(line.lstrip()) for line in lines[start:end]
                  if line.strip() and not line.lstrip().startswith("#")), default=2)
    return start, end, " " * indent


def build_default(existing, cfg):
    selected = schema_id(cfg)
    if selected == "rime_frost" and META not in existing and all(
            cfg.get(key, default) == default for key, default in DEFAULTS.items()):
        return existing
    lines = [line for line in existing.splitlines() if not line.startswith(META)]
    managed_entry = re.compile(r"^ +['\"]?" + re.escape(SCHEMA_ENTRY)
                               + r"['\"]?: \{schema: mason_sp_[a-z]+\} " + re.escape(ENTRY_MARK) + r"\s*$")
    lines = [line for line in lines if not managed_entry.fullmatch(line)]
    if selected != "rime_frost":
        start, end, indent = _block(lines, "patch")
        entry = re.compile(r"^" + indent + r"['\"]?" + re.escape(SCHEMA_ENTRY) + r"['\"]?\s*:")
        if any(entry.match(line) for line in lines[start:end]):
            raise ValueError("默认方案首位已有个人配置，请先调整 default.custom.yaml 中的 " + SCHEMA_ENTRY + "。")
        lines.insert(end, f'{indent}"{SCHEMA_ENTRY}": {{schema: {selected}}} {ENTRY_MARK}')
    metadata = json.dumps({key: cfg.get(key, default) for key, default in DEFAULTS.items()}, separators=(",", ":"))
    return "\n".join([META + metadata, *lines]).rstrip() + "\n"


def select_schema(existing, identifier):
    lines = existing.splitlines()
    start, end, indent = _block(lines, "var")
    field = re.compile(r"^" + indent + r"['\"]?previously_selected_schema['\"]?\s*:")
    entries = [i for i in range(start, end) if field.match(lines[i])]
    if len(entries) > 1:
        raise ValueError("用户配置中有重复的输入方案记录。")
    value = indent + "previously_selected_schema: " + identifier
    if entries:
        lines[entries[0]] = value
    else:
        lines.insert(end, value)
    return "\n".join(lines).rstrip() + "\n"


def _syllables(root):
    with (root / "cn_dicts/8105.dict.yaml").open(encoding="utf-8-sig") as source:
        return {match[1] for line in source if (match := re.match(r"^[^\t#]+\t([a-z]{1,6})(?:\t|\s*$)", line))}


def _code_table(root, algebra, fuzzy):
    """List legal keys and an unambiguous full-pinyin decoding for the cloud worker."""
    base = [_parse_rule(rule) for rule in algebra]
    all_rules = [_parse_rule(rule) for rule in fuzzy] + base
    decodings = {}
    for syllable in _syllables(root):
        canonical = re.sub(r"^([jqxy])v", r"\1u", syllable)
        for code in _apply(base, syllable):
            if re.fullmatch(r"[a-z][a-z;]", code):
                decodings.setdefault(code, set()).add(canonical)
        if fuzzy:
            for code in _apply(all_rules, syllable):
                if re.fullmatch(r"[a-z][a-z;]", code):
                    decodings.setdefault(code, set())
    if not decodings:
        raise ValueError("本地拼音词库缺少音节表，无法部署双拼。")
    return " ".join(code + "=" + (next(iter(values)) if len(values) == 1 else "_")
                    for code, values in sorted(decodings.items()))


def build_schema(root, cfg):
    identifier = schema_id(cfg)
    scheme = SCHEMES[cfg.get("shuangpin_scheme", DEFAULTS["shuangpin_scheme"])]
    fuzzy = fuzzy_settings.selected_rules(cfg)
    algebra = [*scheme["algebra"], SINGLE_LETTER_FOLD]
    patch = {
        "schema/schema_id": identifier,
        "schema/name": "麻绳输入法 · " + scheme["name"],
        "speller/algebra": fuzzy + algebra,
        "translator/prism": identifier,
        "translator/enable_completion": True,
        "translator/preedit_format": scheme["preedit"],
        "mason_correction_lookup/prism": identifier,
        "mason_correction_lookup/preedit_format": scheme["preedit"],
        "mason_shuangpin/codes": _code_table(root, algebra, fuzzy),
        "radical_lookup/prefix": "UU",
        "recognizer/patterns/radical_lookup": "^UU[a-z]+$",
        "calculator/trigger": "VV",
        "recognizer/patterns/calculator": "^VV.*$",
        "lunar": "NL",
    }
    patch.update(punctuation_settings.schema_patch(cfg))
    for name, code in (("date", "RQ"), ("time", "SJ"), ("week", "XQ"), ("datetime", "DT"), ("timestamp", "TS")):
        patch["date_translator/" + name] = code
    if identifier in ("mason_sp_mspy", "mason_sp_st"):
        patch["speller/alphabet"] = "zyxwvutsrqponmlkjihgfedcbaZYXWVUTSRQPONMLKJIHGFEDCBA`;"
        patch["mason_shuangpin/semicolon"] = True
    lines = [
        "# Generated by Mason settings",
        "__include: rime_frost.schema:/",
        "schema:",
        "  schema_id: " + identifier,
        "__patch:",
    ]
    lines.extend("  " + json.dumps(key) + ": " + json.dumps(value, ensure_ascii=False)
                 for key, value in patch.items())
    return "\n".join(lines) + "\n"


def edits(root, cfg):
    validate(cfg)
    root = Path(root)
    defaults = root / DEFAULT_FILE
    before = read(defaults)
    after = build_default(before, cfg)
    result = {defaults: after} if after != before else {}
    if cfg.get("shuangpin_enabled", False):
        schema = root / (schema_id(cfg) + ".schema.yaml")
        generated = build_schema(root, cfg)
        if read(schema) != generated:
            result[schema] = generated
    return result


def verify_deployment(root, identifier):
    build = Path(root) / "build"
    default = read(build / "default.yaml")
    schema_list = re.search(r"(?m)^schema_list:[ \t]*\n((?:[ \t]+[^\n]*\n)+)", default)
    schemas = re.findall(r"(?m)^ +-[ \t]+schema:[ \t]*['\"]?([a-zA-Z0-9_-]+)",
                         schema_list[1]) if schema_list else []
    schema = read(build / (identifier + ".schema.yaml"))
    prism = build / (identifier + ".prism.bin")
    compiled = re.search(r"(?m)^  schema_id:[ \t]*['\"]?" + re.escape(identifier) + r"['\"]?[ \t]*$", schema)
    if identifier not in schemas or not compiled or not prism.is_file() or not prism.stat().st_size:
        raise RuntimeError("输入方案索引未通过验证，请再次保存并应用。")
    if identifier.startswith(SCHEMA_PREFIX) and (schemas[0] != identifier or "\nmason_shuangpin:" not in schema):
        raise RuntimeError("输入方案索引未通过验证，请再次保存并应用。")
