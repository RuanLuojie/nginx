# disegno 的測試：開對話時交的指路、改畫面檔前沒讀完規則就擋下、宣告檔、規則檔的格式、範本不接網路、程式不用分支語法。不開 Claude，不花額度
import ast, json, os, pathlib, re, shutil, subprocess, sys, tempfile, time, unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]
HOOK = ROOT / 'hooks' / 'disegno.py'
TEXT = json.loads((ROOT / 'text' / 'disegno.json').read_text(encoding='utf-8'))
RULES = sorted((ROOT / TEXT['rules_dir']).glob('*.md'))
LIBRARY = ROOT / TEXT['library']
# Claude Code 一個 hook 一次最多收 10,000 字，超過只給預覽
CONTEXT_LIMIT = 10000
# 一條規則的原文上限（PLAN：一條不超過 9,000 字）
RULE_LIMIT = 9000


# 讀過的紀錄放這裡，不碰真的外掛資料夾；測完刪掉
DATA = pathlib.Path(tempfile.mkdtemp(prefix='disegno-test-'))
READ = DATA / TEXT['read_dir']
REQUIRED = [str(path) for path in RULES] + [str(LIBRARY)]


def tearDownModule():
    shutil.rmtree(DATA, ignore_errors=True)


def run(payload):
    raw = payload.encode('utf-8') if isinstance(payload, str) else json.dumps(payload).encode('utf-8')
    done = subprocess.run([sys.executable, '-B', str(HOOK)], input=raw, capture_output=True, env=dict(os.environ, CLAUDE_PLUGIN_DATA=str(DATA)))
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
        self.assertEqual(run({'hook_event_name': 'PostToolUse', 'tool_name': 'Write', 'tool_input': {'file_path': 'a.cshtml'}}), {})
        self.assertEqual(run({'hook_event_name': 'PostToolUse', 'tool_name': 'Read'}), {})
        self.assertEqual(run('不是 JSON'), {})
        self.assertEqual(run('[1, 2]'), {})


def before(tool, session, agent=None, **tool_input):
    event = {'hook_event_name': 'PreToolUse', 'session_id': session, 'tool_name': tool, 'tool_input': tool_input}
    event.update({'agent_id': agent} if agent else {})
    return run(event)


def reason(output):
    return output.get('hookSpecificOutput', {}).get('permissionDecisionReason', '')


def after(tool, session, agent=None, **tool_input):
    event = {'hook_event_name': 'PostToolUse', 'session_id': session, 'tool_name': tool, 'tool_input': tool_input}
    event.update({'agent_id': agent} if agent else {})
    return run(event)


def read_all(session, agent=None, paths=None):
    for path in (REQUIRED if paths is None else paths):
        assert after('Read', session, agent, file_path=path) == {}


