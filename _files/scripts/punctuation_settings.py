"""Persist adaptive punctuation preferences in Rime schema patches."""
import json
import re

DEFAULTS = {"punctuation_adaptive": False}
BEGIN = "# mason-punctuation-adaptive-begin"
END = "# mason-punctuation-adaptive-end"
PATCH_VALUES = {
    "mason_punctuation/enabled": True,
    "punctuator/full_shape/,": [",", "，"],
    "punctuator/full_shape/.": [".", "。"],
    "punctuator/half_shape/,": ["，", ","],
    "punctuator/half_shape/.": ["。", "."],
}
KEYS = {key: json.dumps(value, ensure_ascii=False) for key, value in PATCH_VALUES.items()}
ENTRY = re.compile(r'^  ["\']?(mason_punctuation/enabled|punctuator/(?:full_shape|half_shape)/[,.])["\']?\s*:')


def validate(cfg):
    if "punctuation_adaptive" in cfg and not isinstance(cfg["punctuation_adaptive"], bool):
        raise ValueError("中英标点自适应必须为开启或关闭。")


def schema_patch(cfg):
    validate(cfg)
    return dict(PATCH_VALUES) if cfg.get("punctuation_adaptive", False) else {}


def load(text):
    cfg = DEFAULTS.copy()
    match = re.search(r'(?m)^  ["\']?mason_punctuation/enabled["\']?\s*:\s*(true|false)\s*$', text)
    if match:
        cfg["punctuation_adaptive"] = match.group(1) == "true"
    return cfg


def build_yaml(existing, cfg):
    validate(cfg)
    enabled = cfg.get("punctuation_adaptive", False)
    lines = existing.splitlines()
    starts = [i for i, line in enumerate(lines) if line.strip() == BEGIN]
    ends = [i for i, line in enumerate(lines) if line.strip() == END]
    if len(starts) != len(ends) or len(starts) > 1 or (starts and ends[0] < starts[0]):
        raise ValueError("现有中英标点设置标记无效，原配置已保留。")
    if starts:
        del lines[starts[0]:ends[0] + 1]
    if not enabled:
        if not starts:
            return existing
        return "\n".join(lines).rstrip() + ("\n" if lines else "")

    collisions = [line for line in lines if ENTRY.match(line)]
    if collisions:
        raise ValueError("现有输入配置已自定义中英标点映射，无法安全启用自适应。")

    patches = [i for i, line in enumerate(lines) if re.fullmatch(r"patch:\s*(?:#.*)?", line)]
    if len(patches) > 1 or (not patches and re.search(r"(?m)^patch:", existing)):
        raise ValueError("现有输入配置的 patch 写法不能安全合并，原配置已保留。")
    if not patches:
        if lines and lines[-1].strip():
            lines.append("")
        lines.append("patch:")
        patches = [len(lines) - 1]
    start = patches[0] + 1
    end = start
    while end < len(lines) and (not lines[end].strip() or lines[end].startswith((" ", "#"))):
        end += 1
    block = [BEGIN] + ["  \"" + key + "\": " + value for key, value in KEYS.items()] + [END]
    lines[end:end] = block
    return "\n".join(lines).rstrip() + "\n"
