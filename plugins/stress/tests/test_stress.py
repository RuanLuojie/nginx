# stress 的測試：用假的 claude 跑完整條流程（不花額度）、金魚的範圍擋得住、程式照規則不用 if
import ast, json, os, pathlib, shutil, subprocess, sys, tempfile, unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]
REPO = ROOT.parents[1]
STRESS = ROOT / 'scripts' / 'stress.py'
SCOPE = ROOT / 'scripts' / 'scope.py'


class Flow(unittest.TestCase):
    def setUp(self):
        self.work = pathlib.Path(tempfile.mkdtemp(prefix='stress-test-'))
        self.addCleanup(shutil.rmtree, self.work, True)
        bin_dir = self.work / 'bin'
        bin_dir.mkdir()
        fake = bin_dir / 'claude'
        fake.write_text('#!%s\n' % sys.executable + (ROOT / 'tests' / 'fake_claude.py').read_text(encoding='utf-8'), encoding='utf-8')
        fake.chmod(0o755)
        (self.work / 'proj').mkdir()
        (self.work / 'proj' / 'a.py').write_text('print("hi")\n', encoding='utf-8')
        self.run_dir = self.work / 'run'
        self.run_dir.mkdir()
        (self.run_dir / 'task.md').write_text('=== 原始目的（使用者的原話）===\n測試\n=== 要看的東西 ===\nproj/a.py\n', encoding='utf-8')

    def stress(self, mode, block='', drift=''):
        env = dict(os.environ, PATH=str(self.work / 'bin') + os.pathsep + os.environ['PATH'], FAKE_MODE=mode, FAKE_BLOCK=block, FAKE_DRIFT=drift)
        subprocess.run([sys.executable, '-B', str(STRESS), '--run', str(self.run_dir), '--model', 'haiku',
                        '--read', str(self.work / 'proj'), '--host', 'code.claude.com'], env=env, check=True)
        return json.loads((self.run_dir / 'status.json').read_text(encoding='utf-8'))

    def test_resolves_through_the_root_step(self):
        status = self.stress('resolve')
        self.assertEqual(status['reason'], 'resolved')
        self.assertEqual(status['answer'], 'r1_root')
        self.assertEqual((self.run_dir / 'result.md').read_text(encoding='utf-8'), 'b 這個值寫了兩份。')
        # 寫成兩行的方向接成一條，所以只有 D01、D02 兩個方向，各一隻推極端
        self.assertEqual(sorted(path.name for path in self.run_dir.glob('r1_push_*')), ['r1_push_D01', 'r1_push_D02'])
        # 每份報告各一隻檢查偏離
        self.assertEqual(sorted(path.name for path in self.run_dir.glob('r1_drift_push_*')), ['r1_drift_push_D01', 'r1_drift_push_D02'])
        result = json.loads((self.run_dir / 'r1_push_D01' / 'result.json').read_text(encoding='utf-8'))
        self.assertIn('--restricted', result['argv'])
        self.assertIn('Read,Grep,Glob,WebFetch', result['argv'])
        self.assertEqual(result['roots'], [str(self.run_dir / 'r1_push_D01'), str(self.work / 'proj')])

    def test_stops_for_runs_and_resumes(self):
        self.assertEqual(self.stress('runs')['reason'], 'needs runs')
        self.assertEqual((self.run_dir / 'to_run_r1.md').read_text(encoding='utf-8'), '跑 a.py｜看輸出')
        (self.run_dir / 'runs_done').mkdir()
        (self.run_dir / 'runs_done' / 'a.md').write_text('# 實際跑過：python a.py → hi\n', encoding='utf-8')
        status = self.stress('runs')
        self.assertEqual((status['reason'], status['round']), ('resolved', 'r2'))
        self.assertTrue((self.run_dir / 'r2_push_D01' / 'runs' / 'a.md').exists())

    def test_blocked_goldfish_is_reported(self):
        # 找交界處被安全機制擋下：停下來的原因寫清楚，Request ID 寫進 status.json
        status = self.stress('resolve', block='找交界處')
        self.assertEqual(status['reason'], 'blocked by safeguard')
        self.assertEqual(status['refused'], {'r1_junction': 'req_FAKE123'})

    def test_blocked_push_tells_the_junction(self):
        # 推極端被擋下：其他照跑，找交界處的金魚看得到是哪個方向、為什麼沒有報告
        status = self.stress('resolve', block='推極端、互相撞')
        missing = (self.run_dir / 'r1_junction' / 'missing.md').read_text(encoding='utf-8')
        self.assertIn('D01｜被模型的安全機制擋下（Request ID：req_FAKE123）', missing)
        self.assertIn('r1_push_D01', status['refused'])

    def test_drifted_report_is_redone(self):
        # D01 的報告第一次被判偏了：只有 D01 重做、重做後再檢查一次，找交界處拿到的是重做的那份
        status = self.stress('resolve', drift='D01')
        self.assertEqual(status['reason'], 'resolved')
        self.assertEqual(sorted(path.name for path in self.run_dir.glob('r1_push_*_retry')), ['r1_push_D01_retry'])
        self.assertEqual(sorted(path.name for path in self.run_dir.glob('r1_drift_push_*_retry')), ['r1_drift_push_D01_retry'])
        self.assertIn('作法偏離', (self.run_dir / 'r1_push_D01_retry' / 'returned.md').read_text(encoding='utf-8'))

    def test_old_state_format_is_refused(self):
        (self.run_dir / 'state.json').write_text(json.dumps({'format': 99, 'round': 1, 'directions': {}, 'gaps': ''}), encoding='utf-8')
        self.assertIn('state format 99', self.stress('resolve')['reason'])


