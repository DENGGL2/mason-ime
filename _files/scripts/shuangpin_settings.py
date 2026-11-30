"""Merge Mason's double-pinyin (双拼) rules without replacing personal Rime rules.

双拼规则取自 Rime 官方的 double-pinyin 方案（自然码 / 小鹤 / 微软 / 智能 ABC /
拼音加加 / 四通），只把 speller/algebra 与 translator/preedit_format 写入
rime_frost.custom.yaml 的 patch 段，个人词库与其它补丁保持原样。
"""
import json
import os
import re
from pathlib import Path

META = "# mason-shuangpin: "
BEGIN = "# mason-shuangpin begin"
END = "# mason-shuangpin end"
ENTRY_KEY = "speller/algebra/+"
PREEDIT_KEY = "translator/preedit_format"

# 每个方案的规则都逐条对应 Rime 官方 double-pinyin 配方，顺序即 librime 的运算顺序。
SCHEMES = {}


def _scheme(identifier, name, description, algebra, preedit):
    SCHEMES[identifier] = dict(id=identifier, name=name, description=description,
                               algebra=[line.strip() for line in algebra.strip().splitlines() if line.strip()],
                               preedit=[line.strip() for line in preedit.strip().splitlines() if line.strip()])


_scheme(
    "natural", "自然码", "自然码双拼，兼容搜狗、微信等多数默认双拼键位",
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
    "flypy", "小鹤双拼", "小鹤音形的双拼键位，形码部分未包含",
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
    "mspy", "微软双拼", "微软拼音自带的双拼键位，ing 使用分号键",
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
    "abc", "智能ABC", "智能 ABC 双拼，零声母以 o 起头",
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
    "pyjj", "拼音加加", "拼音加加双拼，零声母以 o 起头",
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
    "st", "四通双拼", "四通双拼键位，ing 使用分号键",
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

SCHEME_ORDER = ["natural", "flypy", "mspy", "abc", "pyjj", "st"]
DEFAULTS = dict(shuangpin_enabled=False, shuangpin_scheme="natural")

META_BEGIN = "# mason-shuangpin-meta begin"
META_END = "# mason-shuangpin-meta end"
PREEDIT_BEGIN = "# mason-shuangpin-preedit begin"
PREEDIT_END = "# mason-shuangpin-preedit end"
RIME_DIR = Path(__file__).resolve().parent.parent / "rime"
DICTIONARY = RIME_DIR / "cn_dicts" / "8105.dict.yaml"

_CODE_CACHE = {}


def normalize(cfg):
    value = str(cfg.get("shuangpin_scheme") or DEFAULTS["shuangpin_scheme"]).strip().lower()
    return value if value in SCHEMES else DEFAULTS["shuangpin_scheme"]


def validate(cfg):
    if "shuangpin_enabled" in cfg and not isinstance(cfg["shuangpin_enabled"], bool):
        raise ValueError("双拼选项必须为开启或关闭。")
    if "shuangpin_scheme" in cfg and str(cfg["shuangpin_scheme"]).strip().lower() not in SCHEMES:
        raise ValueError("双拼方案不在支持的列表中。")


def load(text):
    cfg = DEFAULTS.copy()
    match = re.search(r"(?m)^# mason-shuangpin: (.+)$", text)
    if not match:
        return cfg
    try:
        value = json.loads(match.group(1))
    except ValueError:
        return cfg
    if isinstance(value, dict):
        cfg["shuangpin_enabled"] = value.get("enabled") is True
        scheme = str(value.get("scheme") or "").strip().lower()
        if scheme in SCHEMES:
            cfg["shuangpin_scheme"] = scheme
    return cfg


# 词库里存在「嗯 n」「呣 m」「唔 ng」这类单字母全拼音节，折叠后就是单字母双拼码。
# Rime 会把单字母输入当成完整音节而不再向后补全，最后一个字只打声母就出不来词组；
# 这里把单字母码折叠成两码，配合 translator/enable_completion，
# uil 就能出「实力」，单打 l 也能出「了 来 里」。
SINGLE_LETTER_FOLD = "xform/^([a-z])$/$1$1/"


def rules_for(cfg):
    if not cfg.get("shuangpin_enabled", False):
        return []
    return list(SCHEMES[normalize(cfg)]["algebra"]) + [SINGLE_LETTER_FOLD]


def preedit_for(cfg):
    if not cfg.get("shuangpin_enabled", False):
        return []
    return list(SCHEMES[normalize(cfg)]["preedit"])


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


def _apply(scheme_id, syllable):
    """把全拼音节按方案规则折叠为双拼码，保留 derive 产生的所有分支。"""
    currents = {syllable}
    for kind, parts in (_parse_rule(rule) for rule in SCHEMES[scheme_id]["algebra"]):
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


def _syllables():
    values = set()
    try:
        text = DICTIONARY.read_text(encoding="utf-8")
    except OSError:
        return values
    for line in text.splitlines():
        match = re.match(r"^[^\t#]+\t([a-z]+)", line)
        if match and len(match.group(1)) <= 6:
            values.add(match.group(1))
    return values


def codes_text(scheme_id):
    """返回该方案全部合法双拼码，空格分隔，供纠错脚本判断拼写是否完整。"""
    scheme_id = scheme_id if scheme_id in SCHEMES else DEFAULTS["shuangpin_scheme"]
    if scheme_id in _CODE_CACHE:
        return _CODE_CACHE[scheme_id]
    codes = set()
    for syllable in _syllables():
        codes |= _apply(scheme_id, syllable)
    text = " ".join(sorted(code for code in codes if 1 <= len(code) <= 2))
    _CODE_CACHE[scheme_id] = text
    return text


def _indent(line):
    return len(line) - len(line.lstrip())


def _entry_body(lines, index, limit):
    indent = _indent(lines[index])
    stop = index + 1
    while stop < limit:
        line = lines[stop]
        if not line.strip():
            stop += 1
            continue
        if _indent(line) <= indent:
            break
        stop += 1
    return stop


def _strip_block(lines, begin, end, start, stop):
    while True:
        found = None
        for index in range(start, stop):
            if lines[index].strip() == begin:
                found = index
                break
        if found is None:
            return stop
        closing = None
        for index in range(found + 1, stop):
            if lines[index].strip() == end:
                closing = index
                break
        if closing is None:
            raise ValueError("双拼标记未闭合，原配置已保留。")
        del lines[found:closing + 1]
        stop -= closing + 1 - found


def _patch_index(lines, existing):
    starts = [index for index, line in enumerate(lines) if re.match(r"^patch:\s*(?:#.*)?$", line)]
    if len(starts) > 1 or (not starts and re.search(r"(?m)^patch:", existing)):
        raise ValueError("现有输入配置的 patch 写法不能安全合并，原配置已保留。")
    if not starts:
        if lines and lines[-1].strip():
            lines.append("")
        lines.append("patch:")
        starts = [len(lines) - 1]
    return starts[0]


def _merge_list(lines, existing, key, begin, end, items):
    """把 items 写成 patch 中 key 的托管块，其他补丁与顺序保持原样。"""
    patch = _patch_index(lines, existing)
    stop = _entry_body(lines, patch, len(lines))
    pattern = re.compile(r"^ +(?:\"" + re.escape(key) + r"\"|'" + re.escape(key) + r"'|" + re.escape(key) + r")\s*:\s*(.*)$")
    entries = [index for index in range(patch + 1, stop) if pattern.match(lines[index])]
    if len(entries) > 1:
        raise ValueError("现有配置存在重复的 " + key + " 条目，原配置已保留。")
    if entries:
        index = entries[0]
        indent = " " * (_indent(lines[index]) + 2)
        body_end = _strip_block(lines, begin, end, index + 1, _entry_body(lines, index, len(lines)))
        body_end = _entry_body(lines, index, len(lines))
        if items:
            block = [indent + begin]
            block += [indent + "- " + json.dumps(item, ensure_ascii=False) for item in items]
            block += [indent + end]
            lines[body_end:body_end] = block
        else:
            meaningful = [line for line in lines[index + 1:body_end]
                          if line.strip() and not line.lstrip().startswith("#")]
            if not meaningful:
                del lines[index:body_end]
        return lines
    if not items:
        return lines
    indent = "  "
    block = [indent + '"' + key + '":', indent + "  " + begin]
    block += [indent + "  - " + json.dumps(item, ensure_ascii=False) for item in items]
    block += [indent + "  " + end]
    lines[stop:stop] = block
    return lines


OWNED_KEYS = {
    "speller/algebra", "speller/algebra/+", "translator/preedit_format",
    "mason_correction/enabled", "mason_learning/flexible",
    "translator/enable_completion",
    "radical_lookup/prefix", "recognizer/patterns/radical_lookup",
    "calculator/trigger", "recognizer/patterns/calculator",
}
MARKERS = {
    BEGIN, END, PREEDIT_BEGIN, PREEDIT_END, META_BEGIN, META_END,
    "# mason-fuzzy begin", "# mason-fuzzy end",
    "# mason-correction-settings-begin", "# mason-correction-settings-end",
}
ENTRY = re.compile(r"^[ \t]+(\"[^\"]*\"|'[^']*'|[^:\s][^:]*?)\s*:\s*(.*)$")


def _patch_stop(lines, patch):
    """patch 体在第一个「顶格非注释」行结束；顶格注释不算结束，避免把补丁切成两段。"""
    index = patch + 1
    while index < len(lines):
        line = lines[index]
        if line.strip() and not line[:1].isspace() and not line.lstrip().startswith("#"):
            break
        index += 1
    return index


def _entries(lines, start, stop):
    """把 patch 体拆成 (键名, 原始行) 列表；注释行与空行的键名为 None。"""
    result, index = [], start
    while index < stop:
        line = lines[index]
        match = ENTRY.match(line) if line.strip() else None
        if not match:
            result.append((None, [line]))
            index += 1
            continue
        key = match.group(1).strip("\"'")
        indent = len(line) - len(line.lstrip())
        body = [line]
        index += 1
        while index < stop:
            nxt = lines[index]
            if not nxt.strip():
                body.append(nxt)
                index += 1
                continue
            if len(nxt) - len(nxt.lstrip()) <= indent:
                break
            body.append(nxt)
            index += 1
        result.append((key, body))
    return result


def _fuzzy_rules(cfg):
    import fuzzy_settings
    return list(fuzzy_settings.selected_rules(cfg))


def _scalar(key, value):
    return ["  " + key + ": " + value]


def build_yaml(existing, cfg):
    """重写 patch 体：本工具托管的键每次重新生成，其余补丁原样保留。"""
    validate(cfg)
    enabled = bool(cfg.get("shuangpin_enabled", False))
    scheme = normalize(cfg)
    owned = META in existing or BEGIN in existing or PREEDIT_BEGIN in existing or META_BEGIN in existing
    if not enabled and not owned:
        return existing
    lines = [line for line in existing.splitlines() if not line.startswith(META)]
    patch = _patch_index(lines, existing)
    stop = _patch_stop(lines, patch)
    kept = []
    seen = set()
    for key, body in _entries(lines, patch + 1, stop):
        if key is None:
            if body[0].strip() in MARKERS:
                continue
            kept.append(None)
            kept.append(body)
            continue
        if key in OWNED_KEYS or key in seen:
            continue
        seen.add(key)
        kept.append(None)
        kept.append(body)
    body = []
    for item in kept:
        if item is None:
            continue
        body.extend(item)
    while body and not body[-1].strip():
        body.pop()
    body += ["  # mason-correction-settings-begin",
             "  mason_correction/enabled: " + str(bool(cfg.get("correction_enabled", True))).lower(),
             "  mason_learning/flexible: " + str(bool(cfg.get("learning_flexible", False))).lower(),
             "  # mason-correction-settings-end"]
    fuzzy = _fuzzy_rules(cfg)
    if enabled:
        rules = list(fuzzy)
        for rule in rules_for(cfg):
            if rule not in rules:
                rules.append(rule)
        body.append('  "speller/algebra":')
        if fuzzy:
            body.append("    # mason-fuzzy begin")
            body.extend('    - ' + json.dumps(rule, ensure_ascii=False) for rule in fuzzy)
            body.append("    # mason-fuzzy end")
        body.append("    # mason-shuangpin begin")
        body.extend('    - ' + json.dumps(rule, ensure_ascii=False) for rule in rules_for(cfg))
        body.append("    # mason-shuangpin end")
        body.append('  "translator/preedit_format":')
        body.append("    # mason-shuangpin-preedit begin")
        body.extend('    - ' + json.dumps(rule, ensure_ascii=False) for rule in preedit_for(cfg))
        body.append("    # mason-shuangpin-preedit end")
        body.append("  # mason-shuangpin-meta begin")
        body.extend("  " + key + ": " + value for key, value in CONFLICT_KEYS)
        body.append("  # mason-shuangpin-meta end")
    elif fuzzy:
        body.append('  "speller/algebra/+":')
        body.append("    # mason-fuzzy begin")
        body.extend('    - ' + json.dumps(rule, ensure_ascii=False) for rule in fuzzy)
        body.append("    # mason-fuzzy end")
    lines[patch + 1:stop] = body
    metadata = json.dumps(dict(enabled=enabled, scheme=scheme), ensure_ascii=False, separators=(",", ":"))
    return "\n".join([META + metadata] + lines).rstrip() + "\n"


# 双拼码是 1-2 个小写字母：部件拆字（u）与计算器（v）的前缀会和拼音键位冲突，
# 开启双拼时改成双写前缀，关闭时整块移除，恢复全拼的原有前缀。
CONFLICT_KEYS = (
    # 双拼两码一音节，最后一个字只打声母时也要出词组与单字（如 uil → 实力、l → 里）。
    ("translator/enable_completion", "true"),
    ("radical_lookup/prefix", '"uu"'),
    ("recognizer/patterns/radical_lookup", '"^uu[a-z]+$"'),
    ("calculator/trigger", '"VV"'),
    ("recognizer/patterns/calculator", '"[Vv]{2}.*$"'),
)


def _merge_meta(lines, existing, enabled):
    patch = _patch_index(lines, existing)
    stop = _entry_body(lines, patch, len(lines))
    lines = _strip_meta(lines, patch, stop)
    stop = _entry_body(lines, patch, len(lines))
    if not enabled:
        return lines
    indent = "  "
    block = [indent + META_BEGIN]
    block += [indent + key + ": " + value for key, value in CONFLICT_KEYS]
    block += [indent + META_END]
    lines[stop:stop] = block
    return lines


def _strip_meta(lines, start, stop):
    while True:
        found = None
        for index in range(start, stop):
            if lines[index].strip() == META_BEGIN:
                found = index
                break
        if found is None:
            return lines
        closing = None
        for index in range(found + 1, stop):
            if lines[index].strip() == META_END:
                closing = index
                break
        if closing is None:
            raise ValueError("双拼标记未闭合，原配置已保留。")
        del lines[found:closing + 1]
        stop -= closing + 1 - found


SIDECAR = "mason_shuangpin.yaml"


def sidecar_text(cfg):
    """纠错脚本读取的双拼键位表；与 patch 分离，避免改动用户的输入配置。"""
    scheme = normalize(cfg)
    return ("# Mason 双拼：由设置窗口写入，供纠错脚本判断拼写是否完整\n"
            "scheme = " + scheme + "\n"
            "codes = " + codes_text(scheme) + "\n")


def write_sidecar(rime_dir, cfg):
    path = Path(rime_dir) / SIDECAR
    if not cfg.get("shuangpin_enabled", False):
        if path.exists():
            path.unlink()
        return None
    text = sidecar_text(cfg)
    if path.exists() and path.read_text(encoding="utf-8") == text:
        return str(path)
    temp = path.with_name(".mason-shuangpin-write-" + Path(str(path)).name + ".tmp")
    temp.write_text(text, encoding="utf-8", newline="\n")
    os.replace(temp, path)
    return str(path)
