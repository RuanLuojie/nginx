# disegno 的測試：開對話時交的指路、改畫面檔前沒讀完規則就擋下、宣告檔、規則檔的格式、範本不接網路、程式不用分支語法。不開 Claude，不花額度。
# 測的是編好的程式：先編出這台電腦的那一支（Windows 放 bin/disegno.exe，其他放 bin/<平台>/disegno），再跑這份測試
import contextlib, json, os, pathlib, re, shutil, subprocess, sys, tempfile, threading, time, unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]
# Windows 直接啟動 disegno.exe；Linux 經過 bin/disegno 這支腳本挑平台，跟 Claude Code 啟動的方式一樣
HOOK = [str(ROOT / 'bin' / {'nt': 'disegno.exe'}.get(os.name, 'disegno'))]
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
    done = subprocess.run(HOOK, input=raw, capture_output=True, env=dict(os.environ, CLAUDE_PLUGIN_DATA=str(DATA)))
    return json.loads(done.stdout.decode('utf-8'))


def fill(writing):
    # 把管子塞滿，之後寫進去的都會停住
    with contextlib.suppress(OSError):
        os.write(writing, b' ' * (1 << 20))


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
        run({'hook_event_name': 'SessionStart', 'session_id': 'quiet', 'source': 'startup'})
        self.assertEqual(run({'hook_event_name': 'UserPromptSubmit', 'session_id': 'quiet', 'prompt': '做一個畫面'}), {})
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
        started = [subprocess.Popen(HOOK, stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env) for _ in events]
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
        self.assertEqual(set(hooks), {'SessionStart', 'UserPromptSubmit', 'PreToolUse', 'PostToolUse', 'Stop', 'SessionEnd'})
        for groups in hooks.values():
            for group in groups:
                for hook in group['hooks']:
                    # 不用先裝東西、安裝時不用填設定：直接啟動外掛裡編好的程式
                    self.assertEqual(hook['command'], '${CLAUDE_PLUGIN_ROOT}/bin/disegno')
                    # 要有 args（空的也要）：Claude Code 才會直接啟動這支程式，Windows 上才找得到同名的 .exe；沒有 args 會當成一行指令交給 shell
                    self.assertEqual(hook['args'], [])
        launcher = (ROOT / 'bin' / 'disegno').read_bytes()
        self.assertTrue(launcher.startswith(b'#!/bin/sh\n'))
        self.assertNotIn(b'\r', launcher)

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
        self.assertNotIn('userConfig', plugin)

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