class Scope(unittest.TestCase):
    def check(self, tool, given, roots, hosts='code.claude.com'):
        event = json.dumps({'tool_name': tool, 'tool_input': given})
        env = dict(os.environ, GOLDFISH_ROOTS=os.pathsep.join(roots), GOLDFISH_HOSTS=hosts)
        done = subprocess.run([sys.executable, '-B', str(SCOPE)], input=event, capture_output=True, text=True, env=env, check=True)
        return json.loads(done.stdout) == {}

    def test_only_given_folders_and_hosts(self):
        base = tempfile.mkdtemp(prefix='stress-scope-')
        self.addCleanup(shutil.rmtree, base, True)
        inside = os.path.join(base, 'proj')
        os.mkdir(inside)
        self.assertTrue(self.check('Read', {'file_path': os.path.join(inside, 'a.py')}, [inside]))
        self.assertFalse(self.check('Read', {'file_path': os.path.join(inside, '..', 'secret')}, [inside]))
        self.assertFalse(self.check('Read', {'file_path': os.path.expanduser('~/.claude/settings.json')}, [inside]))
        self.assertTrue(self.check('Glob', {'path': inside}, [inside]))
        self.assertTrue(self.check('WebFetch', {'url': 'https://code.claude.com/docs/en/x'}, [inside]))
        self.assertFalse(self.check('WebFetch', {'url': 'https://evil.example/code.claude.com'}, [inside]))
        self.assertFalse(self.check('Bash', {'command': 'ls'}, [inside]))


class Remind(unittest.TestCase):
    # 計畫定下來、推上去之前，提醒 Claude 先問使用者要不要跑 stress
    def remind(self, event, data):
        env = dict(os.environ, CLAUDE_PLUGIN_DATA=data)
        done = subprocess.run([sys.executable, '-B', str(ROOT / 'hooks' / 'remind.py')], input=json.dumps(event), capture_output=True, text=True, env=env, check=True)
        return json.loads(done.stdout)

    def push(self, command, session, data, cwd):
        return self.remind({'hook_event_name': 'PreToolUse', 'tool_name': 'Bash', 'tool_input': {'command': command}, 'session_id': session, 'cwd': cwd}, data)

    def test_first_push_is_stopped_once(self):
        data = tempfile.mkdtemp(prefix='stress-remind-')
        self.addCleanup(shutil.rmtree, data, True)
        first = self.push('git push origin HEAD:main', 's1', data, str(REPO))
        self.assertEqual(first['hookSpecificOutput']['permissionDecision'], 'deny')
        self.assertIn('先問使用者', first['hookSpecificOutput']['permissionDecisionReason'])
        self.assertEqual(self.push('git push origin HEAD:main', 's1', data, str(REPO)), {})   # 問過了，再推就放行
        self.assertEqual(self.push('cd a && git push', 's2', data, str(REPO))['hookSpecificOutput']['permissionDecision'], 'deny')   # 另一個對話要再問
        self.assertEqual(self.push('git status', 's3', data, str(REPO)), {})
        self.assertEqual(self.push('echo git push', 's4', data, str(REPO)), {})

    def test_plan_approved_adds_a_reminder(self):
        out = self.remind({'hook_event_name': 'PostToolUse', 'tool_name': 'ExitPlanMode', 'session_id': 's'}, tempfile.gettempdir())
        self.assertIn('撞這份計畫', out['hookSpecificOutput']['additionalContext'])

    def test_hooks_json_points_at_the_script(self):
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        self.assertEqual(sorted(hooks), ['PostToolUse', 'PreToolUse'])
        self.assertNotIn('disable-model-invocation', (ROOT / 'skills' / 'run' / 'SKILL.md').read_text(encoding='utf-8'))


class NoBranches(unittest.TestCase):
    # 使用者的規則：hardskill 自己寫的程式不用 if、三元運算式、try、match、and/or；一個判斷寫成一張表
    def test_no_branch_syntax(self):
        found = []
        for path in [*(ROOT / 'scripts').glob('*.py'), *(ROOT / 'hooks').glob('*.py'), *(REPO / 'tools').glob('*.py')]:
            tree = ast.parse(path.read_text(encoding='utf-8'))
            found += ['%s:%d %s' % (path.name, getattr(node, 'lineno', 0), type(node).__name__) for node in ast.walk(tree)
                      if isinstance(node, (ast.If, ast.IfExp, ast.Try, ast.Match, ast.BoolOp)) or (isinstance(node, ast.comprehension) and node.ifs)]
        self.assertEqual(found, [])


if __name__ == '__main__':
    unittest.main()
