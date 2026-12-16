"""scripts/moono: the crash zip's safe unpack, the Player.log summary, the memory lines, SDBM
names, the duplicate scoring, cdb's highlights, minidump and core notes read as bytes, and the
compare's spec and table. Synthetic fixtures only: no player's log or dump is kept here."""

import contextlib, io, os, stat, struct, subprocess, tempfile, unittest, zipfile
from unittest import mock

import helpers  # noqa: F401  (puts scripts/ on the path)

from moono_cli import clrmeta, compare, crashzip, dumps, dupes, logsummary, memory, sdbm
from moono_cli.common import Failure

LOG = """\
[engine] Moono starting: commit=f30395270c2163fd3f28fd59a5dec763bdbd1246 exe=%USERPROFILE%\\x\\OniMoono.exe game=D:\\Game .NET=10.0.13
[engine] start messages: zh (the game's language, zh_klei (kplayerprefs.yaml)), from x
[engine] install: game build 766087: playing version 2026.12.04.01 (installed: 2026.12.04.01)
[engine] sandbox: off (off)
[engine] option game tweaks on (default): fast-jobs, fast-sublimation
[engine] gc: Server GC with DATAS (up to 16 heaps), concurrent: the gc option is fast (default)
[engine] processors: 16 logical for this process (the game starts one job thread fewer)
[engine] ram: 32 GB in 2 of 4 slots: 2 × 16 GB DDR5 at 6000 MT/s, 1.35 V (rated 6000; above the standard 1.1 V: XMP/EXPO or overclocked), G Skill Intl F5-6000J3038F16G
[engine] d3d11: gpu option default: the device is made on NVIDIA GeForce RTX 5060 Ti (vendor 0x10de, device 0x2d04, luid e7e3, driver 32.0.16.2140)
[engine] renderer: OpenGL (Vulkan unavailable: it did not finish starting in an earlier run)
[engine] game tweak fast-jobs
[23:59:50.000] [2] [INFO] Build: U60-766087-SCRPAN (release)
SYSTEM INFO:
    Platform=WindowsPlayer
    OSname=Windows 11  (10.0.26200) 64bit
    CPUmodel=System Product Name (ASUS)
    CPUcount=16
    CPUtype=AMD Ryzen 7 9800X3D 8-Core Processor
    SystemMemoryMegs=32455
    GPUname=NVIDIA GeForce RTX 5060 Ti/PCIe/SSE2
    System Language=ChineseSimplified
[23:59:55.000] [2] [INFO] Falling Sand: Successfully loaded from path 'root' with content 'DLL'.
[23:59:55.100] [2] [INFO] Local Thing: Successfully loaded from path 'root' with content 'DLL'.
[23:59:56.000] [2] [INFO] Loading mod content DLL [Falling Sand:1855163252] (provides DLL)
[engine] mod stack probes: FallingSand.dll: 3 method(s) that can recurse raise a catchable stack overflow, as on Mono
[engine] loading animation: the load's phases took 0.47, 0.11 s
[engine] memory: cycle 803, game time 481,805 s, up 1 min, 0 min since load 1; process private 6.4 GB, working set 8.5 GB; system committed 33.4 GB of 50.9 GB, RAM 47.6 GB free, kernel pool 1.5 GB paged / 2.5 GB nonpaged; managed heap 2.9 GB (committed 3.5 GB, fragmented 570 MB; gen0 7 MB, gen1 103 MB, gen2 1.7 GB, LOH 885 MB, POH 190 MB); native: texels 623 MB, native arrays 0 KB, FMOD 331 MB; other native (SimDLL, mods, drivers, code) 2.4 GB; GPU asked for 3.8 GB (texture DXT5 2.4 GB)
[engine] memory counts: collections 181/157/83, GC paused 10.2 s, allocated 14.5 GB; finalizers pending 285, pinned 0; handles 9,120, GDI objects 40, USER objects 30, threads 110; engine objects 1,174,741, game objects 88,890, colony loads 1; duplicants 14, other brains 151, pickupables 13,264; taken in 0.04 ms
[00:00:10.000] [1] [INFO] something happened with element 1836671383
[engine] memory: cycle 804, game time 482,405 s, up 11 min, 10 min since load 2; process private 7.9 GB, working set 9.0 GB; system committed 40.1 GB of 50.9 GB, RAM 40.0 GB free; managed heap 3.1 GB (committed 3.8 GB, fragmented 500 MB); native: texels 623 MB, native arrays 0 KB; other native (SimDLL, mods, drivers, code) 2.6 GB
[engine] memory counts: collections 190/160/90; finalizers pending 2, pinned 0; fd table 512, threads 111; engine objects 1,200,000, game objects 90,000, colony loads 2; duplicants 14, pickupables 13,300
[00:00:20.500] [1] [INFO] Saving colony
[engine] native crash: 0xC0000005 access violation (reading 0x18) in SimDLL.dll+0x9F1CB (0.0.0.0, H:\\x\\SimDLL.dll) on thread 33936 (main)
[engine] native crash: managed:    at Grid+ElementIdxIndexer.get_Item(Int32)
[engine] native crash: managed:    at DissolvingAlgae.EvaluateEmissionCondition()
[engine] native crash: managed:    at OniMoono.Host.Program.Main(System.String[])
[engine] native crash: the process ended with 0xC0000005 (access violation)
[engine] native crash dump: %USERPROFILE%\\x\\crash-20261130-210949.dmp (6188 KB)
"""


