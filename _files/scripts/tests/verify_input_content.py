"""Run the installed Rime engine with fresh, private data and mock cloud replies."""
import argparse
import json
from pathlib import Path
import re
import shutil
import sys
import time
from rime_runtime import fixture,Rime
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import cloud_controller
import cloud_worker

parser=argparse.ArgumentParser()
parser.add_argument('--output',required=True)
parser.add_argument('--cloud',choices=('on','off'),required=True)
parser.add_argument('--emoji',choices=('on','off'),required=True)
args=parser.parse_args()
source=Path(__file__).resolve().parents[3]
app=Path(r'D:\Program Files (x86)\Mason')
root=Path(args.output)
user=root/'用户数据'
fixture(user,app,source)
shutil.copy2(source/'_files/rime/rime.lua',user/'rime.lua')
schema=user/'build/rime_frost.schema.yaml'
text=schema.read_text(encoding='utf-8')
text=re.sub(r'(?m)^    - ["\']?lua_(?:processor|translator)@\*?cloud_pinyin_(?:processor|translator)[^\n]*\n','',text)
text=text.replace('  processors:\n','  processors:\n    - "lua_processor@cloud_pinyin_processor"\n',1)
text=text.replace('  translators:\n','  translators:\n    - "lua_translator@cloud_pinyin_translator"\n',1)
for block in ('mason_cloud','mason_input'):
    text=re.sub(r'(?m)^'+block+r':\n(?:[ \t]+[^\n]*\n)*','',text)
text+='\nmason_cloud:\n  enabled: '+str(args.cloud=='on').lower()+'\nmason_input:\n  emoji: '+str(args.emoji=='on').lower()+'\n'
schema.write_text(text,encoding='utf-8')
cloud_controller.configure(user,args.cloud=='on')
cache=cloud_controller.paths(user)[1]
result={'cloud':args.cloud,'emoji':args.emoji,'window_shown':False}
rime=Rime(app/'程序',user)
def check(value,message):
    if not value:raise AssertionError(message)
def has_cloud(context):
    return any('\u2601\u2062' in item['comment'] for item in context['candidates'])
try:
    before=rime.type('nihaoshijie')
    check(not has_cloud(before),'Cloud appeared before an async result.')
    if args.cloud=='on':
        request=json.loads((cache/'request.json').read_text(encoding='utf-8'))
        check(request['input']=='nihaoshijie' and not request['cancel'],'Processor did not queue the latest input.')
        cloud_worker.publish(cache,request,['你好世界','测试云端结果','😂'])
        check(rime.key(0xffd5),'Private F24 did not refresh the composition.')
        after=rime.context()
        check(has_cloud(after),'Cloud result or its marker did not reach the candidate list.')
        check(after['candidates'][0]['text']==before['candidates'][0]['text'],'Cloud changed the local first candidate.')
        check('\u2601\u2062' in after['candidates'][0]['comment'],'Duplicate cloud word lost its badge.')
        check(sum(item['text']=='你好世界' for item in after['candidates'])==1,'Duplicate cloud word appeared twice.')
        check(any(item['text']=='测试云端结果' for item in after['candidates']),'Cloud word was not visible.')
        check(any(item['text']=='😂' for item in after['candidates'])==(args.emoji=='on'),
              'Cloud emoji ignored the emoji preference.')
        check(not rime.key(0xffd5),'Same result was refreshed twice.')
        result['async_refresh']=True
        result['cloud_candidates']=after['candidates']
        rime.clear();rime.type('nihaoshijie');rime.key(0xff56)
        navigated=rime.context()
        request=json.loads((cache/'request.json').read_text(encoding='utf-8'))
        cloud_worker.publish(cache,request,['不应插入的旧结果'])
        check(not rime.key(0xffd5),'Late cloud result changed an already navigated menu.')
        check(rime.context()['candidates']==navigated['candidates'],'Candidate navigation changed after late reply.')
        result['late_navigation_preserved']=True
        rime.clear();rime.type('huanying')
        check(not rime.key(0xffd5),'Old token was accepted for new input.')
        check(not has_cloud(rime.context()),'Old cloud word leaked into another input.')
        result['stale_reply_rejected']=True
        rime.clear()
        short_before=rime.type('roux')
        check(short_before['candidates'] and short_before['candidates'][0]['text']=='柔性','Unexpected local first candidate for roux.')
        request=json.loads((cache/'request.json').read_text(encoding='utf-8'))
        cloud_worker.publish(cache,request,['肉馅','其它云候选'])
        check(rime.key(0xffd5),'Short pinyin did not receive the cloud reply.')
        short_after=rime.context()
        check(short_after['candidates'] and short_after['candidates'][0]['text']=='柔性','Cloud replaced the complete local candidate for roux.')
        check(has_cloud(short_after),'The cloud reply no longer supplements short pinyin.')
        result['short_pinyin_keeps_local_first']=True
    else:
        check(not (cache/'request.json').exists(),'Disabled cloud generated a request.')
        result['no_cloud_request']=True
    rime.clear();rime.type('nihao')
    previous=rime.context()['preedit']
    check(not rime.key('t',4),'Ctrl+T remained intercepted.')
    check(rime.context()['preedit']==previous,'Ctrl+T changed the composition.')
    result['ctrl_t_passed_to_application']=True
    rime.clear();emoji=rime.type('xiaoku')
    visible=any(any(ord(char)>=0x1f000 for char in item['text']) for item in emoji['candidates'])
    check(visible==(args.emoji=='on'),'Emoji switch did not control actual candidates.')
    result['emoji_candidates']=emoji['candidates']
    examples={}
    for code in ('uufh','uubq','uujt','uusx','uuszq','uupk','uriyue','rj','rq','sj','xq','nl'):
        rime.clear();data=rime.type(code)
        examples[code]=[item['text'] for item in data['candidates'][:3]]
        if code.startswith('uu'):check(bool(data['candidates']),'Missing symbol code: '+code)
    check('明' in examples['uriyue'],'Radical lookup changed.')
    result['guide_examples']=examples
    for code in ('u','user','ubuntu','update'):
        for key in (0xff0d,0xff8d):
            rime.clear();rime.type(code);rime.key(key)
            check(rime.commit()==code,'An initial u was lost on Enter.')
    result['u_return_preserved']=True
    for code in ('shh','shid'):
        rime.clear();data=rime.type(code)
        check('\u2063' not in data['preedit'],'Legal abbreviation was marked as a typo: '+code)
    rime.clear();data=rime.type('nigapsuwo')
    check(data['candidates'] and data['candidates'][0]['text']=='你告诉我','Correction ranking regressed.')
    check('p\u2063' in data['preedit'],'Typo red marker regressed.')
    result['abbreviation_and_red_correction_preserved']=True
    result['status']='passed'
finally:
    rime.close()
    (root/'result.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(result,ensure_ascii=False,indent=2))
