from pathlib import Path
import hashlib
import json
import shutil
import sys

sys.stdout.reconfigure(encoding="utf-8")
import argparse
import os
import subprocess
parser = argparse.ArgumentParser(description="Build Mason's runtime-only installation package.")
parser.add_argument("--output-dir", required=True)
parser.add_argument("--no-build", action="store_true")
parser.add_argument("--voice-model-dir", type=Path, help="Optional prepared Windows x64 offline speech bundle.")
args = parser.parse_args()
development = Path(__file__).resolve().parents[2]
stage = Path(args.output_dir).resolve()
if stage.exists():
    raise RuntimeError("Output directory already exists; preserve it and choose a new path.")
voice_model_names = (
    "sherpa-onnx-c-api.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll",
    "encoder.int8.onnx", "decoder.int8.onnx", "tokens.txt", "gtcrn_simple.onnx",
    "sherpa-onnx-LICENSE.txt", "onnxruntime-LICENSE.txt", "onnxruntime-ThirdPartyNotices.txt",
    "zipformer-model-README.md",
)
if args.voice_model_dir:
    missing = [name for name in voice_model_names if not (args.voice_model_dir / name).is_file()]
    if missing:
        raise RuntimeError(f"Incomplete offline speech bundle: {', '.join(missing)}")
version = json.loads((development / "_files/ui/project-info.json").read_text(encoding="utf-8-sig"))["version"]
if not args.no_build:
    powershell = Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    subprocess.run([str(powershell), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                    "-File", str(development / "_files/scripts/build_native_text.ps1"),
                    "-PackageDir", str(development), "-BuildDir", str(development / "build/native-text")],
                   creationflags=subprocess.CREATE_NO_WINDOW, check=True)
    # Python started under PowerShell 7 can pass incompatible Core modules
    # to Windows PowerShell 5.1. Resolve the inbox cmdlets from its own path.
    build_env = os.environ.copy()
    build_env["PSModulePath"] = os.pathsep.join([str(powershell.parent / "Modules"), build_env.get("PSModulePath", "")])
    for script in ("build_voice.ps1", "build_mobile.ps1", "build_settings.ps1", "build_installer.ps1"):
        subprocess.run([str(powershell), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                        "-File", str(development / "_files/scripts" / script)], env=build_env,
                       creationflags=subprocess.CREATE_NO_WINDOW, check=True)
assert not stage.exists(), "Preserve any existing runtime package; do not overwrite it."
ui_names = {
    "Mason.Settings.exe", "Mason.Settings.exe.config", "Mason.Deployer.exe", "Mason.Deployer.exe.config",
    "Mason.Server.exe", "Mason.Server.exe.config", "Mason.Compatibility.exe", "Mason.InputSetup.exe",
    "Mason.SileroVad.onnx", "Mason.SileroVad-LICENSE.txt",
    "Mason.Voice.exe", "Mason.Voice.exe.config", "NAudio.Core.dll", "NAudio.WinMM.dll", "NAudio-LICENSE.txt",
    "Mason.Mobile.exe", "QRCoder.dll", "QRCoder-LICENSE.txt",
    "Mason.NativeTools.dll", "Mason.ico", "default-appearance.yaml", "project-info.json"
}
script_names = {
    "settings_backend.py", "settings_core.py", "mason_paths.py", "fuzzy_settings.py", "correction_settings.py", "shuangpin_settings.py",
    "punctuation_settings.py", "dictionary_updater.py", "voice_pack.py",
    "github_updates.py", "application_updater.py", "update_state.py", "windows_notifications.py", "mason_notify.ps1",
    "cloud_controller.py", "cloud_worker.py", "dictionary_exporter.py", "dictionary_usage.py", "learning_history.py",
    "_migrate_layout.ps1", "_settings_entry.ps1", "_menu_protocol.ps1", "_apply_ui.ps1", "_tray_menu.ps1",
    "_native_ui.ps1", "_brand_windows.ps1", "_refresh_taskbar.ps1"
}
root_names = {"Mason.Install.exe", "Mason.Install.exe.config", "使用说明.md", "LICENSE", "THIRD_PARTY_NOTICES.md"}
kept, excluded = [], []


def include(relative):
    parts = relative.parts
    if len(parts) == 1:
        return relative.name in root_names
    if parts[0] != "_files":
        return False
    if len(parts) == 2:
        return relative.name == "weasel-0.17.4.0-installer.exe"
    if parts[1] == "rime":
        return relative.name not in {"README.md", "cangjie5.dict.yaml", "luna_pinyin.dict.yaml", "stroke.dict.yaml",
                                     "trigger.lua", "sougou.lua", "google.lua", "baidu.lua"}
    if parts[1] == "cloud":
        return False  # The asynchronous worker replaces the legacy native HTTP plugin.
    if parts[1] == "native":
        return parts[2] in {"x64", "x86"} and relative.name in {"Mason.Menu.dll", "Mason.dll"}
    if parts[1] == "scripts":
        return len(parts) == 3 and relative.name in script_names
    if parts[1] == "ui":
        return (len(parts) == 3 and relative.name in ui_names
                or len(parts) == 4 and parts[2] == "icons" and relative.name in {"appearance.svg", "input.svg", "guide.svg"}
                or len(parts) == 4 and parts[2] == "voice-licenses" and relative.name in voice_model_names[7:])
    return False


def sha(path):
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


for path in sorted(development.rglob("*")):
    if not path.is_file() or "__pycache__" in path.parts or path.suffix == ".pyc":
        continue
    relative = path.relative_to(development)
    if include(relative):
        target = stage / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, target)
        kept.append(dict(Path=relative.as_posix(), Sha256=sha(target), Bytes=target.stat().st_size))
    elif relative.as_posix() != "_files/install-manifest.json":
        excluded.append(dict(path=relative.as_posix(), bytes=path.stat().st_size))
if args.voice_model_dir:
    voice_target = stage / "_files/ui/voice-model-paraformer"
    voice_target.mkdir(parents=True)
    for name in voice_model_names:
        target = voice_target / name
        shutil.copy2(args.voice_model_dir / name, target)
        kept.append(dict(Path=target.relative_to(stage).as_posix(), Sha256=sha(target), Bytes=target.stat().st_size))
assert root_names <= {item["Path"] for item in kept}
assert all((stage / "_files/scripts" / name).is_file() for name in script_names)
assert all((stage / "_files/ui" / name).is_file() for name in ui_names)
assert (stage / "_files/weasel-0.17.4.0-installer.exe").is_file()
manifest = dict(Product="Mason", Version=version, Files=kept)
text = json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"
(stage / "_files/install-manifest.json").write_text(text, encoding="utf-8")
(development / "_files/install-manifest.json").write_text(text, encoding="utf-8")
assert not list(stage.rglob("*.cs")) and not list(stage.rglob("*.bat")) and not list(stage.rglob("build_*.ps1"))
assert not (stage / "_files/ui/Mason.Tray.exe").exists()
for path in (stage / "_files/scripts").glob("*.ps1"):
    assert ".cs')" not in path.read_text(encoding="utf-8-sig"), path.name
report = dict(status="prepared", version=version, kept_files=len(kept) + 1, excluded_files=len(excluded),
              excluded_bytes=sum(item["bytes"] for item in excluded), excluded=excluded,
              cleanup_method="allow-list copy; no file deletion", complete_engine_dictionary_cloud=True)
print(json.dumps({key: value for key, value in report.items() if key != "excluded"}, ensure_ascii=False))