class Summary(unittest.TestCase):
    def setUp(self):
        self.s = logsummary.summarize(LOG)

    def test_build_and_machine(self):
        s = self.s
        self.assertEqual(s['version'], '2026.12.04.01')
        self.assertEqual(s['commit'], 'f30395270c2163fd3f28fd59a5dec763bdbd1246')
        self.assertEqual(s['dotnet'], '10.0.13')
        self.assertEqual(s['game_build'], 'U60-766087-SCRPAN')
        self.assertEqual(s['os'], 'Windows 11  (10.0.26200) 64bit')
        self.assertEqual((s['cpu_vendor'], s['cpu_count'], s['machine']), ('AMD', '16', 'System Product Name (ASUS)'))
        self.assertEqual(s['ram_mb'], 32455)
        self.assertTrue(s['ram_sticks'].startswith('32 GB in 2 of 4 slots: 2 × 16 GB DDR5 at 6000 MT/s'))
        self.assertEqual((s['gpu'], s['gpu_driver']), ('NVIDIA GeForce RTX 5060 Ti', '32.0.16.2140'))

    def test_version_from_the_update_check(self):
        s = logsummary.summarize('[engine] update check: v2026.12.04.01 is out (this build is v2026.12.01.02)\n')
        self.assertEqual(s['version'], '2026.12.01.02')
        s = logsummary.summarize('[engine] update check: v2026.12.05.01 is the newest\n')
        self.assertEqual(s['version'], '2026.12.05.01')

    def test_session(self):
        s = self.s
        self.assertEqual(s['renderer'], 'OpenGL')
        self.assertIn('Vulkan unavailable', s['renderer_why'])
        self.assertEqual(s['sandbox'], 'off (off)')
        self.assertTrue(s['gc'].startswith('Server GC with DATAS'))
        self.assertTrue(s['language'].startswith('zh '))
        self.assertEqual(s['colony_loads'], 2)
        # 23:59:50 to 00:00:20.5, past midnight.
        self.assertAlmostEqual(s['session_seconds'], 30.5)

    def test_mods(self):
        m = self.s['mods']
        self.assertEqual(m['count'], 2)  # a Local mod has no Workshop ID
        self.assertEqual(m['workshop'], [('1855163252', 'Falling Sand')])

    def test_crash_record_and_last_lines(self):
        s = self.s
        self.assertEqual(len(s['crash_record']), 6)
        self.assertTrue(all(line.startswith('[engine] native crash') for line in s['crash_record']))
        self.assertEqual(s['last_lines'][-1], '[00:00:20.500] [1] [INFO] Saving colony')
        # Start-up noise and memory lines are not "last lines".
        self.assertFalse(any('game tweak' in line or 'memory' in line or 'stack probes' in line for line in s['last_lines']))

    def test_the_start_ups_crash_line_is_no_record(self):
        lines = ['[engine] native crashes: not recorded (this OniMoono is the .NET SDK\'s apphost)', '[engine] native crashes: recorded in this log']
        self.assertFalse(any(logsummary.CRASH_LINE.match(line) for line in lines))

    def test_exception_is_the_record_without_native_lines(self):
        text = 'a\n[12:00:00.000] [1] [ERROR] System.NullReferenceException: Object reference\n  at Foo.Bar()\n  at Baz.Qux()\nlater line\n'
        record = logsummary.crash_record(text.splitlines())
        self.assertEqual(len(record), 3)
        self.assertIn('NullReferenceException', record[0])


class MemoryLines(unittest.TestCase):
    def test_line_and_counts(self):
        lines = LOG.splitlines()
        pairs = memory.memory_lines(lines)
        self.assertEqual(len(pairs), 2)
        m, c = pairs[0]
        self.assertEqual(m['cycle'], 803)
        self.assertEqual(m['private'], 6_400_000_000)
        self.assertEqual(m['system_committed'], 33_400_000_000)
        self.assertEqual(m['commit_limit'], 50_900_000_000)
        self.assertEqual(m['nonpaged_pool'], 2_500_000_000)
        self.assertEqual(m['managed_committed'], 3_500_000_000)
        self.assertEqual(m['native_arrays'], 0)
        self.assertEqual(m['other_native'], 2_400_000_000)
        self.assertEqual(m['gpu'], 3_800_000_000)
        self.assertEqual((c['gen0'], c['handles'], c['gdi'], c['threads'], c['engine_objects'], c['loads']), (181, 9120, 40, 110, 1_174_741, 1))
        self.assertEqual((c['duplicants'], c['other_brains'], c['pickupables']), (14, 151, 13264))
        self.assertEqual(pairs[1][1]['handles'], 512)  # Linux's fd table

    def test_trend(self):
        t = memory.trend(memory.memory_lines(LOG.splitlines()))
        self.assertEqual(t['count'], 2)
        self.assertEqual(t['private'], {'first': 6_400_000_000, 'peak': 7_900_000_000, 'last': 7_900_000_000})
        self.assertEqual(t['up_minutes'], {'first': 1, 'last': 11})
        text = '\n'.join(memory.trend_text(t))
        self.assertIn('6.4 GB', text)
        self.assertIn('79% of its limit', text)
        self.assertIn('no memory lines', memory.trend_text(None)[0])

    def test_sizes(self):
        self.assertEqual(memory.size('1,234 MB'), 1_234_000_000)
        self.assertEqual(memory.size('0 KB'), 0)
        self.assertIsNone(memory.size('?'))
        self.assertEqual(memory.fmt(6_400_000_000), '6.4 GB')

    def test_samples(self):
        rows = [{'up': 10 * i, 'private': 1_000_000_000 + 60_000_000 * i, 'ws': 2_000_000_000, 'handles': 500 + i} for i in range(13)]
        rows.insert(0, {'game': None, 'el': 0})  # sampler.ps1's rows before the game
        s = memory.sample_summary(rows)
        self.assertEqual(s['samples'], 13)
        self.assertEqual(s['private']['peak'], 1_720_000_000)
        self.assertAlmostEqual(s['rate_mb_min'], 360, places=3)  # 60 MB every 10 s
        # sampler.ps1's shape: the game's numbers under "game".
        s2 = memory.sample_summary([{'el': 0, 'game': {'up': 0, 'private': 5, 'ws': 6, 'handles': 7}}])
        self.assertEqual(s2['handles']['last'], 7)