class Gate(unittest.TestCase):
    def test_editing_a_screen_file_before_reading_is_denied(self):
        output = before('Edit', 'g1', file_path='D:\\site\\Views\\Closet\\_Items.cshtml', old_string='a', new_string='b')
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'PreToolUse')
        self.assertEqual(output['hookSpecificOutput']['permissionDecision'], 'deny')
        self.assertTrue(reason(output).startswith('disegno：'))
        for path in REQUIRED:
            self.assertEqual(reason(output).count(path), 1, path)
        self.assertNotIn('{{', reason(output))

    def test_allowed_after_reading_everything(self):
        read_all('g2')
        for name in ('a.cshtml', 'a.razor', 'Main.xaml', 'Main.axaml', 'index.html', 'index.HTM', 'site.css', 'a.scss', 'a.sass', 'a.less', 'App.vue', 'App.svelte', 'App.jsx', 'App.tsx'):
            self.assertEqual(before('Write', 'g2', file_path='/site/' + name, content='x'), {}, name)
            self.assertEqual(before('Write', 'g2-unread', file_path='/site/' + name, content='x')['hookSpecificOutput']['permissionDecision'], 'deny', name)

    def test_lists_only_what_is_still_unread(self):
        read_all('g3', paths=REQUIRED[:2])
        left = reason(before('Edit', 'g3', file_path='/site/a.css', old_string='a', new_string='b'))
        for path in REQUIRED[:2]:
            self.assertNotIn(path, left)
        for path in REQUIRED[2:]:
            self.assertIn(path, left)

    def test_read_path_matches_whatever_the_slashes_and_case(self):
        read_all('g4', paths=[path.replace('/', '\\').upper() for path in REQUIRED])
        self.assertEqual(before('Edit', 'g4', file_path='/site/a.cshtml', old_string='a', new_string='b'), {})

    def test_reading_other_files_does_not_count(self):
        read_all('g5', paths=['/elsewhere/' + pathlib.Path(path).name for path in REQUIRED])
        self.assertEqual(before('Edit', 'g5', file_path='/site/a.cshtml', old_string='a', new_string='b')['hookSpecificOutput']['permissionDecision'], 'deny')

    def test_files_that_are_not_screens_pass(self):
        # 不是畫面檔的不擋；文件、程式裡提到畫面檔的名字也不擋
        self.assertEqual(before('Write', 'g6', file_path='/site/Logic/ClosetLogic.cs', content='return View("Index.cshtml");'), {})
        self.assertEqual(before('Write', 'g6', file_path='/site/PLAN.md', content='畫面檔：.cshtml、index.html'), {})
        self.assertEqual(before('Edit', 'g6', file_path='/site/README.md', old_string='a', new_string='open index.html'), {})
        self.assertEqual(before('Write', 'g6', file_path='/site/app.json', content='{}'), {})

    def test_script_that_names_a_screen_file_is_denied(self):
        # 寫一支腳本去改畫面檔，跟直接改一樣要先讀
        script = "edit('Areas/WeatherWeb/Views/Closet/Partials/Index/_Items.cshtml', [('a', 'b')])"
        for name in ('closet_code.py', 'fix.js', 'fix.mjs', 'fix.ts', 'fix.ps1', 'fix.sh', 'fix.bat', 'fix.cmd'):
            self.assertEqual(before('Write', 'g7', file_path='/tmp/' + name, content=script)['hookSpecificOutput']['permissionDecision'], 'deny', name)
        self.assertEqual(before('Write', 'g7', file_path='/tmp/db.py', content="open('weather_web.sql', 'w')"), {})
        # jQuery 的 .html(、.css( 不是畫面檔
        self.assertEqual(before('Write', 'g7', file_path='/site/wwwroot/app.js', content="$('#list').html(rows); $(box).css('top', 0);"), {})

    def test_shell_that_writes_a_screen_file_is_denied(self):
        writes = ["python - <<'EOF'\nedit('Views/Closet/_Items.cshtml', [])\nEOF",
                  '"/c/Users/x/AppData/Local/Programs/Python/Python313/python" fix.py Views/_Detail.cshtml',
                  'node fix.js wwwroot/site.css',
                  "sed -i 's/a/b/' Views/Shared/_Layout.cshtml",
                  "sed -E -i 's/a/b/' Views/Shared/_Layout.cshtml",
                  "cat > Views/Closet/_New.cshtml <<'EOF'\\n<p>x</p>\\nEOF",
                  'cp other/_Items.cshtml Views/Closet/_Items.cshtml',
                  'git mv Views/A.cshtml Views/B.cshtml',
                  'rm Views/Old.cshtml',
                  'grep -rn x . | tee found.html']
        for command in writes:
            self.assertEqual(before('Bash', 'g8', command=command)['hookSpecificOutput']['permissionDecision'], 'deny', command)
        for command in ("Set-Content -Path Views\\Main.xaml -Value $text", "(Get-Content a.cshtml) -replace 'a','b' | Out-File a.cshtml", 'Copy-Item a.css b.css'):
            self.assertEqual(before('PowerShell', 'g8', command=command)['hookSpecificOutput']['permissionDecision'], 'deny', command)

    def test_shell_that_only_reads_passes(self):
        reads = ['grep -rn "age_range" --include=*.cs --include=*.cshtml . 2>/dev/null | cut -c1-200 | head -10',
                 'sed -n 383,400p Areas/WeatherWeb/Views/Shared/_Layout.cshtml',
                 'cat Partials/Index/_Items.cshtml Partials/Index/_Detail.cshtml',
                 'find . -name "*.cshtml" | xargs wc -l 2>&1',
                 'wc -c rules/*.md library.html >/dev/null',
                 'ls Views/*.cshtml > /dev/null',
                 'docker run --rm -v "D:\\site:/r" -w /r alpine cat Views/Index.cshtml',
                 'git diff --stat -- Views/Index.cshtml',
                 'dotnet build src/web/Web.csproj -c Release',
                 'python tools/seed.py database/seed.sql',
                 # 把抓下來的網頁存到暫存資料夾來驗：不是專案的畫面檔
                 'rm -f old.txt; curl -s -L -o "C:/Users/x/AppData/Local/Temp/claude/s/1/scratchpad/one.html" http://localhost:5000',
                 'python check.py && curl -s http://localhost:5000 > /tmp/page.html',
                 'node check.js; curl -s http://localhost:5000 -o $TEMP/page.html',
                 'curl -s http://localhost:5000 > page.html; grep -c title page.html']
        for command in reads:
            self.assertEqual(before('Bash', 'g9', command=command), {}, command)
        self.assertEqual(before('PowerShell', 'g9', command='Get-Content Views\\Main.xaml -TotalCount 20'), {})

    def test_reading_the_rules_is_allowed_without_asking(self):
        # 規則和範本放在專案外：讀它們直接放行，不然每一份都要使用者按同意
        for path in REQUIRED:
            output = before('Read', 'g18', file_path=path)
            self.assertEqual(output['hookSpecificOutput'], {'hookEventName': 'PreToolUse', 'permissionDecision': 'allow'}, path)

    def test_only_a_finished_read_counts(self):
        # 要讀還不算讀過（可能被擋下、沒讀成）；讀完才算
        for path in REQUIRED:
            before('Read', 'g19', file_path=path)
        self.assertEqual(before('Edit', 'g19', file_path='/site/a.cshtml', old_string='a', new_string='b')['hookSpecificOutput']['permissionDecision'], 'deny')
        self.assertEqual(after('Write', 'g19', file_path=REQUIRED[0], content='x'), {})
        self.assertIn(REQUIRED[0], reason(before('Edit', 'g19', file_path='/site/a.cshtml', old_string='a', new_string='b')))

    def test_reads_and_searches_are_never_denied(self):
        self.assertEqual(before('Read', 'g10', file_path='/site/Views/Index.cshtml'), {})
        self.assertEqual(before('Grep', 'g10', pattern='x', glob='*.cshtml'), {})

    def test_each_subagent_reads_for_itself(self):
        read_all('g11')
        self.assertEqual(before('Edit', 'g11', file_path='/site/a.cshtml', old_string='a', new_string='b'), {})
        denied = before('Edit', 'g11', 'agent-1', file_path='/site/a.cshtml', old_string='a', new_string='b')
        self.assertEqual(denied['hookSpecificOutput']['permissionDecision'], 'deny')
        # 子 AI 沒收到開對話的指路，擋下的字裡要有每一份的路徑
        for path in REQUIRED:
            self.assertIn(path, reason(denied))
        read_all('g11', 'agent-1')
        self.assertEqual(before('Edit', 'g11', 'agent-1', file_path='/site/a.cshtml', old_string='a', new_string='b'), {})
        self.assertEqual(before('Edit', 'g11', 'agent-2', file_path='/site/a.cshtml', old_string='a', new_string='b')['hookSpecificOutput']['permissionDecision'], 'deny')

    def test_reading_at_the_same_time_keeps_every_record(self):
        # 同一則訊息一次讀好幾份：每一份各記一個檔，不會互相蓋掉
        events = [json.dumps({'hook_event_name': 'PostToolUse', 'session_id': 'g12', 'tool_name': 'Read', 'tool_input': {'file_path': path}}).encode('utf-8') for path in REQUIRED]
        env = dict(os.environ, CLAUDE_PLUGIN_DATA=str(DATA))
        started = [subprocess.Popen([sys.executable, '-B', str(HOOK)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env) for _ in events]
        for process, raw in zip(started, events):
            process.communicate(raw)
        self.assertEqual(before('Edit', 'g12', file_path='/site/a.cshtml', old_string='a', new_string='b'), {})

    def test_after_compact_it_has_to_read_again(self):
        read_all('g13')
        read_all('g13', 'agent-1')
        run({'hook_event_name': 'SessionStart', 'source': 'resume', 'session_id': 'g13'})
        self.assertEqual(before('Edit', 'g13', file_path='/site/a.cshtml', old_string='a', new_string='b'), {})
        run({'hook_event_name': 'SessionStart', 'source': 'compact', 'session_id': 'g13'})
        self.assertEqual(before('Edit', 'g13', file_path='/site/a.cshtml', old_string='a', new_string='b')['hookSpecificOutput']['permissionDecision'], 'deny')
        self.assertEqual(before('Edit', 'g13', 'agent-1', file_path='/site/a.cshtml', old_string='a', new_string='b')['hookSpecificOutput']['permissionDecision'], 'deny')

    def test_compact_of_one_session_leaves_the_others(self):
        read_all('g14')
        run({'hook_event_name': 'SessionStart', 'source': 'compact', 'session_id': 'g14-other'})
        self.assertEqual(before('Edit', 'g14', file_path='/site/a.cshtml', old_string='a', new_string='b'), {})

    def test_session_end_clears_the_record(self):
        read_all('g15')
        self.assertTrue((READ / 's-g15').is_dir())
        self.assertEqual(run({'hook_event_name': 'SessionEnd', 'session_id': 'g15'}), {})
        self.assertFalse((READ / 's-g15').exists())

    def test_old_records_are_swept(self):
        read_all('g16-old')
        read_all('g16-new')
        long_ago = time.time() - (TEXT['read_keep_days'] + 1) * 86400
        os.utime(READ / 's-g16-old', (long_ago, long_ago))
        run({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': 'g16'})
        self.assertFalse((READ / 's-g16-old').exists())
        self.assertTrue((READ / 's-g16-new').is_dir())

    def test_session_names_cannot_leave_the_folder(self):
        read_all('../../g17')
        self.assertEqual([path for path in DATA.parent.iterdir() if path.name == 'g17'], [])
        self.assertTrue((READ / 's-______g17').is_dir())

    def test_bad_tool_input_is_quiet(self):
        self.assertEqual(run({'hook_event_name': 'PreToolUse', 'tool_name': 'Edit', 'tool_input': 'a.cshtml'}), {})
        self.assertEqual(run({'hook_event_name': 'PreToolUse', 'tool_name': 'Bash'}), {})


class Declarations(unittest.TestCase):
    def test_hooks_point_at_the_script(self):
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        self.assertEqual(set(hooks), {'SessionStart', 'PreToolUse', 'PostToolUse', 'SessionEnd'})
        for groups in hooks.values():
            for group in groups:
                for hook in group['hooks']:
                    self.assertEqual(hook['command'], '${user_config.python}')
                    self.assertEqual(hook['args'], ['-B', '${CLAUDE_PLUGIN_ROOT}/hooks/disegno.py'])

    def test_guard_sees_reads_writes_and_shells(self):
        # 讀規則要記、改檔和跑指令要看，這幾種工具都要經過 hook
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        matcher = re.compile(hooks['PreToolUse'][0]['matcher'])
        for tool in ('Read', 'Write', 'Edit', 'MultiEdit', 'NotebookEdit', 'Bash', 'PowerShell'):
            self.assertTrue(matcher.search(tool), tool)
        self.assertFalse(matcher.search('Grep'))
        done = re.compile(hooks['PostToolUse'][0]['matcher'])
        self.assertTrue(done.search('Read'))
        self.assertFalse(done.search('Write'))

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
