"""Native settings window's JSON bridge. No GUI or third-party dependencies."""
import copy
import json
import os
from pathlib import Path
import subprocess
import sys
import urllib.request
import urllib.parse
import urllib.error
import traceback
import uuid
import mason_paths
import settings_core as core
import dictionary_updater
from dictionary_updater import read_update_state, state_text
import application_updater
import update_state
import windows_notifications
import cloud_controller
from dictionary_exporter import export_dictionary
from learning_history import learned_mappings


def emit(value):
    print(json.dumps(value, ensure_ascii=False), flush=True)


def state():
    rime_dir = core.get_rime_dir()
    return dict(cfg=core.load_config(rime_dir), rime_dir=rime_dir,
                weasel_dir=core.get_weasel_dir(), update_status=state_text(read_update_state(rime_dir)),
                update_flags=update_state.flags(rime_dir, project_info()['version']), **mason_paths.folders(__file__))


def validate(cfg):
    value = copy.deepcopy(core.DEFAULT_CONFIG)
    value.update({key: cfg[key] for key in value if key in cfg})
    value['ui_theme'] = value['ui_theme'] if value['ui_theme'] in ('system','light','dark') else 'light'
    value['radius'] = max(0, min(20, int(value['radius'])))
    value['fontsize'] = max(11, min(24, int(value['fontsize'])))
    value['horizontal'] = bool(value['horizontal'])
    core.fuzzy_settings.validate(value)
    core.correction_settings.validate(value)
    core.shuangpin_settings.validate(value)
    core.punctuation_settings.validate(value)
    for key in ('custom_bg','custom_fg','custom_hl'):
        if not core.re.fullmatch(r'#[0-9a-fA-F]{6}',value[key]):
            raise ValueError('颜色格式应为 #RRGGBB。')
    if not core.re.fullmatch(r'[A-Za-z0-9_\-]+',str(value['scheme'])):
        raise ValueError('主题名称格式无效。')
    return value


def project_info():
    info_path = Path(__file__).resolve().parent.parent / 'ui/project-info.json'
    return json.loads(info_path.read_text(encoding='utf-8-sig'))


def check_application_update():
    return application_updater.check(project_info())['message']


def notify_updates(rime_dir, app_dir):
    for kind in ('application', 'dictionary'):
        try:
            update_state.notify_once(rime_dir, kind, lambda item, version: windows_notifications.show(app_dir, rime_dir, item, version))
        except Exception as error:
            log_update_error('notification', error)


def log_update_error(action, error):
    try:
        root = Path(mason_paths.folders(__file__)['log_dir']) / '更新记录'
        path = root / (action + '-' + uuid.uuid4().hex[:12] + '.json')
        update_state.atomic_text(path, json.dumps({'action': action, 'time': update_state.now_text(),
                                                 'message': str(error), 'details': traceback.format_exc()},
                                                ensure_ascii=False, indent=2))
    except Exception:
        pass


def check_dictionary_availability(rime_dir, details=False):
    result = dictionary_updater.check_update(rime_dir, details=details)
    update_state.record(rime_dir, 'dictionary', result['release'], result['has_update'])
    return result


def confirmed_dictionary_release(rime_dir, payload):
    if 'tag' not in payload or not payload.get('cancel_token'):
        raise RuntimeError('请重新打开设置，检查并确认要更新的词库。')
    cached = (update_state.read(rime_dir).get('dictionary') or {}).get('release') or {}
    same_asset = str(payload.get('asset_id')) == str(cached.get('asset_id'))
    same_digest = payload.get('digest') and payload['digest'] == cached.get('digest')
    if payload['tag'] != cached.get('tag') or not (same_asset or same_digest):
        raise RuntimeError('词库发布信息已变化，请重新检查后更新。')
    return dictionary_updater.validate_release(cached)