class Unpack(unittest.TestCase):
    def make_zip(self, entries):
        """ENTRIES: [(name, data, mode or None)]."""
        path = os.path.join(self.temp.name, 'crash.zip')
        with zipfile.ZipFile(path, 'w') as z:
            for name, data, mode in entries:
                info = zipfile.ZipInfo(name)
                if mode is not None:
                    info.external_attr = mode << 16
                z.writestr(info, data)
        return path

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.dest = os.path.join(self.temp.name, 'out', 'unpacked')

    def tearDown(self):
        self.temp.cleanup()

    def test_only_plain_files_inside_the_folder(self):
        path = self.make_zip(
            [
                ('Player.log', b'log', None),
                ('sub\\inner.txt', b'windows separators', None),
                ('../escape.txt', b'x', None),
                ('a/../../escape2.txt', b'x', None),
                ('/etc/abs.txt', b'x', None),
                ('C:/Windows/drive.txt', b'x', None),
                ('link', b'/etc/passwd', stat.S_IFLNK | 0o777),
                ('run.sh', b'#!/bin/sh\n', stat.S_IFREG | 0o755),
            ]
        )
        files, refused = crashzip.unpack(path, self.dest)
        names = sorted(os.path.relpath(f, self.dest) for f in files)
        self.assertEqual(names, ['Player.log', 'run.sh', os.path.join('sub', 'inner.txt')])
        self.assertEqual(sorted(n for n, _ in refused), sorted(['../escape.txt', 'a/../../escape2.txt', '/etc/abs.txt', 'C:/Windows/drive.txt', 'link']))
        self.assertFalse(os.path.exists(os.path.join(self.temp.name, 'escape.txt')))
        self.assertFalse(os.path.exists(os.path.join(self.temp.name, 'out', 'escape2.txt')))
        # Nothing comes out executable.
        self.assertFalse(os.stat(os.path.join(self.dest, 'run.sh')).st_mode & 0o111)

    def test_bomb_and_duplicate_names_are_refused(self):
        info = zipfile.ZipInfo('big.dmp')
        info.compress_type = zipfile.ZIP_DEFLATED
        path = os.path.join(self.temp.name, 'bomb.zip')
        with zipfile.ZipFile(path, 'w') as z:
            with z.open(info, 'w') as f:
                f.write(b'\0' * (2 << 20))
            z.writestr('dup.txt', b'1')
            z.writestr('dup.txt', b'2')
        with mock.patch.object(crashzip, 'BIG', 1 << 20):
            files, refused = crashzip.unpack(path, self.dest)
        reasons = dict(refused)
        self.assertIn('zip bomb', reasons['big.dmp'])
        self.assertEqual(reasons['dup.txt'], 'a second entry of that name')
        self.assertEqual([os.path.basename(f) for f in files], ['dup.txt'])

    def test_not_a_zip(self):
        path = os.path.join(self.temp.name, 'x.zip')
        with open(path, 'wb') as f:
            f.write(b'nope')
        with self.assertRaises(Failure):
            crashzip.unpack(path, self.dest)

    def test_targets(self):
        self.assertEqual(crashzip.parse_target('2026-12-05-612f4a81'), ('crash-id', '2026-12-05-612f4a81'))
        self.assertEqual(crashzip.parse_target('crashes#23'), ('issue', (crashzip.CRASHES_REPO, 23)))
        self.assertEqual(crashzip.parse_target('#177'), ('issue', (crashzip.REPO, 177)))
        self.assertEqual(crashzip.parse_target('177'), ('issue', (crashzip.REPO, 177)))
        self.assertEqual(crashzip.parse_target('https://github.com/tigin-backwards/oni-moono-crashes/issues/25'), ('issue', (crashzip.CRASHES_REPO, 25)))
        self.assertEqual(crashzip.parse_target('x/OniMoono-crash.zip')[0], 'path')
        with self.assertRaises(Failure):
            crashzip.parse_target('2026-13-05-612f4a81')

    def test_zips_named_in_issue_text(self):
        text = (
            'Uploaded privately for Moono\'s maintainers (crash ID 2026-12-05-e2ef8c2b)\n'
            '[OniMoono-crash-20261205-1613.zip](https://github.com/user-attachments/files/35905207/OniMoono-crash-20261205-1613.zip)\n'
            'see https://example.com/files/1/evil.zip'
        )
        self.assertEqual(
            crashzip.zips_in_text(text),
            [('crash-id', '2026-12-05-e2ef8c2b'), ('attachment', 'https://github.com/user-attachments/files/35905207/OniMoono-crash-20261205-1613.zip')],
        )


class Sdbm(unittest.TestCase):
    def test_the_games_hashes(self):
        # SimHashes.Water and SimHashes.Oxygen.
        self.assertEqual(sdbm.sdbm_lower('Water'), 1836671383)
        self.assertEqual(sdbm.sdbm_lower('WATER'), 1836671383)
        self.assertEqual(sdbm.sdbm_lower('Oxygen'), -1528777920)

    def test_index_and_lookup(self):
        # ASCII names, and a user string as an assembly's heap keeps it: a length byte, UTF-16.
        data = b'\x00Water\x00\x0d' + 'Oxygen'.encode('utf-16-le') + b'\x00\x00 WATER water'
        with tempfile.NamedTemporaryFile(delete=False) as f:
            f.write(data)
        try:
            index = sdbm.build_index([f.name])
        finally:
            os.remove(f.name)
        numbers = sdbm.candidate_numbers('element 1836671383, cell 123, Oxygen -1528777920 at 0x1836671383')
        self.assertEqual(numbers, [1836671383, -1528777920])
        self.assertEqual(sdbm.lookup(numbers, index), {1836671383: ['Water'], -1528777920: ['Oxygen']})


class Duplicates(unittest.TestCase):
    def issue(self, number, signature, details, title='Crash: x'):
        return {
            'number': number,
            'title': title,
            'state': 'OPEN',
            'url': f'u{number}',
            'body': f'**Signature**\n\n```text\n{signature}\n```\n\n**Details**\n\n```text\n{details}\n```',
        }

    def test_ranks_by_fault_frames_and_signature(self):
        mine = dupes.features(LOG, '0xC0000409 SimDLL.dll+0x9F1CB')
        issues = [
            self.issue(1, '0xC0000409 SimDLL.dll+0x9F1CB', 'in SimDLL.dll+0x9F1CB'),
            self.issue(2, 'other', 'at Grid+ElementIdxIndexer.get_Item(Int32)\nat DissolvingAlgae.EvaluateEmissionCondition()'),
            self.issue(3, 'other', 'in SimDLL.dll+0x1234'),
            self.issue(4, 'other', 'at OniMoono.Host.Program.Main(System.String[])'),
        ]
        found = dupes.find(mine, exclude={('r', 3)}, repos=('r',), load=lambda repo: issues)
        self.assertEqual([f['number'] for f in found], [1, 2])
        self.assertIn('same signature', found[0]['reasons'])
        self.assertIn('frames Grid+ElementIdxIndexer.get_Item, DissolvingAlgae.EvaluateEmissionCondition', found[1]['reasons'])

    def test_issue_naming_a_crash_id(self):
        issues = [self.issue(7, 's', 'd') | {'body': 'Crash zip: OniMoono-crash-2026-12-05-612f4a81.zip (release crashes-2026-12)'}]
        self.assertEqual(dupes.issue_naming('2026-12-05-612f4a81', load=lambda repo: issues)['number'], 7)


CDB = """\
FAILURE_BUCKET_ID:  APPLICATION_HANG_cfffffff_coreclr.dll!SVR::gc_heap::wait_for_gc_done
SYMBOL_NAME:  coreclr!SVR::gc_heap::wait_for_gc_done+52
==== main thread
ntdll!NtWaitForSingleObject+0x14:
Call Site
ntdll!NtWaitForSingleObject
coreclr!SVR::gc_heap::wait_for_gc_done
0x0
==== gc
coreclr!SVR::gc_heap::gc_started : 1 [Type: int]
coreclr!SVR::gc_t_join [Type: SVR::t_join]
        [+0x0a0] joined_p         : 0 [Type: int]
        [+0x104] r_join_lock      : 15 [Type: int]
==== runaway
 User Mode Time
  Thread       Time
    0:1d3c     0 days 0:00:05.609
    7:3c4      0 days 0:00:02.359
==== handles
ERROR: !handle: extension exception 0x80004002.
"""


