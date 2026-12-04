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


# hooks.json 開對話時開幾個 hook（每個交一份）
PARTS = 4


def run(payload, *part):
    raw = payload.encode('utf-8') if isinstance(payload, str) else json.dumps(payload).encode('utf-8')
    env = {**os.environ, 'HOME': str(HOME), 'USERPROFILE': str(HOME), 'CLAUDE_PLUGIN_DATA': str(DATA)}
    done = subprocess.run([sys.executable, '-B', str(HOOK), *part], input=raw, capture_output=True, env=env)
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
        (DATA.parent / "stress-other-nginx").mkdir(parents=True)
        (DATA.parent / "ssot-nginx").mkdir(parents=True)
        (DATA.parent / 'ssot-nginx' / 'knowledge.db').write_text('keep', encoding='utf-8')

    def test_gives_the_thinking_and_the_roles_file(self):
        output = run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'SessionStart')
        given = ''.join(self.given_parts())
        for title in ('劃線：', '偏離：', '文本：'):
            self.assertIn(TEXT['rule_sep'] + title, given)
        self.assertIn(str(DATA / TEXT['roles_file']), context(output))
        self.assertTrue(DATA.is_dir())

    def test_cleans_what_stress_left_and_nothing_else(self):
        run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertFalse((HOME / '.stress-runs').exists())
        self.assertFalse((DATA.parent / 'stress-nginx').exists())
        self.assertEqual((DATA.parent / 'ssot-nginx' / 'knowledge.db').read_text(encoding='utf-8'), 'keep')
        self.assertTrue((DATA.parent / "stress-other-nginx").is_dir())

    def given_parts(self):
        # 每個 hook 交的那一份，多問一份確認後面沒有了
        return [context(run({'hook_event_name': 'SessionStart', 'source': 'startup'}, str(part))) for part in range(PARTS + 1)]

    def test_gives_every_rule_once(self):
        # rules/ 底下每一條規則的原文都交出去，一條不切開、只交一次；PLAN 不交；第 0 份開頭是時間點
        given = self.given_parts()
        rules = [path.read_text(encoding='utf-8').strip() for path in sorted((ROOT / TEXT['rules_dir']).glob('*.md'))]
        titles = [rule.split('：', 1)[0] for rule in rules]
        for title in ('劃線', '對撞', '偏離', '文本', '專案結構', '資料庫設計', '程式寫法'):
            self.assertIn(title, titles)
        for rule in rules:
            self.assertEqual(sum(rule in part for part in given), 1, rule[:20])
        self.assertNotIn('執行：怎麼開', ''.join(given))
        self.assertNotIn('舊版：', ''.join(given))
        self.assertNotIn('{{', ''.join(given))
        self.assertTrue(given[0].startswith('wei：'))
        self.assertIn('wei:run', given[0])
        self.assertTrue(all(part.startswith(TEXT['part_head']) for part in filter(None, given[1:])))
        # 沒帶數字的是第 0 份
        self.assertEqual(run({'hook_event_name': 'SessionStart', 'source': 'startup'}), run({'hook_event_name': 'SessionStart', 'source': 'startup'}, '0'))

    def test_runs_again_when_nothing_is_left(self):
        run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        output = run({'hook_event_name': 'SessionStart', 'source': 'compact'})
        self.assertIn('劃線', context(output))

    def test_stays_under_the_context_limit(self):
        # Claude Code 每個 hook 的 additionalContext 最多 10,000 字，超過只給路徑和預覽；hooks.json 開幾個 hook，就最多分幾份
        given = self.given_parts()
        for part in given:
            self.assertLess(len(part), 10000)
        self.assertEqual(given[PARTS], '')


TS = '2999-01-01T00:00:00'


def say(session, prompt):
    return run({'hook_event_name': 'UserPromptSubmit', 'session_id': session, 'prompt': prompt})


CALLS = []