def main():
    sys.stdout.reconfigure(encoding='utf-8')
    sys.stderr.reconfigure(encoding='utf-8')
    action = sys.argv[1] if len(sys.argv)>1 else 'state'
    try:
        payload = json.loads(sys.stdin.read() or '{}')
        if action in ('learned_words', 'forget_word'):
            user = Path(core.get_rime_dir())
            if not user.is_dir() or not core.get_weasel_dir():
                raise RuntimeError('请先安装麻绳输入法。')
            mappings = learned_mappings(user, payload['kind'], payload['word'] if action == 'forget_word' else None)
            words = list(dict.fromkeys(entry['word'] for entry in mappings))
            emit(dict(type='result', ok=True, data={'words': words, 'mappings': mappings}))
            return 0
        if action == 'download_voice_pack':
            import voice_pack
            user = Path(core.get_rime_dir())
            if not user.is_dir() or not core.get_weasel_dir():
                raise RuntimeError('请先安装 Mason 输入法。')
            voice_pack.install(user, progress=lambda item: emit(dict(type='progress', **item)))
            emit(dict(type='result', ok=True, message='语音包下载完成。'))
            return 0
        if action == 'download_voice_model':
            import voice_pack
            user = Path(core.get_rime_dir())
            if not user.is_dir() or not core.get_weasel_dir():
                raise RuntimeError('请先安装 Mason 输入法。')
            model = str(payload.get('model') or '')
            voice_pack.install_finalizer(user, model,
                progress=lambda item: emit(dict(type='progress', **item)))
            emit(dict(type='result', ok=True, message='离线校正模型下载完成。'))
            return 0
        if action in ('check_update', 'watch_updates', 'download_update', 'launch_update'):
            rime_dir = core.get_rime_dir()
            folders = mason_paths.folders(__file__)
            info = project_info()
            current_dictionary = read_update_state(rime_dir).get('release_tag', '')
            update_state.refresh_local(rime_dir, info['version'], current_dictionary)
            if action == 'check_update':
                result = application_updater.check(info)
                update_state.record(rime_dir, 'application', result['release'], result['has_update'])
                notify_updates(rime_dir, folders['app_dir'])
                emit(dict(type='result', ok=True, message=result['message'], data=result))
            elif action == 'download_update':
                result = application_updater.prepare(info, rime_dir, folders['app_dir'], str(payload['version']),
                    progress=lambda item: emit(dict(type='progress', **item)))
                emit(dict(type='result', ok=True, message='更新已下载并校验完成。', data=result))
            elif action == 'launch_update':
                result = application_updater.launch(rime_dir, folders['app_dir'], payload['prepared_path'], int(payload['settings_pid']))
                emit(dict(type='result', ok=True, message='正在打开覆盖升级窗口…', data=result))
            else:
                cloud_controller.ensure_worker(rime_dir, core.load_config(rime_dir)['cloud_enabled'])
                if update_state.claim_background_check(rime_dir):
                    for kind in ('application', 'dictionary'):
                        try:
                            if kind == 'application':
                                result = application_updater.check(info)
                                update_state.record(rime_dir, kind, result['release'], result['has_update'])
                            else:
                                check_dictionary_availability(rime_dir)
                        except Exception as error:
                            log_update_error('check-' + kind, error)
                notify_updates(rime_dir, folders['app_dir'])
                emit(dict(type='result', ok=True, data=update_state.flags(rime_dir, info['version'])))
            return 0
        initial = state()
        rime,weasel = initial['rime_dir'],initial['weasel_dir']
        if action=='state':
            cloud_controller.ensure_worker(rime, initial['cfg']['cloud_enabled'])
            emit(dict(type='result',ok=True,data=initial))
            return 0
        if not weasel or not os.path.isdir(rime):
            raise RuntimeError('请先运行 Mason.Install.exe 安装麻绳输入法。')
        message=''
        if action=='save':
            cfg=validate(payload['cfg'])
            cloud_controller.suspend(rime)
            try:
                if cfg['shuangpin_enabled'] or initial['cfg']['shuangpin_enabled']:
                    core.apply_input_schema(rime,weasel,cfg)
                else:
                    core.save_config(rime,cfg)
                    ok,error=core.deploy(weasel)
                    if not ok:
                        raise RuntimeError('设置已保存，部署未完成：'+error)
                    try:
                        core.refresh_candidate_appearance(rime,weasel)
                    except (OSError, RuntimeError, subprocess.SubprocessError) as error:
                        raise RuntimeError('设置已保存，候选窗刷新未完成：'+str(error)) from error
            finally:
                cloud_controller.resume(rime)
            message='设置已保存并应用'
        elif action=='deploy':
            ok,error=core.deploy(weasel)
            if not ok: raise RuntimeError(error)
            message='重新部署完成。'
        elif action=='check_dictionary':
            result = check_dictionary_availability(rime, details=True)
            emit(dict(type='result', ok=True, data=result))
            return 0
        elif action=='update':
            release = confirmed_dictionary_release(rime, payload)
            def before_dictionary_apply():
                cloud_controller.suspend(rime)
                core.stop_server(weasel)
            def after_dictionary_apply():
                try: core.start_server(weasel)
                finally: cloud_controller.resume(rime)
            with dictionary_updater.cancellation(payload.get('cancel_token')) as check_cancel:
                result = dictionary_updater.update_dictionary(
                    rime, weasel, deploy_fn=core.deploy, progress=lambda item: emit(dict(type='progress', **item)),
                    release_provider=lambda: release, before_apply=before_dictionary_apply,
                    after_apply=after_dictionary_apply, check_cancel=check_cancel)
            update_state.record(rime, 'dictionary', release, False)
            message=result.message
        elif action=='export':
            result=export_dictionary(rime,payload['target'],weasel,
                progress=lambda msg:emit(dict(type='progress',message=msg)))
            message=result['message']
        else:
            raise RuntimeError('不支持的操作。')
        emit(dict(type='result',ok=True,message=message,data=state()))
        return 0
    except dictionary_updater.UpdateCanceled as exc:
        emit(dict(type='result', ok=True, canceled=True, message=str(exc)))
        return 0
    except Exception as exc:
        if action in ('update', 'check_dictionary', 'check_update', 'watch_updates', 'download_update', 'launch_update'):
            log_update_error(action, exc)
        emit(dict(type='result',ok=False,message=str(exc)))
        return 1


if __name__=='__main__':
    sys.exit(main())