# A busy hang: the main thread's top frames are managed code cdb can't name (0x0); SOS's
# !clrstack names them.
CDB_BUSY = """\
FAILURE_BUCKET_ID:  APPLICATION_HANG_BusyHang_cfffffff_coreclr.dll!CallDescrWorkerInternal
==== main thread
00007ffd`951b4efd 498b4f08        mov     rcx,qword ptr [r15+8]
Call Site
0x0
0x0
coreclr!CallDescrWorkerInternal
==== managed stack
SOS_HOSTING: Fail to create hosting delegate 80070002
OS Thread Id: 0x3fb8 (0)
        Child SP               IP Call Site
000000CE97AFCB30 00007FFD951B4EFD AttachableBuilding.GetAttachedAbove(AttachableBuilding, System.Collections.Generic.List`1<UnityEngine.GameObject> ByRef)
000000CE97AFCBC0 00007FFD98BEA35D AttachableBuilding.OnCleanUp() [C:\\src\\Game\\AttachableBuilding.cs @ 186]
000000CE97AFCC50 00007FFD94827536 KMonoBehaviour.OnDestroy()
000000CE97AFCC90 00007FFD93EC5C63 OniMoono.Engine.Messages.Send(UnityEngine.Object)
000000CE97AFEB60 00007ffdeccc3b73 [DebuggerU2MCatchHandlerFrame: 000000ce97afeb60]
==== managed threads
ThreadCount:      85
==== gc
"""

# A waiting hang (the main thread in a P/Invoke under managed code), and a dump without the
# runtime's data.
CDB_WAIT = """\
==== main thread
Call Site
ntdll!NtWaitForMultipleObjects
coreclr!Monitor_Wait
==== managed stack
        Child SP               IP Call Site
00000072A117DC70 00007ff9c59d6f34 [InlinedCallFrame: 00000072a117dc70] System.Threading.Monitor.<Wait>g____PInvoke|24_0(System.Runtime.CompilerServices.ObjectHandleOnStack, Int32)
00000072A117DC70 00007ff8ea225548 [InlinedCallFrame: 00000072a117dc70] System.Threading.Monitor.<Wait>g____PInvoke|24_0(System.Runtime.CompilerServices.ObjectHandleOnStack, Int32)
00000072A117DC40 00007FF8EA225548 OniMoono.Desktop.Gl.GlWorker.Submit()
==== gc
"""

CDB_NO_DATA = """\
==== main thread
Call Site
0x0
==== managed stack
SOS_HOSTING: ICLRRuntimeHost::ExecuteInDefaultAppDomain failed 80070002
Unable to walk the managed stack. The current thread is likely not a
Failed to start stack walk: 80131c49
==== managed threads
Failed to request ThreadStore
"""


# A dump written from the runtime's fatal-error path (before the host captured faults itself):
# no exception context, the breakpoint's bucket, and the fault's context saved in the
# FaultingExceptionFrame on the faulting thread.
CDB_SAVED_FAULT = """\
==== exception
Minidump doesn't have an exception context
Unable to get exception context, HRESULT 0x80004002
Call Site
ntdll!NtWriteFile
coreclr!EEPolicy::HandleFatalError
coreclr!HandleManagedFault
==== managed stack
Minidump doesn't have an exception context
OS Thread Id: 0x5b00 (0)
        Child SP               IP Call Site
0000005BB82FAF80 00007FFD8DF30366 System.Runtime.EH.DispatchEx(System.Runtime.StackFrameIterator ByRef, ExInfo ByRef)
0000005BB82FB250 00007ffdddad3b73 [FaultingExceptionFrame: 0000005bb82fb250] 
0000005BB82FD560 00007FFD8DE9BCD0 OniMoono.Engine.ComponentLayout.Compute(Int32, System.Type)
0000005BB82FD5F0 00007FFD8FAB8F6D Assembly_CSharp!<unknown method>
0000005BB82FD8A0 00007FFD8FAFF963 OniMoono.Engine.Lifecycle.Invoke(System.Action`1<UnityEngine.MonoBehaviour>, UnityEngine.MonoBehaviour)
==== managed threads
 DBG   ID     OSID ThreadOBJ           State GC Mode     GC Alloc Context                  Domain           Count Apt Exception
   3    1     1008 000001F6CEDCE190    21220 Preemptive  000001F79C800268:000001F79C802030 000001F6D046C2E0 -00001 Ukn (Finalizer) 
   0    2     5b00 000001F6CD2C8830    2a020 Cooperative 000001F792D85750:000001F792D864B0 000001F6D046C2E0 -00001 Ukn System.AccessViolationException 000001f792d854b0
==== analyze
FAILURE_BUCKET_ID:  BREAKPOINT_80000003_ucrtbase.dll!write_nolock
SYMBOL_NAME:  ucrtbase!write_nolock+105
==== runaway
    0:5b00     0 days 1:41:37.828
"""

CDB_SAVED_FAULT_PASS = """\
==== fault context
rax=000001f70fd91b88 rbx=000001f68046d2d8 rcx=000001f6804bb878
rip=00007ffd8de9bcd0 rsp=0000005bb82fd560 rbp=0000005bb82fd5e0
OniMoono_UnityEngine!OniMoono.Engine.ComponentLayout.Compute(Int32, System.Type)+0xc802020:
00007ffd`8de9bcd0 4c8b4258        mov     r8,qword ptr [rdx+58h] ds:0dffcf0b`00000058=????????????????
Call Site
OniMoono_UnityEngine!OniMoono.Engine.ComponentLayout.Compute(Int32, System.Type)
Assembly_CSharp!Unknown
OniMoono_UnityEngine!OniMoono.Engine.Lifecycle.Invoke(System.Action`1<UnityEngine.MonoBehaviour>, UnityEngine.MonoBehaviour)
==== method 00007ffd8fab8f6d
MethodDesc:   00007ffd7fc52fe0
Method Name:          UNKNOWN
mdToken:              0000000006007F52
"""

# A fault pass on a fault still on its thread's stack (the BGC's null method table read).
CDB_DISPATCHED_PASS = """\
==== fault context
rax=000001d529f1e188 rbx=000001d450eec330 rcx=0000000000000001
rip=00007fff13393cc3 rsp=000000af6317f550 rbp=0000000001000210
coreclr!MethodTable::GetFlag [inlined in coreclr!SVR::gc_heap::background_mark_simple1+0x193]:
00007fff`13393cc3 8b0f            mov     ecx,dword ptr [rdi] ds:00000000`00000000=????????
Call Site
coreclr!MethodTable::GetFlag
coreclr!SVR::gc_heap::background_mark_simple1
coreclr!SVR::gc_heap::bgc_thread_function
"""