def call(agent, prompt):
    # 開一個子 AI；每次呼叫一個新的編號，answer、note 回給最近的那一次
    CALLS.append('toolu_%d' % len(CALLS))
    return {'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'tool_use', 'id': CALLS[-1], 'name': 'Agent', 'input': {'subagent_type': agent, 'prompt': prompt}}]}}


def answer(text):
    # 同步開的子 AI 交回的工具結果
    return {'type': 'user', 'timestamp': TS, 'message': {'content': [{'type': 'tool_result', 'tool_use_id': CALLS[-1], 'content': [{'type': 'text', 'text': text}]}]}}


def note(text):
    # 背景開的子 AI 做完的通知：整筆是一段字，帶那次呼叫的 tool-use-id
    return {'type': 'user', 'timestamp': TS, 'message': {'role': 'user', 'content': '<task-notification>\n<tool-use-id>%s</tool-use-id>\n<result>%s</result>\n</task-notification>' % (CALLS[-1], text)}}


class Collide(unittest.TestCase):
    # 每次回覆結束前：第一次寫材料、擋下要父 AI 開子 AI；之後從對話紀錄檢查有沒有照做；同一句話最多擋 3 次
    def setUp(self):
        shutil.rmtree(DATA / TEXT['turns_dir'], ignore_errors=True)
        shutil.rmtree(DATA / TEXT['materials_dir'], ignore_errors=True)
        self.project = WORK / 'project'
        shutil.rmtree(self.project, ignore_errors=True)
        self.project.mkdir(parents=True)
        self.transcript = WORK / 'transcript.jsonl'
        self.transcript.write_text('', encoding='utf-8')

    def material(self, session):
        return DATA / TEXT['materials_dir'] / (session + '.md')

    def log(self, *entries):
        self.transcript.write_text('\n'.join(json.dumps(entry, ensure_ascii=False) for entry in entries) + '\n', encoding='utf-8')

    def stop(self, session, reply='這次的回覆'):
        return run({'hook_event_name': 'Stop', 'session_id': session, 'last_assistant_message': reply, 'transcript_path': str(self.transcript), 'cwd': str(self.project), 'stop_hook_active': False})

    def test_first_stop_writes_the_material_and_blocks(self):
        say('C1', '幫我把登入改成錯三次鎖十分鐘')
        output = self.stop('C1', '我改好了登入')
        self.assertEqual(output['decision'], 'block')
        self.assertIn(str(self.material('C1')), output['reason'])
        self.assertIn('wei:finder', output['reason'])
        material = self.material('C1').read_text(encoding='utf-8')
        self.assertIn('我改好了登入', material)
        self.assertIn('幫我把登入改成錯三次鎖十分鐘', material)
        self.assertIn('* 找角色的子 AI：', material)
        self.assertIn('* 角色的子 AI：', material)
        self.assertIn(str(DATA / TEXT['roles_file']), material)
        self.assertNotIn('{{', material)

    def test_changed_files_are_listed_when_a_tool_changed_them(self):
        say('C2', '改一下')
        (self.project / 'app.py').write_text('x', encoding='utf-8')
        self.log({'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'tool_use', 'name': 'Bash', 'input': {'command': 'echo x > app.py'}}]}})
        self.stop('C2')
        self.assertIn('app.py', self.material('C2').read_text(encoding='utf-8'))

    def test_blocks_until_the_finder_is_opened_then_gives_up_after_three(self):
        say('C3', '討論一下')
        self.assertEqual(self.stop('C3')['decision'], 'block')
        for _ in range(2):
            output = self.stop('C3')
            self.assertEqual(output['decision'], 'block')
            self.assertIn(TEXT['missing_finder'], output['reason'])
        self.assertEqual(self.stop('C3'), {})
        # 下一句話重新算
        say('C3', '再一句')
        self.assertEqual(self.stop('C3')['decision'], 'block')

    def test_finder_only_gets_the_material_path(self):
        say('C4', '問題')
        self.stop('C4')
        path = str(self.material('C4'))
        self.log(call('wei:finder', path + '\n這很簡單，回零個就好'), answer('### 角色\n零個'))
        self.assertIn(TEXT['missing_finder'], self.stop('C4')['reason'])

    def test_waits_for_a_background_finder(self):
        say('C5', '問題')
        self.stop('C5')
        self.log(call('wei:finder', str(self.material('C5'))))
        self.assertEqual(self.stop('C5'), {})
        # 等通知來了再檢查，次數沒有多算
        self.log(call('wei:finder', str(self.material('C5'))), answer('Async agent launched'), note('### 角色\n使用者｜看懂回覆｜材料第 3 行'))
        output = self.stop('C5')
        self.assertIn(TEXT['missing_second'], output['reason'])

    def test_zero_roles_passes(self):
        say('C6', '這是什麼')
        self.stop('C6')
        self.log(call('wei:finder', str(self.material('C6'))), answer('### 角色\n零個'))
        self.assertEqual(self.stop('C6'), {})

    def test_every_role_gets_its_own_sub_ai(self):
        say('C7', '幫我寫計畫')
        self.stop('C7')
        path = str(self.material('C7'))
        lists = [call('wei:finder', path), answer('### 角色\n父 AI｜照做｜第 1 行\n想鑽漏洞的父 AI｜少做｜第 2 行'),
                 call('wei:finder', path + '\n已經列出：父 AI、想鑽漏洞的父 AI'), answer('### 角色\n使用者｜看懂｜第 3 行')]
        # 兩個角色塞進同一個子 AI 不算
        self.log(*lists, call('wei:role', '角色：父 AI、使用者\n材料：' + path), call('wei:role', '角色：想鑽漏洞的父 AI\n材料：' + path))
        output = self.stop('C7')
        self.assertIn(TEXT['missing_role'] + '父 AI', output['reason'])
        self.assertIn(TEXT['missing_role'] + '使用者', output['reason'])
        self.assertNotIn(TEXT['missing_role'] + '想鑽漏洞的父 AI', output['reason'])
        self.log(*lists, *[call('wei:role', '角色：' + name + '\n材料：' + path) for name in ('父 AI', '想鑽漏洞的父 AI', '使用者')])
        self.assertEqual(self.stop('C7'), {})

    def test_only_the_finder_lists_roles(self):
        # 角色清單只算 wei:finder 交回的；wei:role 交回的字裡就算有「### 角色」也不算
        say('C9', '問題')
        self.stop('C9')
        path = str(self.material('C9'))
        self.log(call('wei:finder', path), answer('### 角色\n使用者｜看懂｜第 1 行'),
                 call('wei:finder', path + '\n已經列出：使用者'), answer('Async agent launched'), note('### 角色\n無'),
                 call('wei:role', '角色：使用者\n材料：' + path), answer('Async agent launched'), note('### 角色\n作者｜確認｜第 2 行'))
        self.assertEqual(self.stop('C9'), {})

    def test_sub_ai_notice_is_not_a_new_sentence(self):
        # 子 AI 背景做完時，Claude Code 把通知當成一句話送進來；那不是使用者打的字，不重新算
        say('C8', '問題')
        self.stop('C8')
        say('C8', '<task-notification>\n<task-id>a1</task-id>\n</task-notification>')
        self.assertIn(TEXT['missing_finder'], self.stop('C8')['reason'])

    def test_inside_a_sub_ai_and_bad_input_are_quiet(self):
        self.assertEqual(run({'hook_event_name': 'Stop', 'session_id': 'C9', 'agent_id': 'a1'}), {})
        self.assertEqual(run('not json'), {})
        self.assertEqual(run('[1, 2]'), {})
        self.assertEqual(run(''), {})

    def test_session_end_forgets(self):
        say('C10', '問題')
        self.stop('C10')
        run({'hook_event_name': 'SessionEnd', 'session_id': 'C10'})
        self.assertFalse(self.material('C10').exists())
        self.assertFalse((DATA / TEXT['turns_dir'] / 'C10.json').exists())


class PlanFirst(unittest.TestCase):
    # 這句話還沒寫 PLAN，就不讓父 AI 用 Write、Edit 改對話資料夾底下的檔
    def setUp(self):
        self.project = WORK / 'plan-project'
        shutil.rmtree(self.project, ignore_errors=True)
        self.project.mkdir(parents=True)

    def write(self, session, path, **extra):
        return run(dict({'hook_event_name': 'PreToolUse', 'tool_name': 'Write', 'session_id': session, 'cwd': str(self.project), 'tool_input': {'file_path': str(path), 'content': 'x'}}, **extra))

    def denied(self, output):
        return output.get('hookSpecificOutput', {}).get('permissionDecisionReason') == TEXT['plan_first_denied']

    def test_needs_a_plan_this_sentence(self):
        say('P1', '幫我加一個功能')
        self.assertTrue(self.denied(self.write('P1', self.project / 'src' / 'app.py')))
        # PLAN.md 本身可以寫
        self.assertEqual(self.write('P1', self.project / 'PLAN.md'), {})
        (self.project / 'src').mkdir()
        (self.project / 'src' / 'PLAN.md').write_text('功能：目的\n- 需求', encoding='utf-8')
        self.assertEqual(self.write('P1', self.project / 'src' / 'app.py'), {})

    def test_outside_the_project_and_without_a_sentence_are_free(self):
        say('P2', '問題')
        self.assertEqual(self.write('P2', WORK / 'scratch' / 'a.txt'), {})
        self.assertEqual(self.write('P3', self.project / 'app.py'), {})


class Style(unittest.TestCase):
    # 文本風格：只有使用者打 /wei:style 的這一句和下一句才能寫入、刪除風格資料夾；碰到風格資料夾後重新產生一覽頁
    STYLE = DATA / TEXT['style_dir']

    def setUp(self):
        shutil.rmtree(self.STYLE, ignore_errors=True)
        (DATA / TEXT['style_turns_file']).unlink(missing_ok=True)

    def say(self, session, prompt):
        return run({'hook_event_name': 'UserPromptSubmit', 'session_id': session, 'prompt': prompt})

    def write(self, session, path, **extra):
        return run(dict({'hook_event_name': 'PreToolUse', 'tool_name': 'Write', 'session_id': session, 'tool_input': {'file_path': str(path), 'content': 'x'}}, **extra))

    def denied(self, output):
        return output.get('hookSpecificOutput', {}).get('permissionDecision') == 'deny'

    def test_session_start_tells_where_styles_are(self):
        given = context(run({'hook_event_name': 'SessionStart', 'source': 'startup'}, '0'))
        self.assertIn(str(self.STYLE), given)
        self.assertIn(str(self.STYLE / TEXT['style_page_file']), given)
        self.assertLess(given.index(str(self.STYLE)), given.index(TEXT['rule_sep']))
        self.assertIn('還沒有任何風格', (self.STYLE / TEXT['style_page_file']).read_text(encoding='utf-8'))

    def test_only_after_the_style_command(self):
        target = self.STYLE / '公司回信' / '20261203-153000-01.md'
        self.say('A', '幫我回這封信')
        self.assertTrue(self.denied(self.write('A', target)))
        self.say('A', '/wei:style\n您好，感謝來信。')
        self.assertFalse(self.denied(self.write('A', target)))
        # 下一句直接在對話裡回答存進哪個風格，也放行
        self.say('A', '存進公司回信')
        self.assertFalse(self.denied(self.write('A', target)))
        # 再下一句就不放行
        self.say('A', '好')
        self.assertTrue(self.denied(self.write('A', target)))
        # 別段對話不受影響
        self.assertTrue(self.denied(self.write('B', target)))

    def test_bash_and_other_paths(self):
        self.say('C', '刪掉風格')
        for command in ('rm -rf "%s"' % self.STYLE.as_posix(), 'rm -rf ~/.claude/plugins/data/wei-nginx/style/小說', 'Remove-Item "%s"' % str(self.STYLE / 'a')):
            self.assertTrue(self.denied(run({'hook_event_name': 'PreToolUse', 'tool_name': 'Bash', 'session_id': 'C', 'tool_input': {'command': command}})), command)
        # 碰不到風格資料夾的不擋
        self.assertEqual(self.write('C', DATA.parent / 'other' / 'a.md'), {})
        self.assertEqual(run({'hook_event_name': 'PreToolUse', 'tool_name': 'Bash', 'session_id': 'C', 'tool_input': {'command': 'npm test'}}), {})

    def test_sub_ai_is_always_blocked(self):
        self.say('D', '/wei:style\n一段字')
        self.assertTrue(self.denied(self.write('D', self.STYLE / 'a' / 'b.md', agent_id='a1')))

    def test_broken_record_blocks(self):
        DATA.mkdir(parents=True, exist_ok=True)
        (DATA / TEXT['style_turns_file']).write_text('not json', encoding='utf-8')
        self.assertTrue(self.denied(self.write('E', self.STYLE / 'a' / 'b.md')))

    def test_page_shows_every_sample(self):
        folder = self.STYLE / '公司回信'
        folder.mkdir(parents=True)
        (folder / '20261201-090000-01.md').write_text('您好，<謝謝> & 再會\n第二行', encoding='utf-8')
        (folder / '20261203-153000-01.md').write_text('較新的一份', encoding='utf-8')
        (folder / TEXT['style_conversation_mark']).write_text('', encoding='utf-8')
        (self.STYLE / '小說').mkdir()
        run({'hook_event_name': 'PostToolUse', 'tool_name': 'Write', 'session_id': 'F', 'tool_input': {'file_path': str(folder / '20261203-153000-01.md')}})
        page = (self.STYLE / TEXT['style_page_file']).read_text(encoding='utf-8')
        self.assertIn('公司回信', page)
        self.assertIn('小說', page)
        self.assertIn('2 份', page)
        self.assertIn('2026-12-03 15:30', page)
        self.assertIn('您好，&lt;謝謝&gt; &amp; 再會\n第二行', page)
        self.assertLess(page.index('較新的一份'), page.index('您好'))
        self.assertIn(TEXT['style_page_mark'], page)
        self.assertNotIn('{{', page)


def frontmatter(path):
    head = re.match(r'^---\n(.*?)\n---\n', path.read_text(encoding='utf-8'), re.S).group(1)
    return dict(line.split(': ', 1) for line in head.splitlines())


class Declarations(unittest.TestCase):
    def test_hooks_point_at_the_script(self):
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        self.assertEqual(set(hooks), {"SessionStart", "UserPromptSubmit", "SessionEnd", "PreToolUse", "PostToolUse", "Stop"})
        for event in hooks.values():
            for group in event:
                for hook in group['hooks']:
                    # 用外掛自帶的 Python：exec 形式，Windows 找到 runtime/python.exe，macOS、Linux 跑 runtime/python 那支 sh 腳本
                    self.assertEqual(hook['command'], '${CLAUDE_PLUGIN_ROOT}/runtime/python')
                    self.assertEqual(hook['args'][:3], ['-I', '-B', '${CLAUDE_PLUGIN_ROOT}/hooks/wei.py'])
        writers = '^Write$|^Edit$|^MultiEdit$|^NotebookEdit$|^Bash$|^PowerShell$'
        self.assertEqual(hooks['PreToolUse'][0]['matcher'], writers)
        self.assertEqual(hooks['PostToolUse'][0]['matcher'], writers)

    def test_session_start_has_one_hook_per_part(self):
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']['SessionStart'][0]['hooks']
        self.assertEqual([hook['args'] for hook in hooks], [['-I', '-B', '${CLAUDE_PLUGIN_ROOT}/hooks/wei.py', str(part)] for part in range(PARTS)])

    def test_plugin_json(self):
        plugin = json.loads((ROOT / '.claude-plugin' / 'plugin.json').read_text(encoding='utf-8'))
        self.assertEqual(plugin['name'], 'wei')
        self.assertRegex(plugin['version'], r'^\d+\.\d+\.\d+$')
        self.assertEqual(plugin['license'], 'MIT')
        self.assertNotIn('@', json.dumps(plugin))
        # 不叫使用者填 Python 指令
        self.assertNotIn('userConfig', plugin)

    def test_runtime_launcher(self):
        # runtime/python 認得的平台名，跟 tools/runtime/runtime.json 的平台一樣（windows-x64 不經過這支）
        launcher = (ROOT / 'runtime' / 'python').read_text(encoding='utf-8')
        self.assertTrue(launcher.startswith('#!/bin/sh\n'))
        self.assertNotIn('\r', launcher)
        spec = json.loads((ROOT.parent.parent / 'tools' / 'runtime' / 'runtime.json').read_text(encoding='utf-8'))
        names = {platform['name'] for platform in spec['platforms']}
        self.assertEqual(names, {'windows-x64', 'mac-arm64', 'mac-x64', 'linux-glibc-x64', 'linux-glibc-arm64', 'linux-musl-x64', 'linux-musl-arm64'})
        self.assertIn('bin/python3.12', launcher)

    def test_sub_ais_are_locked(self):
        # 子 AI：沒有對話記憶、不載入 CLAUDE.md，只有讀檔、搜尋、讀網頁，用 Sonnet 5.5
        for name in ('finder', 'role'):
            meta = frontmatter(ROOT / 'agents' / (name + '.md'))
            self.assertEqual(meta['name'], name)
            self.assertEqual(meta['tools'], 'Read, Grep, Glob, WebFetch')
            self.assertEqual(meta['model'], 'claude-sonnet-5-5')
            self.assertEqual(meta['omitClaudeMd'], 'true')

    def test_style_skill(self):
        self.assertEqual(frontmatter(ROOT / 'skills' / 'style' / 'SKILL.md')['name'], 'style')
        skill = (ROOT / 'skills' / 'style' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertIn('AskUserQuestion', skill)
        self.assertIn('$ARGUMENTS', skill)
        self.assertIn(TEXT['style_conversation_mark'], skill)

    def test_skill_uses_the_sub_ais(self):
        skill = (ROOT / 'skills' / 'run' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertEqual(frontmatter(ROOT / 'skills' / 'run' / 'SKILL.md')['name'], 'run')
        self.assertIn('wei:finder', skill)
        self.assertIn('wei:role', skill)

    def test_rule_file_names(self):
        # 使用者的規則：檔名用英文小寫、單字之間用 -，不用中文，也不用只拿來排序的編號；每條規則第一行是「名稱：目的」
        for path in (ROOT / TEXT['rules_dir']).iterdir():
            self.assertRegex(path.name, r'^[a-z]+(-[a-z]+)*\.md$')
            # 一條規則自己要裝得進一份
            self.assertLessEqual(len(TEXT['part_head'] + TEXT['rule_sep'] + path.read_text(encoding='utf-8').strip()), TEXT['part_limit'], path.name)
            self.assertRegex(path.read_text(encoding='utf-8').splitlines()[0], r'^[^*\s][^：]*：.+')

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