class Siblings(unittest.TestCase):
    # 同市集的外掛開著、這段對話卻沒啟動（例：被同名外掛蓋掉）：第一句話告訴使用者一次。外掛移除後，還開著的對話叫 hook 不留東西
    def setUp(self):
        self.work = pathlib.Path(tempfile.mkdtemp(prefix='disegno-sib-'))
        self.addCleanup(shutil.rmtree, self.work, True)
        self.plugins = self.work / 'plugins'
        self.data = self.plugins / 'data' / 'disegno-nginx'
        # 程式放一份到像快取的位置，才能放 .orphaned_at
        self.root = self.plugins / 'cache' / 'nginx' / 'disegno' / '1'
        shutil.copytree(ROOT / 'bin', self.root / 'bin')
        shutil.copytree(ROOT / 'text', self.root / 'text')
        shutil.copytree(ROOT / 'rules', self.root / 'rules')
        shutil.copytree(ROOT / '.claude-plugin', self.root / '.claude-plugin')
        self.sibling = self.plugins / 'cache' / 'nginx' / 'wei' / '1'
        (self.sibling / 'text').mkdir(parents=True)
        (self.sibling / 'text' / 'running.json').write_text('{"dir": "running"}', encoding='utf-8')
        self.enable({'disegno@nginx': True, 'wei@nginx': True, 'other@else': True})
        self.install('disegno', 'wei')

    def enable(self, plugins):
        (self.work / 'settings.json').write_text(json.dumps({'enabledPlugins': plugins}), encoding='utf-8')

    def install(self, *names):
        places = {name + '@nginx': [{'installPath': str(self.plugins / 'cache' / 'nginx' / name / '1')}] for name in names}
        (self.plugins / 'installed_plugins.json').write_text(json.dumps({'version': 2, 'plugins': places}), encoding='utf-8')

    def send(self, name, **extra):
        env = {**os.environ, 'CLAUDE_PLUGIN_DATA': str(self.data), 'HOME': str(self.work), 'USERPROFILE': str(self.work)}
        done = subprocess.run([str(self.root / 'bin' / pathlib.Path(HOOK[0]).name)], input=json.dumps({'hook_event_name': name, 'session_id': 'A', 'cwd': str(self.work), 'prompt': '你好', **extra}).encode(), capture_output=True, env=env)
        return json.loads(done.stdout.decode('utf-8'))

    def test_tells_once_when_a_sibling_did_not_start(self):
        self.send('SessionStart')
        first = self.send('UserPromptSubmit')
        self.assertIn('wei', context(first))
        self.assertNotIn('{{', context(first))
        self.assertEqual(list(first), ['hookSpecificOutput'])
        self.assertEqual(self.send('UserPromptSubmit'), {})

    def test_quiet_when_the_sibling_started(self):
        mark = self.plugins / 'data' / 'wei-nginx' / 'running' / 'A'
        mark.parent.mkdir(parents=True)
        mark.touch()
        self.send('SessionStart')
        self.assertEqual(self.send('UserPromptSubmit'), {})

    def test_only_the_first_running_plugin_tells(self):
        # 三個裡一個沒啟動：有啟動的兩個，只由名稱排前面的說
        other = self.plugins / 'cache' / 'nginx' / 'ssot' / '1' / 'text'
        other.mkdir(parents=True)
        (other / 'running.json').write_text('{"dir": "running"}', encoding='utf-8')
        self.enable({'disegno@nginx': True, 'wei@nginx': True, 'ssot@nginx': True})
        self.install('disegno', 'wei', 'ssot')
        mark = self.plugins / 'data' / 'ssot-nginx' / 'running' / 'A'
        mark.parent.mkdir(parents=True)
        mark.touch()
        self.send('SessionStart')
        self.assertEqual(self.send('UserPromptSubmit') == {}, False)

    def test_quiet_when_disabled_or_too_old_to_mark(self):
        self.enable({'disegno@nginx': True, 'wei@nginx': False})
        self.send('SessionStart')
        self.assertEqual(self.send('UserPromptSubmit'), {})
        self.enable({'disegno@nginx': True, 'wei@nginx': True})
        (self.sibling / 'text' / 'running.json').unlink()
        self.send('SessionStart', session_id='B')
        self.assertEqual(self.send('UserPromptSubmit', session_id='B'), {})

    def test_mark_lasts_as_long_as_the_session(self):
        self.send('SessionStart')
        self.assertTrue((self.data / 'running' / 'A').exists())
        self.send('SessionEnd')
        self.assertFalse((self.data / 'running' / 'A').exists())

    def test_points_on_the_first_sentence_when_loaded_into_an_open_conversation(self):
        # 開著的對話換上這一版：沒有開對話的事件，第一個事件就是送出一句話；這一句話交指路，跟開對話時交的一樣，
        # 這時不看別的外掛有沒有啟動（一起載入的外掛還在記）；下一句話才看，真的沒啟動的只說一次
        expected = context(self.send('SessionStart', session_id='S'))
        first = self.send('UserPromptSubmit')
        self.assertEqual(first, {'hookSpecificOutput': {'hookEventName': 'UserPromptSubmit', 'additionalContext': expected}})
        self.assertIn(str(self.root / 'rules'), expected)
        version = json.loads((ROOT / '.claude-plugin' / 'plugin.json').read_text(encoding='utf-8'))['version']
        self.assertEqual((self.data / 'running' / 'A').read_text(encoding='utf-8'), version)
        self.assertIn('wei', context(self.send('UserPromptSubmit')))
        self.assertEqual(self.send('UserPromptSubmit'), {})
        # 一起載入的外掛記好了：下一句話不說
        mark = self.plugins / 'data' / 'wei-nginx' / 'running' / 'B'
        mark.parent.mkdir(parents=True)
        mark.touch()
        self.assertEqual(context(self.send('UserPromptSubmit', session_id='B')), expected)
        self.assertEqual(self.send('UserPromptSubmit', session_id='B'), {})

    def test_points_again_when_the_record_is_from_another_version(self):
        # 紀錄是別的版本留下的（開著的對話又換了一版；0.2.0 記的是空的檔）：這一版的指路再交一次
        expected = context(self.send('SessionStart'))
        for old in ('', '0.0.1'):
            (self.data / 'running' / 'A').write_text(old, encoding='utf-8')
            self.assertEqual(context(self.send('UserPromptSubmit')), expected, old)

    def test_points_again_after_compaction_even_with_a_record(self):
        # 對話壓縮後重開，Claude 手上沒有指路了：紀錄是這一版，開對話的事件還是交
        expected = context(self.send('SessionStart'))
        self.assertTrue(expected)
        self.assertEqual(context(self.send('SessionStart', source='compact')), expected)

    def test_a_check_that_was_stopped_is_told(self):
        # 檢查做到一半停掉：下一句話交給 Claude 是哪一種，由它告訴使用者，一次只講一次；還在做的不講、做完的不留紀錄
        words = json.loads((ROOT / 'text' / 'running.json').read_text(encoding='utf-8'))
        guard = words['undone_names']['PreToolUse']
        marks = self.data / words['undone_dir']
        self.install('disegno')
        self.send('SessionStart')
        self.assertEqual(list(marks.glob('*')), [])
        # 輸出沒有人收、管子又滿了：程式停在印結果的地方，這時還在做
        reading, writing = os.pipe()
        self.addCleanup(os.close, reading)
        threading.Thread(target=fill, args=(writing,), daemon=True).start()
        time.sleep(0.5)
        env = {**os.environ, 'CLAUDE_PLUGIN_DATA': str(self.data), 'HOME': str(self.work), 'USERPROFILE': str(self.work)}
        working = subprocess.Popen([str(self.root / 'bin' / pathlib.Path(HOOK[0]).name)], stdin=subprocess.PIPE, stdout=writing, env=env)
        self.addCleanup(working.wait)
        self.addCleanup(working.kill)
        working.stdin.write(json.dumps({'hook_event_name': 'PreToolUse', 'session_id': 'A', 'tool_name': 'Write', 'tool_input': {'file_path': 'a.html'}}).encode('utf-8'))
        working.stdin.close()
        until = time.time() + 10
        while not list(marks.glob('A.*')) and time.time() < until:
            time.sleep(0.05)
        self.assertEqual(len(list(marks.glob('A.*'))), 1)
        self.assertEqual(self.send('UserPromptSubmit'), {})
        working.kill()
        working.wait()
        told = self.send('UserPromptSubmit')
        sentence = words['undone'].replace('{{names}}', guard)
        self.assertEqual(context(told), words['tell_ask'].replace('{{sentence}}', sentence).replace('{{do}}', words['undone_do']))
        self.assertEqual(list(told), ['hookSpecificOutput'])
        self.assertEqual(self.send('UserPromptSubmit'), {})
        self.assertEqual(list(marks.glob('*')), [])
        # 回覆要結束時沒講到：擋下，交回要講的事；講了就放行，之後的回覆不再管
        left = {'decision': 'block', 'reason': words['tell_left'] + context(told)}
        self.assertEqual(self.send('Stop', last_assistant_message='改好了'), left)
        # 同一輪又被擋下（例：別的外掛）、重打時拿掉了，照樣擋；換了排版也算
        self.assertEqual(self.send('Stop', last_assistant_message='改好了。' + sentence, stop_hook_active=True), {})
        self.assertEqual(self.send('Stop', last_assistant_message='改好了。沒有檢查沒做完', stop_hook_active=True), left)
        self.assertEqual(self.send('Stop', last_assistant_message='改好了。\n\n**' + sentence + '** 不用做什麼', stop_hook_active=True), {})
        self.assertEqual(self.send('Stop', last_assistant_message='再改好了'), {})

    def test_leaves_nothing_after_removal(self):
        (self.root / '.orphaned_at').touch()
        self.install('wei')
        for name in ('SessionStart', 'UserPromptSubmit', 'PreToolUse', 'PostToolUse', 'Stop', 'SessionEnd'):
            self.assertEqual(self.send(name), {}, name)
        self.assertFalse(self.data.exists())

    def test_old_version_keeps_working_after_an_update(self):
        (self.root / '.orphaned_at').touch()
        self.assertNotEqual(self.send('SessionStart'), {})


class NoBranches(unittest.TestCase):
    # 使用者的規則：程式裡不用 if、三元、switch、try、and/or；外部依賴的邊界只在 Edge.cs 用 try/catch 處理
    def test_no_branch_syntax(self):
        code = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:[^"]|"")*"|"(?:[^"\\\n]|\\.)*"|\'(?:[^\'\\\n]|\\.)+\'', re.S)
        forbidden = re.compile(r'\b(?:if|else|switch|try|catch|finally|when|and|or)\b|&&|\|\||\?\?|\?\.| \? ')
        allowed = {'Edge.cs': {'try', 'catch'}}
        found = []
        sources = sorted((ROOT / 'src' / 'Disegno').glob('*.cs'))
        self.assertTrue(sources)
        for path in sources:
            text = code.sub(lambda match: '\n' * match.group(0).count('\n'), path.read_text(encoding='utf-8'))
            for number, line in enumerate(text.split('\n'), 1):
                found += ['%s:%d %s' % (path.name, number, word.strip()) for word in forbidden.findall(line) if word.strip() not in allowed.get(path.name, set())]
        self.assertEqual(found, [])


if __name__ == '__main__':
    unittest.main()