# The 2026.12.15.02 dump (a background GC's fault, no exception stream): local only, never
# committed (crash zips hold players' files).
def local_crash_file(*parts):
    """PARTS under out/crash-zips of this checkout, else of the main one (a worktree's)."""
    root = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..')
    roots = [root]
    with contextlib.suppress(OSError, subprocess.SubprocessError):
        common = subprocess.run(['git', 'rev-parse', '--git-common-dir'], cwd=root, capture_output=True, text=True, timeout=10).stdout.strip()
        if common:
            roots.append(os.path.dirname(os.path.abspath(os.path.join(root, common))))
    found = [os.path.join(r, 'out', 'crash-zips', *parts) for r in roots]
    return next((f for f in found if os.path.exists(f)), found[0])


LOCAL_BGC_DUMP = local_crash_file('2026-12-16-e555e7bf', 'unpacked', 'crash-20261216-140849.dmp')


def synthetic_minidump(code=0xC0000005, rip=0x7FF600001234, target=0, stream_code=None, stack_copy=False):
    """A minidump with a system info stream (x64), a module list (one module at 0x7FF600000000),
    a thread list of two threads (the main one, then one whose stack holds a
    KiUserExceptionDispatcher frame: CONTEXT at its stack pointer + 0x100, the fault's record
    0x4F0 above it) and the stacks in a memory list (STACK_COPY: in the thread list's own
    descriptor), with an exception stream of STREAM_CODE on the main thread when given."""
    stack_base, stack_size, frame_at = 0x5000_0000, 0x2000, 0x100
    main_stack = bytes(0x100)
    stack = bytearray(stack_size)
    struct.pack_into('<I', stack, frame_at + 0x30, 0x10001F)  # CONTEXT_AMD64 | CONTEXT_ALL
    struct.pack_into('<Q', stack, frame_at + 0x98, stack_base + 0x1800)  # the fault's rsp
    struct.pack_into('<Q', stack, frame_at + 0xF8, rip)
    struct.pack_into('<IIQQI', stack, frame_at + 0x4F0, code, 0, 0, rip, 2)
    struct.pack_into('<QQ', stack, frame_at + 0x4F0 + 0x20, 0, target)
    # A stale frame below the thread's stack pointer (+0x80): no fault of now.
    struct.pack_into('<I', stack, 0x30, 0x10001F)
    struct.pack_into('<Q', stack, 0x98, stack_base + 0x1800)
    struct.pack_into('<Q', stack, 0xF8, rip + 1)
    struct.pack_into('<IIQQI', stack, 0x4F0, 0xC0000005, 0, 0, rip + 1, 2)
    thread_context = bytearray(0x4D0)
    struct.pack_into('<Q', thread_context, 0x98, stack_base + 0x80)  # the dispatcher's thread, in a wait
    main_context = bytearray(0x4D0)
    struct.pack_into('<Q', main_context, 0x98, 0x6000_0000)
    name = 'C:\\x\\coreclr.dll'.encode('utf-16-le')
    sysinfo = struct.pack('<HHHBBIIIIIHH', 9, 0, 0, 12, 1, 10, 0, 26300, 2, 0, 0, 0) + bytes(24)
    blobs, at = [], 32 + 12 * 6

    def place(data):
        nonlocal at
        offset = at
        blobs.append(data)
        at += len(data)
        return offset

    sys_rva = place(sysinfo)
    name_rva = place(struct.pack('<I', len(name)) + name)
    modules = struct.pack('<I', 1) + struct.pack('<QIIII', 0x7FF600000000, 0x100000, 0, 0, name_rva) + bytes(108 - 24)
    mod_rva = place(modules)
    main_ctx_rva, ctx_rva = place(bytes(main_context)), place(bytes(thread_context))
    main_stack_rva, stack_rva = place(main_stack), place(bytes(stack))
    threads = struct.pack('<I', 2)
    threads += struct.pack('<IIIIQQIIII', 100, 0, 0x20, 0, 0, 0x6000_0000, len(main_stack), 0, 0x4D0, main_ctx_rva)
    threads += struct.pack('<IIIIQQIIII', 200, 0, 0x20, 0, 0, stack_base, stack_size, stack_rva if stack_copy else 0, 0x4D0, ctx_rva)
    thr_rva = place(threads)
    memory = struct.pack('<I', 2) + struct.pack('<QII', 0x6000_0000, len(main_stack), main_stack_rva)
    # The dispatcher thread's stack in two adjacent ranges, as a dump's memory list may hold it.
    memory += struct.pack('<QII', stack_base, stack_size, stack_rva)
    mem_rva = place(memory)
    streams = [(7, len(sysinfo), sys_rva), (4, len(modules), mod_rva), (3, len(threads), thr_rva), (5, len(memory), mem_rva)]
    if stream_code is not None:
        exc = struct.pack('<II', 100, 0) + struct.pack('<IIQQII', stream_code, 0, 0, 0, 0, 0) + bytes(120) + struct.pack('<II', 0x4D0, main_ctx_rva)
        streams.append((6, len(exc), place(exc)))
    while len(streams) < 6:
        streams.append((0, 0, 0))
    head = struct.pack('<IIIIIIQ', 0x504D444D, 0xA793, 6, 32, 0, 0, 0) + b''.join(struct.pack('<III', *t) for t in streams)
    return head + b''.join(blobs)


