# wei 的測試：hook 在每種事件給的東西、清掉 stress 留下的東西、宣告檔、子代理的設定、程式不用分支語法。不開 Claude，不花額度
import ast, atexit, json, os, pathlib, re, shutil, subprocess, sys, tempfile, unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]
HOOK = ROOT / 'hooks' / 'wei.py'
TEXT = json.loads((ROOT / 'text' / 'wei.json').read_text(encoding='utf-8'))
WORK = pathlib.Path(tempfile.mkdtemp(prefix='wei-test-'))
# 測試完把這次的資料夾刪掉，不留在暫存資料夾裡
atexit.register(shutil.rmtree, WORK, True)
HOME = WORK / 'home'
DATA = HOME / '.claude' / 'plugins' / 'data' / 'wei-nginx'


def run(payload):
    raw = payload.encode('utf-8') if isinstance(payload, str) else json.dumps(payload).encode('utf-8')
    env = {**os.environ, 'HOME': str(HOME), 'USERPROFILE': str(HOME), 'CLAUDE_PLUGIN_DATA': str(DATA)}
    done = subprocess.run([sys.executable, '-B', str(HOOK)], input=raw, capture_output=True, env=env)
    return json.loads(done.stdout.decode('utf-8'))


def context(output):
    return output.get('hookSpecificOutput', {}).get('additionalContext', '')


class SessionStart(unittest.TestCase):
    def setUp(self):
        shutil.rmtree(HOME, ignore_errors=True)
        (HOME / '.stress-runs' / 'old-run').mkdir(parents=True)
        (HOME / '.stress-runs' / 'asked.json').write_text('[]', encoding='utf-8')
        (DATA.parent / 'stress-nginx').mkdir(parents=True)
        (DATA.parent / 'stress-nginx' / 'asked.json').write_text('[]', encoding='utf-8')
        (DATA.parent / 'ssot-nginx').mkdir(parents=True)
        (DATA.parent / 'ssot-nginx' / 'knowledge.db').write_text('keep', encoding='utf-8')

    def test_gives_the_thinking_and_the_roles_file(self):
        output = run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'SessionStart')
        self.assertIn('劃線', context(output))
        self.assertIn('偏離', context(output))
        self.assertIn(str(DATA / TEXT['roles_file']), context(output))
        self.assertTrue(DATA.is_dir())

    def test_cleans_what_stress_left_and_nothing_else(self):
        run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertFalse((HOME / '.stress-runs').exists())
        self.assertFalse((DATA.parent / 'stress-nginx').exists())
        self.assertEqual((DATA.parent / 'ssot-nginx' / 'knowledge.db').read_text(encoding='utf-8'), 'keep')

    def test_runs_again_when_nothing_is_left(self):
        run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        output = run({'hook_event_name': 'SessionStart', 'source': 'compact'})
        self.assertIn('劃線', context(output))

    def test_stays_under_the_context_limit(self):
        # Claude Code 收 additionalContext 最多 10,000 字，超過只給路徑和預覽
        self.assertLess(len(context(run({'hook_event_name': 'SessionStart', 'source': 'startup'}))), 10000)


class Reminders(unittest.TestCase):
    def test_plan_approved(self):
        output = run({'hook_event_name': 'PostToolUse', 'tool_name': 'ExitPlanMode', 'tool_input': {}})
        self.assertEqual(context(output), TEXT['plan_reminder'])

    def test_plan_file_written_any_path_style(self):
        for path in ('D:\\work\\app\\PLAN.md', '/home/u/app/PLAN.md', 'PLAN.md'):
            for tool in ('Write', 'Edit'):
                output = run({'hook_event_name': 'PostToolUse', 'tool_name': tool, 'tool_input': {'file_path': path}})
                self.assertEqual(context(output), TEXT['plan_reminder'], (tool, path))

    def test_other_files_are_quiet(self):
        for path in ('D:\\work\\app\\README.md', '/home/u/PLAN.md.bak', '/home/u/MYPLAN.md'):
            self.assertEqual(run({'hook_event_name': 'PostToolUse', 'tool_name': 'Write', 'tool_input': {'file_path': path}}), {})

    def test_tool_failure(self):
        output = run({'hook_event_name': 'PostToolUseFailure', 'tool_name': 'Bash', 'tool_input': {'command': 'npm test'},
                      'error': 'Exit code 1', 'is_interrupt': False})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'PostToolUseFailure')
        self.assertEqual(context(output), TEXT['failure_reminder'])

    def test_interrupted_by_the_user_is_quiet(self):
        self.assertEqual(run({'hook_event_name': 'PostToolUseFailure', 'tool_name': 'Bash', 'error': 'x', 'is_interrupt': True}), {})

    def test_inside_a_sub_ai_is_quiet(self):
        self.assertEqual(run({'hook_event_name': 'PostToolUseFailure', 'tool_name': 'Read', 'error': 'x', 'agent_id': 'a1', 'agent_type': 'wei:role'}), {})
        self.assertEqual(run({'hook_event_name': 'PostToolUse', 'tool_name': 'Write', 'tool_input': {'file_path': 'PLAN.md'}, 'agent_id': 'a1'}), {})

    def test_other_events_and_bad_input_are_quiet(self):
        self.assertEqual(run({'hook_event_name': 'PostToolUse', 'tool_name': 'Bash', 'tool_input': {}}), {})
        self.assertEqual(run({'hook_event_name': 'UserPromptSubmit', 'prompt': 'hi'}), {})
        self.assertEqual(run('not json'), {})
        self.assertEqual(run('[1, 2]'), {})
        self.assertEqual(run(''), {})


