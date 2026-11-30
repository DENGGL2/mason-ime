"""Cloud protocol and async races. No network or live input data is used."""
import json
from pathlib import Path
import struct
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import cloud_controller as control
import cloud_worker as worker


def packet(words):
    body=bytearray(20)
    struct.pack_into('<H',body,18,len(words))
    for word in words:
        encoded=word.encode('utf-16-le')
        body+=struct.pack('<H',len(encoded))+encoded+b'\0\0\0\0\0'
    body[0]=len(body)-2
    return bytes(body)


class CloudTests(unittest.TestCase):
    def test_provider_protocol_and_bad_packets(self):
        data=worker.serialize('nihao')
        self.assertEqual(data[1:8],b'\0\5\0\0\0\0\1')
        self.assertEqual(data[9:-1],b'nihao')
        self.assertEqual(data[0],15)
        checksum=0
        for value in data: checksum^=value
        self.assertEqual(checksum,0)
        self.assertEqual(worker.parse_response(packet(['你好','你好','您好'])),['你好','您好'])
        self.assertEqual(worker.parse_response(packet(['好\u2063坏','欢迎'])),['欢迎'])
        for value in (b'',packet(['你好'])[:-1],bytes([5])+b'\0'*21):
            with self.assertRaises(ValueError): worker.parse_response(value)
        for code in ('u','user','vtest','ab','12','a'*33,"x\nhi"):
            with self.assertRaises(ValueError): worker.serialize(code)

    def fixture(self,enabled):
        user=Path(tempfile.mkdtemp(prefix='mason-cloud-proof-'))/'用户数据'
        user.mkdir()
        control.configure(user,enabled)
        return user,control.paths(user)[1]

    def write(self,cache,token,code,cancel=False):
        control.atomic(cache/'request.json',json.dumps(dict(version=1,token=token,input=code,
                                                          cancel=cancel,created=time.time())))

    def wait(self,predicate):
        limit=time.monotonic()+3
        while time.monotonic()<limit:
            if predicate():return
            time.sleep(.02)
        self.fail('Private cloud worker did not reach the expected state.')

    def test_disabled_flag_never_calls_provider(self):
        user,cache=self.fixture(False)
        self.write(cache,'off','nihao')
        calls=[]
        worker.serve(user,provider=lambda code:calls.append(code))
        self.assertEqual(calls,[])
        self.assertFalse((cache/'reply.json').exists())

    def test_debounce_cache_cancel_and_stale_reply(self):
        user,cache=self.fixture(True)
        stop=threading.Event();entered=threading.Event();release=threading.Event();calls=[]
        def provider(code):
            calls.append(code)
            if code=='nihao':
                entered.set();release.wait(2)
            return ['欢迎' if code=='huanying' else '你好']
        thread=threading.Thread(target=worker.serve,args=(user,provider,stop),daemon=True)
        thread.start()
        try:
            self.write(cache,'short-1','niha')
            time.sleep(.08)
            self.write(cache,'old','nihao')
            self.wait(entered.is_set)
            self.assertEqual(calls,['nihao'])
            self.write(cache,'new','huanying');release.set()
            def received():
                try:return json.loads((cache/'reply.json').read_text(encoding='utf-8'))['token']=='new'
                except (OSError,ValueError):return False
            self.wait(received)
            self.assertEqual(json.loads((cache/'reply.json').read_text(encoding='utf-8'))['words'],['欢迎'])
            self.assertEqual(calls,['nihao','huanying'])
            self.write(cache,'cached','huanying')
            self.wait(lambda:(cache/'ready.ini').read_text().endswith('cached\n'))
            self.assertEqual(calls,['nihao','huanying'])
            self.write(cache,'cancelled','nihaoshijie',True)
            time.sleep(.30)
            self.assertEqual(calls,['nihao','huanying'])
        finally:
            stop.set();release.set();thread.join(2)
        self.assertFalse(thread.is_alive())

    def test_pause_recovery_without_a_config_file(self):
        user,_=self.fixture(False)
        control.suspend(user)
        self.assertEqual(control.runtime(user)['enabled'],'0')
        control.resume(user)
        self.assertEqual(control.runtime(user)['paused_pid'],'0')
        self.assertEqual(control.runtime(user)['enabled'],'0')

    def test_startup_reads_the_saved_switch_without_a_settings_save(self):
        user,cache=self.fixture(False)
        (user/'rime_frost.custom.yaml').write_text('patch:\n  mason_cloud/enabled: true\n',encoding='utf-8')
        with mock.patch.object(control,'worker_running',return_value=False),mock.patch.object(control.subprocess,'Popen') as launch:
            self.assertTrue(control.ensure_from_config(user))
            launch.assert_called_once()
        self.assertEqual(control.runtime(user)['enabled'],'1')
        (user/'rime_frost.custom.yaml').write_text('patch:\n  mason_cloud/enabled: false\n',encoding='utf-8')
        with mock.patch.object(control.subprocess,'Popen') as launch:
            self.assertFalse(control.ensure_from_config(user))
            launch.assert_not_called()

    def test_live_export_pause_prevents_startup_and_worker_marker_is_live(self):
        user,cache=self.fixture(True)
        (user/'rime_frost.custom.yaml').write_text('patch:\n  mason_cloud/enabled: true\n',encoding='utf-8')
        control.suspend(user)
        with mock.patch.object(control.subprocess,'Popen') as launch:
            control.ensure_from_config(user)
            launch.assert_not_called()
        import os
        control.register_worker(user,os.getpid())
        marker=(cache/'worker.ini').read_text(encoding='utf-8')
        self.assertIn('pid='+str(os.getpid()),marker)
        self.assertGreater(control.process_started(os.getpid()),0)
        control.register_worker(user,0)
        self.assertIn('pid=0',(cache/'worker.ini').read_text(encoding='utf-8'))
        control.configure(user,False)


if __name__=='__main__':unittest.main()