class Debugger(unittest.TestCase):
    def test_highlights(self):
        h = dumps.cdb_highlights(CDB)
        self.assertIn('FAILURE_BUCKET_ID: APPLICATION_HANG_cfffffff_coreclr.dll!SVR::gc_heap::wait_for_gc_done', h)
        self.assertIn('main thread (top 15 of 2 frames):', h)
        self.assertIn('  coreclr!SVR::gc_heap::wait_for_gc_done', h)
        self.assertIn('  coreclr!SVR::gc_heap::gc_started : 1', h)
        self.assertIn('  [+0x104] r_join_lock      : 15', h)
        self.assertIn('  0:1d3c     0 days 0:00:05.609', h)
        self.assertTrue(any(line.startswith('handles: ERROR') for line in h))

    def test_commands(self):
        hang = dumps.cdb_commands(True, 7484)
        self.assertIn('~~[0x1d3c]s', hang)
        self.assertIn('dx -r2 coreclr!SVR::gc_t_join', hang)
        self.assertIn('!analyze -v', dumps.cdb_commands(False))
        self.assertFalse(any('clrstack' in c for c in hang))

    def test_commands_with_sos(self):
        hang = dumps.cdb_commands(True, 7484, 'C:\\T\\moonosos.dll', 'C:\\T\\symbols')
        self.assertLess(hang.index('.cordll -ve -u -lp C:\\T\\symbols'), hang.index('.load C:\\T\\moonosos.dll'))
        at = hang.index('.echo ==== managed stack')
        self.assertEqual(hang[at + 1 : at + 3], ['~~[0x1d3c]s', '!moonosos.clrstack'])
        self.assertIn('!moonosos.clrthreads', hang)
        crash = dumps.cdb_commands(False, None, 'C:\\T\\moonosos.dll', 'C:\\T\\symbols')
        at = crash.index('.echo ==== managed stack')
        self.assertEqual(crash[at + 1 : at + 3], ['.ecxr', '!moonosos.clrstack'])

    def test_busy_hang_in_managed_code(self):
        h = dumps.cdb_highlights(CDB_BUSY, True)
        self.assertEqual(
            h[0],
            'busy hang in managed code: AttachableBuilding.GetAttachedAbove <- AttachableBuilding.OnCleanUp <- KMonoBehaviour.OnDestroy <- OniMoono.Engine.Messages.Send',
        )
        self.assertIn('managed stack (top 15 of 4 frames):', h)
        self.assertIn('  AttachableBuilding.OnCleanUp() (AttachableBuilding.cs:186)', h)
        self.assertFalse(any('DebuggerU2MCatchHandlerFrame' in line for line in h))

    def test_waiting_hang_and_no_runtime_data(self):
        h = dumps.cdb_highlights(CDB_WAIT, True)
        self.assertEqual(
            h[0], 'hang, the main thread waiting in managed code: System.Threading.Monitor.<Wait>g____PInvoke|24_0 <- OniMoono.Desktop.Gl.GlWorker.Submit'
        )
        self.assertIn('managed stack (top 15 of 2 frames):', h)
        # ReadyToRun code at the top: cdb names it, and the hang is busy all the same.
        r2r = CDB_WAIT.replace('ntdll!NtWaitForMultipleObjects\ncoreclr!Monitor_Wait', 'OniMoono_TestHooks!OniMoono.Host.TestHang.Spin')
        self.assertTrue(dumps.cdb_highlights(r2r, True)[0].startswith('busy hang in managed code: '))
        h = dumps.cdb_highlights(CDB_NO_DATA, True)
        self.assertEqual(h[0], "managed stack: none read: the dump lacks the runtime's data (SOS: Failed to start stack walk: 80131c49)")
        self.assertEqual(dumps.cdb_highlights(CDB)[0], 'FAILURE_BUCKET_ID: APPLICATION_HANG_cfffffff_coreclr.dll!SVR::gc_heap::wait_for_gc_done')

    def test_saved_fault(self):
        fault = dumps.saved_fault(dumps.cdb_parts(CDB_SAVED_FAULT))
        self.assertEqual((fault['thread'], fault['frame']), (0x5B00, 0x5BB82FB250))
        self.assertEqual(dumps.unnamed_ips(fault), ['00007ffd8fab8f6d'])
        commands = dumps.fault_commands(fault, 'C:\\T\\moonosos.dll', 'C:\\T\\symbols')
        self.assertEqual(commands[1:5], ['~~[0x5b00]s', '.echo ==== fault context', '.cxr 0x5bb82fb270', 'kc 40'])
        self.assertIn('!moonosos.ip2md 0x00007ffd8fab8f6d', commands)
        named = {('Assembly_CSharp', 0x06007F52): 'KMonoBehaviour.Spawn'}
        h = dumps.cdb_highlights(CDB_SAVED_FAULT, False, CDB_SAVED_FAULT_PASS, lambda module, token: named.get((module, token)))
        self.assertEqual(
            h[0],
            "faulting thread's managed stack: OniMoono.Engine.ComponentLayout.Compute <- Assembly_CSharp!KMonoBehaviour.Spawn <- OniMoono.Engine.Lifecycle.Invoke",
        )
        self.assertTrue(h[1].startswith('fault: System.AccessViolationException on thread 5b00'))
        self.assertIn(
            'FAILURE_BUCKET_ID: c0000005_OniMoono_UnityEngine!OniMoono.Engine.ComponentLayout.Compute (the dump\'s own: BREAKPOINT_80000003_ucrtbase.dll!write_nolock)',
            h,
        )
        self.assertIn('faulting instruction: mov r8,qword ptr [rdx+58h] ds:0dffcf0b`00000058=????????????????', h)
        self.assertIn('  Assembly_CSharp!KMonoBehaviour.Spawn (token 0x06007f52)', h)
        self.assertFalse(any('HandleFatalError' in line or 'SYMBOL_NAME' in line for line in h))
        self.assertIn('  0:5b00     0 days 1:41:37.828', h)
        # Without the fault pass, or without a context in it, the dump's own lines as before.
        self.assertIn('FAILURE_BUCKET_ID: BREAKPOINT_80000003_ucrtbase.dll!write_nolock', dumps.cdb_highlights(CDB_SAVED_FAULT, False))
        self.assertIn('FAILURE_BUCKET_ID: BREAKPOINT_80000003_ucrtbase.dll!write_nolock', dumps.cdb_highlights(CDB_SAVED_FAULT, False, '==== fault context\n'))
        # A dump with the fault's own exception context is no saved fault, frame or not.
        with_context = CDB_SAVED_FAULT.replace("Minidump doesn't have an exception context", 'rax=0000000000000000')
        self.assertIsNone(dumps.saved_fault(dumps.cdb_parts(with_context)))
        self.assertIsNone(dumps.saved_fault(dumps.cdb_parts(CDB)))

    def info_of(self, data):
        with tempfile.NamedTemporaryFile(delete=False, suffix='.dmp') as f:
            f.write(data)
        try:
            return dumps.minidump_info(f.name)
        finally:
            os.remove(f.name)

    def test_dispatched_fault_without_an_exception_stream(self):
        # A fault the runtime ended the process for from inside its vectored handler: the dump
        # has no exception, and the fault is on the faulting thread's stack, not the main one's.
        for copy in (False, True):
            info = self.info_of(synthetic_minidump(target=0, stack_copy=copy))
            self.assertNotIn('exception_code', info)
            self.assertEqual(len(info['dispatched']), 1)
            fault = info['dispatched'][0]
            self.assertEqual((fault['thread'], fault['code'], fault['module']), (200, '0xC0000005', 'coreclr.dll+0x1234'))
            self.assertEqual((fault['access'], fault['target'], fault['context']), ('reading', '0x0', 0x5000_0100))
        self.assertEqual(
            dumps.fault_line(fault),
            "0xC0000005 (reading 0x0) at coreclr.dll+0x1234 on thread 200 (0xc8; its context at 0x50000100, KiUserExceptionDispatcher's frame)",
        )
        # A breakpoint as the dump's exception (the fatal-error path's) is no fault either.
        self.assertEqual(self.info_of(synthetic_minidump(stream_code=0x80000003))['dispatched'][0]['thread'], 200)
        # A dump with a fault of its own is taken as it is; a record whose address is not the
        # context's instruction, or a breakpoint, is no dispatched fault.
        self.assertNotIn('dispatched', self.info_of(synthetic_minidump(stream_code=0xC0000005)))
        self.assertNotIn('dispatched', self.info_of(synthetic_minidump(code=0x80000003)))

    def test_dispatched_fault_pass(self):
        info = self.info_of(synthetic_minidump())
        fault = dumps.dispatched_fault(info)
        self.assertEqual(dumps.fault_commands(fault)[1:5], ['~~[0xc8]s', '.echo ==== fault context', '.cxr 0x50000100', 'kc 40'])
        self.assertIsNone(dumps.dispatched_fault({}))
        h = dumps.cdb_highlights(CDB_SAVED_FAULT, False, CDB_DISPATCHED_PASS, None, fault)
        self.assertTrue(h[0].startswith('fault: 0xC0000005 (reading 0x0) at coreclr.dll+0x1234 on thread 200'))
        self.assertIn("FAILURE_BUCKET_ID: c0000005_coreclr!MethodTable::GetFlag (the dump's own: BREAKPOINT_80000003_ucrtbase.dll!write_nolock)", h)
        self.assertIn('  coreclr!SVR::gc_heap::background_mark_simple1', h)
        # The main thread's managed stack (the dump's own .ecxr) is not the fault's.
        self.assertFalse(any("faulting thread's managed stack" in line for line in h))

    @unittest.skipUnless(os.path.exists(LOCAL_BGC_DUMP), 'the 2026-12-16-e555e7bf crash zip is not unpacked here (local only)')
    def test_dispatched_fault_in_a_bgc_dump(self):
        info = dumps.minidump_info(LOCAL_BGC_DUMP)
        self.assertNotIn('exception_code', info)
        fault = info['dispatched'][0]
        self.assertEqual((fault['thread'], fault['code'], fault['module'], fault['target']), (0x3BF8, '0xC0000005', 'coreclr.dll+0xB3CC3', '0x0'))

    def test_method_names_from_metadata(self):
        import glob

        found = sorted(glob.glob(os.path.expanduser('~/.dotnet/shared/Microsoft.NETCore.App/*/System.Private.CoreLib.dll')))
        if not found:
            self.skipTest('no .NET runtime here')
        names = clrmeta.method_names(found[-1], range(0x06000001, 0x06010000))
        self.assertIn('System.String.Concat', names.values())
        self.assertIn('System.Collections.Generic.List`1+Enumerator.MoveNext', names.values())
        # The host's rewritten order (nested types after their own) names the same methods.
        rewritten = clrmeta.method_names(found[-1], names, True)
        self.assertEqual(sorted(rewritten.values()), sorted(names.values()))
        self.assertEqual(clrmeta.method_names(found[-1], [0x02000001, 0x06FFFFFF]), {})

    def test_installed_sos(self):
        with tempfile.TemporaryDirectory() as home, tempfile.TemporaryDirectory() as users:
            self.assertIsNone(dumps.installed_sos(home, users))
            store = os.path.join(home, '.dotnet', 'tools', '.store')
            for tool, version in (('dotnet-dump', '9.0.13'), ('dotnet-dump', '10.0.750501'), ('dotnet-sos', '9.1.0')):
                folder = os.path.join(store, tool, version, tool, version, 'tools', 'net8.0', 'any', 'win-x64')
                os.makedirs(folder)
                open(os.path.join(folder, 'sos.dll'), 'wb').close()
            self.assertIn(os.sep.join(['dotnet-dump', '10.0.750501', 'tools']), dumps.installed_sos(home, users))
            mine = os.path.join(users, 'someone', '.dotnet', 'sos')
            os.makedirs(mine)
            open(os.path.join(mine, 'sos.dll'), 'wb').close()
            self.assertEqual(dumps.installed_sos(home, users), os.path.join(mine, 'sos.dll'))

    def test_fetched_sos_takes_win_x64_alone(self):
        package = io.BytesIO()
        with zipfile.ZipFile(package, 'w') as z:
            z.writestr('tools/net8.0/any/win-x64/sos.dll', b'MZ sos')
            z.writestr('tools/net8.0/any/win-x64/Microsoft.DiaSymReader.Native.amd64.dll', b'MZ dia')
            z.writestr('tools/net8.0/any/linux-x64/libsosplugin.so', b'ELF')
            z.writestr('tools/net8.0/any/win-x64/../../../../evil.dll', b'MZ')
            z.writestr('tools/net8.0/any/win-x64/sub/deeper.dll', b'MZ')
        with tempfile.TemporaryDirectory() as cache, mock.patch('urllib.request.urlopen', return_value=io.BytesIO(package.getvalue())) as get:
            sos = dumps.fetched_sos(cache, '1.2.3')
            with open(sos, 'rb') as f:
                self.assertEqual(f.read(), b'MZ sos')
            self.assertEqual(sorted(os.listdir(os.path.dirname(sos))), ['.complete', 'Microsoft.DiaSymReader.Native.amd64.dll', 'sos.dll'])
            self.assertIn('/dotnet-sos/1.2.3/dotnet-sos.1.2.3.nupkg', get.call_args[0][0].full_url)
            dumps.fetched_sos(cache, '1.2.3')
            self.assertEqual(get.call_count, 1)

    def test_minidump_streams(self):
        # A minidump with a system info stream (x86 CPU information) and a comment.
        comment = 'hang: main thread 7484'.encode('utf-16-le')
        sysinfo = struct.pack('<HHHBBIIIIIHH', 9, 0, 0, 16, 1, 10, 0, 26200, 2, 0, 0, 0)
        sysinfo += struct.pack('<III', *struct.unpack('<III', b'AuthenticAMD')) + struct.pack('<III', 0x00B40F40, 0, 0)
        header_size, dir_size = 32, 12 * 2
        sys_rva = header_size + dir_size
        com_rva = sys_rva + len(sysinfo)
        data = struct.pack('<IIIIIIQ', 0x504D444D, 0xA793, 2, header_size, 0, 0, 0)
        data += struct.pack('<III', 7, len(sysinfo), sys_rva) + struct.pack('<III', 11, len(comment), com_rva) + sysinfo + comment
        with tempfile.NamedTemporaryFile(delete=False, suffix='.dmp') as f:
            f.write(data)
        try:
            self.assertEqual(dumps.kind_of(f.name), 'minidump')
            info = dumps.minidump_info(f.name)
        finally:
            os.remove(f.name)
        self.assertEqual((info['arch'], info['cpus'], info['windows_build']), ('x64', 16, '10.0.26200'))
        self.assertEqual((info['cpu_vendor'], info['cpu_family']), ('AuthenticAMD', 0x1A))
        self.assertEqual(info['comment'], 'hang: main thread 7484')

    def test_core_notes(self):
        # An ELF core with one PT_NOTE: two threads (SIGABRT) and two mapped files.
        def note(ntype, desc, name=b'CORE\0'):
            return struct.pack('<III', len(name), len(desc), ntype) + name.ljust((len(name) + 3) & ~3, b'\0') + desc.ljust((len(desc) + 3) & ~3, b'\0')

        prstatus = struct.pack('<iiih', 6, 0, 0, 6).ljust(336, b'\0')
        files = struct.pack('<QQ', 2, 4096) + struct.pack('<QQQ', 0, 1, 0) * 2 + b'/usr/lib/libc.so.6\0/usr/lib/libGLX_nvidia.so.580.1\0'
        notes = note(1, prstatus) + note(1, prstatus) + note(0x46494C45, files)
        ehdr = b'\x7fELF\x02\x01\x01' + b'\0' * 9 + struct.pack('<HHIQQQIHHHHHH', 4, 62, 1, 0, 64, 0, 0, 64, 56, 1, 0, 0, 0)
        phdr = struct.pack('<IIQQQQQQ', 4, 0, 64 + 56, 0, 0, len(notes), len(notes), 4)
        with tempfile.NamedTemporaryFile(delete=False) as f:
            f.write(ehdr + phdr + notes)
        try:
            info = dumps.core_info(f.name)
        finally:
            os.remove(f.name)
        self.assertEqual((info['threads'], info['signal']), (2, 'SIGABRT'))
        self.assertEqual(info['mapped'], ['libGLX_nvidia.so.580.1', 'libc.so.6'])
        self.assertEqual(info['graphics'], ['NVIDIA 580.1'])

    def test_macho_core(self):
        # An arm64 Mach-O core (MH_CORE) as crash_core_mac.c writes one: a thread whose stack
        # holds two frame records (a return into the image, then one outside every image), the
        # stack's memory, and the "all image infos" note naming the image.
        load, stack, fp0 = 0x1_0000_0000, 0x1_6F00_0000, 0x1_6F00_0100
        memory = bytearray(0x400)
        struct.pack_into('<QQ', memory, 0x100, fp0 + 0x100, load + 0x500)
        struct.pack_into('<QQ', memory, 0x200, 0, 0x2_0000_0000)
        regs = [0] * 29 + [fp0, load + 0x500, stack + 0x80, load + 0x10]
        thread = struct.pack('<II', 6, 68) + struct.pack('<33Q', *regs) + struct.pack('<II', 0, 0)
        lc_thread = struct.pack('<II', 4, 8 + len(thread)) + thread
        lc_segment_size, lc_note_size = 72, 40
        commands = len(lc_thread) + lc_segment_size + lc_note_size
        data_at = 32 + commands
        note_at = data_at + len(memory)
        name = b'/usr/lib/libdriver.dylib\0'
        entries_at = note_at + 24
        segments_at = entries_at + 48
        name_at = segments_at + 64
        note = struct.pack('<IIQII', 1, 1, entries_at, 48, 0)
        note += struct.pack('<Q16sQQII', name_at, bytes(range(16)), load, segments_at, 2, 0)
        note += struct.pack('<16sQQ', b'__TEXT', load, 0) + struct.pack('<16sQQ', b'__LINKEDIT', load + 0x10_0000, 0) + name
        lc_segment = struct.pack('<II16sQQQQIIII', 0x19, lc_segment_size, b'', stack, len(memory), data_at, len(memory), 3, 3, 0, 0)
        lc_note = struct.pack('<II16sQQ', 0x31, lc_note_size, b'all image infos', note_at, len(note))
        header = struct.pack('<IiiIIIII', 0xFEEDFACF, 0x0100000C, 0, 4, 3, commands, 0, 0)
        with tempfile.NamedTemporaryFile(delete=False, suffix='.dmp') as f:
            f.write(header + lc_thread + lc_segment + lc_note + bytes(memory) + note)
        try:
            self.assertEqual(dumps.kind_of(f.name), 'macho-core')
            info = dumps.macho_core_info(f.name)
        finally:
            os.remove(f.name)
        self.assertEqual(info['arch'], 'arm64')
        self.assertEqual(info['images'], [(load, bytes(range(16)).hex(), '/usr/lib/libdriver.dylib')])
        self.assertEqual(info['threads'][0]['frames'], ['libdriver.dylib+0x10', 'libdriver.dylib+0x500', '0x200000000'])
        lines = dumps.macho_lines(info)
        self.assertEqual(lines[0], 'arm64, 1 threads, 1 images')
        self.assertEqual(
            lines[1:],
            [
                "crashed thread (the core's first):",
                '  libdriver.dylib+0x10',
                '  libdriver.dylib+0x500',
                '  1 frame outside every image (managed or generated code)',
            ],
        )