def frontmatter(path):
    head = re.match(r'^---\n(.*?)\n---\n', path.read_text(encoding='utf-8'), re.S).group(1)
    return dict(line.split(': ', 1) for line in head.splitlines())


class Declarations(unittest.TestCase):
    def test_hooks_point_at_the_script(self):
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        self.assertEqual(set(hooks), {'SessionStart', 'PostToolUse', 'PostToolUseFailure'})
        for event in hooks.values():
            for group in event:
                for hook in group['hooks']:
                    self.assertEqual(hook['command'], '${user_config.python}')
                    self.assertEqual(hook['args'], ['-B', '${CLAUDE_PLUGIN_ROOT}/hooks/wei.py'])
        self.assertEqual(hooks['PostToolUse'][0]['matcher'], '^ExitPlanMode$|^Write$|^Edit$')

    def test_plugin_json(self):
        plugin = json.loads((ROOT / '.claude-plugin' / 'plugin.json').read_text(encoding='utf-8'))
        self.assertEqual(plugin['name'], 'wei')
        self.assertRegex(plugin['version'], r'^\d+\.\d+\.\d+$')
        self.assertEqual(plugin['license'], 'MIT')
        self.assertNotIn('@', json.dumps(plugin))
        self.assertTrue(plugin['userConfig']['python']['required'])

    def test_sub_ais_are_locked(self):
        # 子 AI：沒有對話記憶、不載入 CLAUDE.md，只有讀檔、搜尋、讀網頁，用 sonnet
        for name in ('finder', 'role'):
            meta = frontmatter(ROOT / 'agents' / (name + '.md'))
            self.assertEqual(meta['name'], name)
            self.assertEqual(meta['tools'], 'Read, Grep, Glob, WebFetch')
            self.assertEqual(meta['model'], 'sonnet')
            self.assertEqual(meta['omitClaudeMd'], 'true')

    def test_skill_uses_the_sub_ais(self):
        skill = (ROOT / 'skills' / 'run' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertEqual(frontmatter(ROOT / 'skills' / 'run' / 'SKILL.md')['name'], 'run')
        self.assertIn('wei:finder', skill)
        self.assertIn('wei:role', skill)

    def test_no_old_words(self):
        # 舊 stress 從 egm 帶進來的說法不用
        shipped = filter(lambda path: 'tests' not in path.relative_to(ROOT).parts, [*ROOT.rglob('*.md'), *ROOT.rglob('*.json'), *ROOT.rglob('*.py')])
        for path in shipped:
            body = path.read_text(encoding='utf-8')
            self.assertNotIn('金魚', body, path)
            self.assertNotIn('大象', body, path)


class NoBranches(unittest.TestCase):
    # 使用者的規則：程式裡不用 if、三元運算式、try、match、and/or；外部依賴的邊界用 contextlib.suppress 處理
    def test_no_branch_syntax(self):
        found = []
        for path in (ROOT / 'hooks').glob('*.py'):
            tree = ast.parse(path.read_text(encoding='utf-8'))
            found += ['%s:%d %s' % (path.name, node.lineno, type(node).__name__) for node in ast.walk(tree)
                      if isinstance(node, (ast.If, ast.IfExp, ast.Try, ast.Match, ast.BoolOp)) or (isinstance(node, ast.comprehension) and node.ifs)]
        self.assertEqual(found, [])


if __name__ == '__main__':
    unittest.main()
