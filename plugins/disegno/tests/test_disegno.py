# disegno 的測試：開對話時交的指路、宣告檔、規則檔的格式、範本不接網路、程式不用分支語法。不開 Claude，不花額度
import ast, json, os, pathlib, re, subprocess, sys, unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]
HOOK = ROOT / 'hooks' / 'disegno.py'
TEXT = json.loads((ROOT / 'text' / 'disegno.json').read_text(encoding='utf-8'))
RULES = sorted((ROOT / TEXT['rules_dir']).glob('*.md'))
LIBRARY = ROOT / TEXT['library']
# Claude Code 一個 hook 一次最多收 10,000 字，超過只給預覽
CONTEXT_LIMIT = 10000
# 一條規則的原文上限（PLAN：一條不超過 9,000 字）
RULE_LIMIT = 9000


def run(payload):
    raw = payload.encode('utf-8') if isinstance(payload, str) else json.dumps(payload).encode('utf-8')
    done = subprocess.run([sys.executable, '-B', str(HOOK)], input=raw, capture_output=True, env=dict(os.environ))
    return json.loads(done.stdout.decode('utf-8'))


def context(output):
    return output.get('hookSpecificOutput', {}).get('additionalContext', '')


class Pointer(unittest.TestCase):
    def test_points_at_every_rule_and_the_library(self):
        output = run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'SessionStart')
        given = context(output)
        self.assertTrue(given.startswith('disegno：'))
        self.assertTrue(RULES)
        for path in RULES:
            self.assertEqual(given.count(str(path)), 1, path.name)
        self.assertIn(str(LIBRARY), given)
        self.assertNotIn('{{', given)

    def test_gives_paths_not_rule_text(self):
        # 只交指路：規則原文不放進去，所以規則加多少條都不會超過上限
        given = context(run({'hook_event_name': 'SessionStart', 'source': 'startup'}))
        for path in RULES:
            body = path.read_text(encoding='utf-8').strip().splitlines()
            self.assertNotIn(body[2], given, path.name)
        self.assertLess(len(given), CONTEXT_LIMIT)

    def test_after_compact_points_again(self):
        self.assertEqual(run({'hook_event_name': 'SessionStart', 'source': 'compact'}), run({'hook_event_name': 'SessionStart', 'source': 'startup'}))

    def test_other_events_and_bad_input_are_quiet(self):
        self.assertEqual(run({'hook_event_name': 'UserPromptSubmit', 'prompt': '做一個畫面'}), {})
        self.assertEqual(run({'hook_event_name': 'PostToolUse', 'tool_name': 'Write'}), {})
        self.assertEqual(run('不是 JSON'), {})
        self.assertEqual(run('[1, 2]'), {})


class Declarations(unittest.TestCase):
    def test_hooks_point_at_the_script(self):
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        self.assertEqual(set(hooks), {'SessionStart'})
        for group in hooks['SessionStart']:
            for hook in group['hooks']:
                self.assertEqual(hook['command'], '${user_config.python}')
                self.assertEqual(hook['args'], ['-B', '${CLAUDE_PLUGIN_ROOT}/hooks/disegno.py'])

    def test_plugin_json(self):
        plugin = json.loads((ROOT / '.claude-plugin' / 'plugin.json').read_text(encoding='utf-8'))
        self.assertEqual(plugin['name'], 'disegno')
        self.assertRegex(plugin['version'], r'^\d+\.\d+\.\d+$')
        self.assertEqual(plugin['license'], 'MIT')
        self.assertNotIn('@', json.dumps(plugin))
        self.assertTrue(plugin['userConfig']['python']['required'])

    def test_listed_in_the_marketplace(self):
        market = json.loads((ROOT.parents[1] / '.claude-plugin' / 'marketplace.json').read_text(encoding='utf-8'))
        self.assertIn('./plugins/disegno', [plugin['source'] for plugin in market['plugins']])


class Rules(unittest.TestCase):
    def test_file_names_and_first_line(self):
        # 檔名用英文小寫、單字之間用 -；第一行是「名稱：目的」；一條不超過 9,000 字
        for path in RULES:
            body = path.read_text(encoding='utf-8').strip()
            self.assertRegex(path.name, r'^[a-z]+(-[a-z]+)*\.md$')
            self.assertRegex(body.splitlines()[0], r'^[^*\s][^：]*：.+')
            self.assertLessEqual(len(body), RULE_LIMIT, path.name)

    def test_every_concept_says_where_it_came_from(self):
        # 每個觀念寫出處，使用者才認得、之後查得回去
        for path in RULES:
            body = path.read_text(encoding='utf-8')
            concepts = re.findall(r'(?m)^觀念：', body)
            self.assertTrue(concepts, path.name)
            self.assertEqual(len(concepts), len(re.findall(r'(?m)^\* 出處：', body)), path.name)

    def test_names_used_between_rules_exist(self):
        # 規則之間用名稱互相指；指到的名稱要真的有那一條
        names = {path.read_text(encoding='utf-8').split('：', 1)[0] for path in RULES}
        for path in RULES:
            for name in re.findall(r'照「([^」]+)」', path.read_text(encoding='utf-8')):
                self.assertIn(name, names, '%s 指到 %s' % (path.name, name))


class Library(unittest.TestCase):
    def test_works_offline(self):
        # 不接網路、不載外部字型和套件
        page = LIBRARY.read_text(encoding='utf-8')
        self.assertIsNone(re.search(r'(src|href)\s*=\s*["\']?(https?:)?//', page))
        self.assertNotIn('@import', page)
        self.assertNotIn('url(http', page)

    def test_values_come_from_body_size(self):
        page = LIBRARY.read_text(encoding='utf-8')
        self.assertIn('--body:', page)
        self.assertIn('var(--body)', page)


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