class Compare(unittest.TestCase):
    def test_spec(self):
        spec = compare.make_spec('moono-compare-x', ['1855163252'], 900, 2, 15, 6)
        kinds = [next(iter(s)) for s in spec['steps']]
        self.assertEqual(kinds[:3], ['expect_state', 'run', 'expect_state'])
        self.assertEqual(kinds.count('load'), 2)
        self.assertEqual(spec['env'], {'ONI_MEMORY_LINE_EVERY': '15'})
        self.assertEqual(spec['steps'][0]['expect_state']['UnityEngine.Time.frameCount'], {'save_as': 'frames_start'})

    def test_the_runners_stop_is_no_crash(self):
        stop = [
            '[engine] native crash: the process ended with 0xFFFFFFFF (ended from outside (Task Manager or another program))',
            '[engine] native crash: system commit 127.2 of 191.7 GB, kernel pool 1.6 GB paged / 2.7 GB nonpaged, 299,547 handles at the end',
        ]
        self.assertEqual(compare.runner_stop(stop), [])
        crash = ['[engine] native crash: 0xC0000005 access violation in x.dll+0x1', *stop]
        self.assertEqual(compare.runner_stop(crash), crash)

    def test_save_build(self):
        with tempfile.NamedTemporaryFile(delete=False) as f:
            f.write(struct.pack('<4i', 766087, 390, 1, 1))
        try:
            self.assertEqual(compare.save_build(f.name), 766087)
        finally:
            os.remove(f.name)

    def test_table(self):
        state = {'cycle_start': 10, 'cycle_end': 12, 'frames_start': 100, 'frames_end': 1300, 'game_seconds_start': 0.0, 'game_seconds_end': 900.0}
        records = {
            'original': {'state': state, 'verdict': 'pass', 'reasons': [], 'crash': [], 'run_wall': 60.0},
            'ours': {
                'state': {},
                'verdict': 'fail',
                'reasons': ['the player exited with code 134'],
                'crash': ['[engine] native crash: SIGABRT'],
                'run_wall': 0,
            },
        }
        out = '\n'.join(compare.table(records, 0))
        self.assertIn('loaded', out)
        self.assertRegex(out, r'frames advanced\s+1,200\s+\?')
        self.assertRegex(out, r'fps in run steps\s+20.0')
        self.assertIn('yes: [engine] native crash: SIGABRT', out)


if __name__ == '__main__':
    unittest.main()
