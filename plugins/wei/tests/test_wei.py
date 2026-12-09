# wei 的測試：hook 在每種事件給的東西、清掉 stress 留下的東西、宣告檔、不開子 AI、程式不用分支語法。不開 Claude，不花額度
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


# 假的 claude：放在 PATH 最前面，被叫到就記一筆；wei 不開子 AI，所以任何時候都不該有紀錄
FAKE_BIN = WORK / 'bin'
FAKE_LOG = WORK / 'calls.jsonl'
FAKE = '''#!/usr/bin/env python3
import json, os, sys
with open(os.environ['FAKE_LOG'], 'a', encoding='utf-8') as log:
    log.write(json.dumps({'args': sys.argv[1:]}, ensure_ascii=False) + '\\n')
'''
FAKE_BIN.mkdir(parents=True, exist_ok=True)
(FAKE_BIN / 'claude').write_text(FAKE, encoding='utf-8')
(FAKE_BIN / 'claude').chmod(0o755)


def run(payload, *part, **extra):
    raw = payload.encode('utf-8') if isinstance(payload, str) else json.dumps(payload).encode('utf-8')
    env = {key: value for key, value in os.environ.items() if key != 'CLAUDE_PID'}
    env = {**env, 'HOME': str(HOME), 'USERPROFILE': str(HOME), 'CLAUDE_PLUGIN_DATA': str(DATA), 'FAKE_LOG': str(FAKE_LOG),
           'PATH': str(FAKE_BIN) + os.pathsep + env.get('PATH', ''), **extra}
    done = subprocess.run([sys.executable, '-B', str(HOOK), *part], input=raw, capture_output=True, env=env)
    return json.loads(done.stdout.decode('utf-8'))


def calls():
    # 假的 claude 每一次被叫的紀錄
    return [json.loads(line) for line in FAKE_LOG.read_text(encoding='utf-8').splitlines()] if FAKE_LOG.exists() else []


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
        DATA.mkdir(parents=True, exist_ok=True)
        (DATA / 'reminded.json').write_text('[]', encoding='utf-8')
        (DATA / 'runs').mkdir(parents=True, exist_ok=True)
        (DATA / 'runs' / 'S1.md').write_text('舊的 /wei:run 材料', encoding='utf-8')

    def test_gives_the_thinking_and_the_roles_file(self):
        output = run({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': 'S1'})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'SessionStart')
        given = ''.join(self.given_parts())
        for title in ('劃線：', '偏離：', '文本：'):
            self.assertIn(TEXT['rule_sep'] + title, given)
        self.assertIn(str(DATA / TEXT['roles_file']), context(output))
        # 這段對話的草稿檔，寫成絕對路徑
        self.assertIn(str(DATA / TEXT['drafts_dir'] / 'S1.md'), context(output))
        self.assertTrue(DATA.is_dir())

    def test_cleans_what_old_versions_left_and_nothing_else(self):
        run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertFalse((HOME / '.stress-runs').exists())
        self.assertFalse((DATA.parent / 'stress-nginx').exists())
        self.assertFalse((DATA / 'reminded.json').exists())
        self.assertFalse((DATA / 'runs').exists())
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
        for title in ('劃線', '找根本', '偏離', '文本', '專案結構', '資料庫設計', '程式寫法'):
            self.assertIn(title, titles)
        for rule in rules:
            self.assertEqual(sum(rule in part for part in given), 1, rule[:20])
        self.assertNotIn('執行：怎麼開', ''.join(given))
        self.assertNotIn('舊版：', ''.join(given))
        self.assertNotIn('{{', ''.join(given))
        self.assertTrue(given[0].startswith('wei：'))
        self.assertNotIn('wei:run', given[0])
        self.assertTrue(all(part.startswith(TEXT['part_head']) for part in filter(None, given[1:])))
        # 沒帶數字的是第 0 份
        self.assertEqual(run({'hook_event_name': 'SessionStart', 'source': 'startup'}), run({'hook_event_name': 'SessionStart', 'source': 'startup'}, '0'))

    def test_runs_again_when_nothing_is_left(self):
        # 壓縮對話後第 0 份照樣整份再交一次
        first = context(run({'hook_event_name': 'SessionStart', 'source': 'startup'}))
        output = run({'hook_event_name': 'SessionStart', 'source': 'compact'})
        self.assertEqual(context(output), first)

    def test_stays_under_the_context_limit(self):
        # Claude Code 每個 hook 的 additionalContext 最多 10,000 字，超過只給路徑和預覽；hooks.json 開幾個 hook，就最多分幾份
        given = self.given_parts()
        for part in given:
            self.assertLess(len(part), 10000)
        self.assertEqual(given[PARTS], '')


TS = '2999-01-01T00:00:00'


def say(session, prompt):
    return run({'hook_event_name': 'UserPromptSubmit', 'session_id': session, 'prompt': prompt})


def load_hook():
    # 不經過 stdin，直接拿 wei.py 裡的函式來測（拿掉最後一行讀輸入、印結果的那一句）
    source = HOOK.read_text(encoding='utf-8').rsplit('\nprint(', 1)[0]
    space = {'__file__': str(HOOK), '__name__': 'wei'}
    argv, sys.argv = sys.argv, [str(HOOK)]
    exec(compile(source, str(HOOK), 'exec'), space)
    sys.argv = argv
    return space


class Collide(unittest.TestCase):
    # 父 AI 寫好草稿：程式寫材料、刪掉草稿、提醒父 AI 讀材料自己撞（不開子 AI）；結束回覆時這一句話還沒存過草稿就擋，存過了，改好的定稿不再撞
    def setUp(self):
        (DATA / TEXT['roles_file']).unlink(missing_ok=True)
        for name in ('turns_dir', 'materials_dir', 'drafts_dir', 'plans_dir'):
            shutil.rmtree(DATA / TEXT[name], ignore_errors=True)
        FAKE_LOG.unlink(missing_ok=True)
        self.project = WORK / 'project'
        shutil.rmtree(self.project, ignore_errors=True)
        self.project.mkdir(parents=True)
        self.transcript = WORK / 'transcript.jsonl'
        self.transcript.write_text('', encoding='utf-8')

    def material(self, session):
        return DATA / TEXT['materials_dir'] / (session + '.md')

    def draft_path(self, session):
        return DATA / TEXT['drafts_dir'] / (session + '.md')

    def got(self, session, output):
        # 交給父 AI 的是提醒：材料檔在哪、自己照對撞規則撞；交回材料的內容
        path = self.material(session)
        self.assertEqual(context(output), TEXT['draft_done'].replace('{{material}}', str(path)))
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'PostToolUse')
        return path.read_text(encoding='utf-8')

    def log(self, *entries):
        self.transcript.write_text('\n'.join(json.dumps(entry, ensure_ascii=False) for entry in entries) + '\n', encoding='utf-8')

    def stop(self, session, final='我改好了登入'):
        return run({'hook_event_name': 'Stop', 'session_id': session, 'last_assistant_message': final, 'transcript_path': str(self.transcript), 'cwd': str(self.project), 'stop_hook_active': True})

    def written(self, session, path, text, tool='Write', **extra):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')
        return run({'hook_event_name': 'PostToolUse', 'tool_name': tool, 'session_id': session, 'cwd': str(self.project), 'transcript_path': str(self.transcript),
                    'tool_input': {'file_path': str(path), 'content': text}}, **extra)

    def draft(self, session, text='我改好了登入', **extra):
        return self.written(session, self.draft_path(session), text, **extra)

    def test_stop_without_a_draft_blocks_every_time(self):
        say('C1', '討論一下')
        for _ in range(5):
            output = self.stop('C1')
            self.assertEqual(output['decision'], 'block')
            self.assertEqual(output['reason'], TEXT['stop_draft'].replace('{{draft}}', str(self.draft_path('C1'))))
        # 下一句話撞過的草稿要重新撞
        self.draft('C1')
        self.assertEqual(self.stop('C1'), {})
        say('C1', '再一句')
        self.assertEqual(self.stop('C1')['decision'], 'block')

    def test_changed_final_is_not_collided_again(self):
        # 照撞的結果改好的定稿跟草稿不一樣，照樣放行，不再撞第二次
        say('C14', '問題')
        self.draft('C14', '第一版')
        made = len(calls())
        for final in ('第一版', '照撞的結果改好的第二版', ''):
            self.assertEqual(self.stop('C14', final), {}, final)
        self.assertEqual(len(calls()), made)

    def test_without_a_record_does_not_block(self):
        # 沒記到使用者這一句話，沒有東西可以比
        self.assertEqual(self.stop('C16', '隨便'), {})

    def test_material_has_every_sentence_and_rule(self):
        say('C17', '第三句')
        self.log({'type': 'user', 'timestamp': '2000-01-01T00:00:00', 'message': {'content': '第一句'}},
                 {'type': 'user', 'isMeta': True, 'message': {'content': 'Stop hook feedback:\nwei：擋下'}},
                 {'type': 'user', 'isCompactSummary': True, 'message': {'content': '對話摘要'}},
                 {'type': 'user', 'message': {'content': [{'type': 'tool_result', 'content': '工具結果'}]}},
                 {'type': 'user', 'message': {'content': [{'type': 'text', 'text': '第二句 {{prompt}}'}, {'type': 'text', 'text': '<system-reminder>提醒</system-reminder>'}]}},
                 {'type': 'user', 'message': {'content': '<task-notification>\n<task-id>a1</task-id>\n</task-notification>'}},
                 {'type': 'user', 'message': {'content': '第三句'}})
        self.draft('C17')
        material = self.material('C17').read_text(encoding='utf-8')
        sentences = material.split('## 使用者在這段對話打的每一句')[1].split('## 這句話之後改過的檔')[0]
        self.assertIn('第一句' + TEXT['sentence_sep'] + '第二句 {{prompt}}' + TEXT['sentence_sep'] + '第三句', sentences)
        for text in ('擋下', '對話摘要', '工具結果', '提醒', 'task-id'):
            self.assertNotIn(text, sentences)
        for path in (ROOT / TEXT['rules_dir']).glob('*.md'):
            self.assertIn('- ' + str(path), material)
        self.assertIn(TEXT['no_style'], material)
        # 有對話用的風格，附那個風格的資料夾
        style = DATA / TEXT['style_dir'] / '聊天'
        style.mkdir(parents=True, exist_ok=True)
        (style / TEXT['style_conversation_mark']).write_text('', encoding='utf-8')
        self.addCleanup(shutil.rmtree, style, True)
        self.draft('C17')
        self.assertIn('- ' + str(style), self.material('C17').read_text(encoding='utf-8'))

    def plan_material(self, session, path):
        hook = load_hook()
        return DATA / TEXT['materials_dir'] / hook['plan_name'](session, path)

    def test_saved_plan_is_collided(self):
        # 存好 PLAN.md（Write、Edit 都算，檔名不分大小寫）就寫那一份的材料、提醒父 AI 自己撞；每一份 PLAN 的材料各自一個檔；不算回覆撞過
        say('C18', '幫我加登入')
        plan = self.project / 'src' / 'Plan.md'
        other = self.project / 'PLAN.md'
        for path, tool in ((plan, 'Edit'), (other, 'Write')):
            output = self.written('C18', path, '登入：讓帳號進站台\n- 錯三次鎖十分鐘', tool=tool)
            material = self.plan_material('C18', path)
            self.assertEqual(context(output), TEXT['plan_done'].replace('{{plan}}', str(path)).replace('{{material}}', str(material)))
            text = material.read_text(encoding='utf-8')
            for part in (str(path), '幫我加登入', str(DATA / TEXT['roles_file'])):
                self.assertIn(part, text)
            self.assertNotIn('{{', text)
        # 這一句話才新建的 PLAN，沒有改之前的
        self.assertIn(TEXT['no_before'], self.plan_material('C18', plan).read_text(encoding='utf-8'))
        self.assertEqual(self.stop('C18')['decision'], 'block')
        # wei 自己資料夾裡的 PLAN.md 不撞
        self.assertEqual(self.written('C18', DATA / 'PLAN.md', 'x'), {})
        self.assertEqual(calls(), [])

    def test_draft_is_collided_and_removed(self):
        say('C2', '幫我把登入改成錯三次鎖十分鐘')
        material = self.got('C2', self.draft('C2'))
        self.assertFalse(self.draft_path('C2').exists())
        # 材料：草稿、使用者這句話、漏掉的角色紀錄；不再放給子 AI 的說明
        for text in ('我改好了登入', '幫我把登入改成錯三次鎖十分鐘', str(DATA / TEXT['roles_file'])):
            self.assertIn(text, material)
        self.assertNotIn('{{', material)
        self.assertNotIn('子 AI', material)
        # 不開任何子 AI
        self.assertEqual(calls(), [])
        # 撞過了，定稿是撞過的草稿就放行
        self.assertEqual(self.stop('C2'), {})

    def test_changed_files_are_listed_when_a_tool_changed_them(self):
        say('C5', '改一下')
        (self.project / 'app.py').write_text('x', encoding='utf-8')
        self.log({'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'tool_use', 'name': 'Bash', 'input': {'command': 'echo x > app.py'}}]}})
        self.draft('C5')
        self.assertIn('app.py', self.material('C5').read_text(encoding='utf-8'))

    def edit_plan(self, session, path, text):
        # 父 AI 用 Edit 改 PLAN：改之前（PreToolUse）留下現在的內容，改好（PostToolUse）撞那一份
        run({'hook_event_name': 'PreToolUse', 'tool_name': 'Edit', 'session_id': session, 'cwd': str(self.project), 'tool_input': {'file_path': str(path)}})
        return self.written(session, path, text, tool='Edit')

    def test_plan_material_has_the_plan_before(self):
        # 撞 PLAN 的材料附上這一句話改之前的 PLAN；同一句話再改，附的還是第一次改之前的；下一句話從那時的內容重新算
        plan = self.project / 'PLAN.md'
        plan.write_text('登入：讓帳號進站台\n- 錯三次鎖十分鐘', encoding='utf-8')
        say('C6', '改成錯五次')
        self.edit_plan('C6', plan, '登入：讓帳號進站台\n- 錯五次鎖十分鐘')
        self.edit_plan('C6', plan, '登入：讓帳號進站台\n- 錯五次鎖二十分鐘')
        material = self.plan_material('C6', plan)
        before = DATA / TEXT['plans_dir'] / material.name
        self.assertIn(str(before), material.read_text(encoding='utf-8'))
        self.assertEqual(before.read_text(encoding='utf-8'), '登入：讓帳號進站台\n- 錯三次鎖十分鐘')
        say('C6', '再改')
        self.edit_plan('C6', plan, '登入：讓帳號進站台')
        self.assertEqual(before.read_text(encoding='utf-8'), '登入：讓帳號進站台\n- 錯五次鎖二十分鐘')

    def test_missing_role_is_only_recorded(self):
        # 父 AI 在漏掉的角色紀錄加一行：wei 不補撞、不開子 AI，只是下次列角色的候選；不算回覆撞過
        say('C7', '補撞')
        roles = DATA / TEXT['roles_file']
        self.draft('C7', '一段字')
        line = json.dumps({'角色': '有閱讀障礙的人', '要做成的事': '讀懂回覆', '適用哪類東西': '回覆', '因為哪個問題發現': '看不懂'}, ensure_ascii=False)
        self.assertEqual(self.written('C7', roles, line + '\n', tool='Edit'), {})
        self.assertEqual(calls(), [])
        # 紀錄檔的路徑寫在材料裡，父 AI 撞的時候讀得到
        self.assertIn(str(roles), self.material('C7').read_text(encoding='utf-8'))

    def test_other_writes_do_not_collide(self):
        say('C8', '問題')
        self.assertEqual(self.written('C8', self.project / 'notes.md', 'x'), {})
        self.assertEqual(calls(), [])

    def test_own_files_skip_the_permission_prompt(self):
        say('C9', '問題')
        for path in (self.draft_path('C9'), DATA / TEXT['roles_file']):
            output = run({'hook_event_name': 'PreToolUse', 'tool_name': 'Write', 'session_id': 'C9', 'cwd': str(HOME), 'tool_input': {'file_path': str(path), 'content': 'x'}})
            self.assertEqual(output['hookSpecificOutput']['permissionDecision'], 'allow', path)
        # 讀撞的材料、讀風格（沒打 /wei:style 也可以讀）也放行；讀別的檔不管
        for path in (DATA / TEXT['materials_dir'] / 'C9.md',DATA / TEXT['style_dir'] / TEXT['style_page_file']):
            output = run({'hook_event_name': 'PreToolUse', 'tool_name': 'Read', 'session_id': 'C9', 'cwd': str(HOME), 'tool_input': {'file_path': str(path)}})
            self.assertEqual(output['hookSpecificOutput']['permissionDecision'], 'allow', path)
        self.assertEqual(run({'hook_event_name': 'PreToolUse', 'tool_name': 'Read', 'session_id': 'C9', 'cwd': str(HOME), 'tool_input': {'file_path': str(HOME / 'a.md')}}), {})
        # 子 AI 不放行
        output = run({'hook_event_name': 'PreToolUse', 'tool_name': 'Write', 'session_id': 'C9', 'agent_id': 'a1', 'tool_input': {'file_path': str(self.draft_path('C9')), 'content': 'x'}})
        self.assertEqual(output, {})

    def test_sub_ai_notice_is_not_a_new_sentence(self):
        # 子 AI 背景做完時，Claude Code 把通知當成一句話送進來；那不是使用者打的字，撞過的不重新算
        say('C10', '問題')
        self.draft('C10')
        say('C10', '<task-notification>\n<task-id>a1</task-id>\n</task-notification>')
        self.assertEqual(self.stop('C10'), {})

    def test_turn_from_the_old_version_is_not_collided(self):
        (DATA / TEXT['turns_dir']).mkdir(parents=True, exist_ok=True)
        (DATA / TEXT['turns_dir'] / 'C11.json').write_text(json.dumps({'prompt': '舊的', 'time': 1.0, 'iso': TS, 'blocks': 0}), encoding='utf-8')
        self.assertEqual(self.stop('C11')['decision'], 'block')

    def test_inside_a_sub_ai_and_bad_input_are_quiet(self):
        self.assertEqual(run({'hook_event_name': 'Stop', 'session_id': 'C12', 'agent_id': 'a1'}), {})
        self.assertEqual(run('not json'), {})
        self.assertEqual(run('[1, 2]'), {})
        self.assertEqual(run(''), {})

    def test_session_end_forgets(self):
        say('C13', '問題')
        self.draft('C13')
        plan = self.project / 'PLAN.md'
        self.edit_plan('C13', plan, '功能：目的')
        before = DATA / TEXT['plans_dir'] / self.plan_material('C13', plan).name
        self.assertTrue(before.exists())
        self.draft_path('C13').write_text('沒撞到的草稿', encoding='utf-8')
        run({'hook_event_name': 'SessionEnd', 'session_id': 'C13'})
        for path in (self.plan_material('C13', plan), DATA / TEXT['plans_dir'] / 'C13.json', before):
            self.assertFalse(path.exists(), path)
        self.assertFalse(self.material('C13').exists())
        self.assertFalse(self.draft_path('C13').exists())
        self.assertFalse((DATA / TEXT['turns_dir'] / 'C13.json').exists())


class PlanFirst(unittest.TestCase):
    # 這句話還沒寫 PLAN，就不讓父 AI、子代理用 Write、Edit 改對話資料夾底下的檔
    def setUp(self):
        self.project = WORK / 'plan-project'
        shutil.rmtree(self.project, ignore_errors=True)
        self.project.mkdir(parents=True)

    def write(self, session, path, **extra):
        return run(dict({'hook_event_name': 'PreToolUse', 'tool_name': 'Write', 'session_id': session, 'cwd': str(self.project), 'tool_input': {'file_path': str(path), 'content': 'x'}}, **extra))

    def denied(self, output):
        return output.get('hookSpecificOutput', {}).get('permissionDecisionReason') == TEXT['plan_first_denied']

    def save(self, session, path, text):
        # 父 AI 用 Write 存 PLAN：寫檔，PostToolUse 撞那一份（假的 claude 回零個）
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')
        return run({'hook_event_name': 'PostToolUse', 'tool_name': 'Write', 'session_id': session, 'cwd': str(self.project), 'tool_input': {'file_path': str(path), 'content': text}})

    def test_needs_a_plan_this_sentence(self):
        say('P1', '幫我加一個功能')
        self.assertTrue(self.denied(self.write('P1', self.project / 'src' / 'app.py')))
        # PLAN.md 本身可以寫（檔名不分大小寫）
        self.assertEqual(self.write('P1', self.project / 'PLAN.md'), {})
        self.assertEqual(self.write('P1', self.project / 'plan.md'), {})
        plan = self.project / 'src' / 'PLAN.md'
        self.save('P1', plan, '功能：目的\n- 需求')
        self.assertEqual(self.write('P1', self.project / 'src' / 'app.py'), {})
        # 子代理照同一句話的紀錄判斷
        self.assertEqual(self.write('P1', self.project / 'src' / 'app.py', agent_id='a1'), {})

    def test_plan_changed_any_way_counts(self):
        # 這一句話之後改過 PLAN 就算寫了，不管是怎麼改的（例：用終端機改的）
        say('P4', '幫我加一個功能')
        (self.project / 'PLAN.md').write_text('功能：目的', encoding='utf-8')
        self.assertEqual(self.write('P4', self.project / 'app.py'), {})

    def test_sub_ai_is_blocked_too(self):
        say('P5', '幫我加一個功能')
        self.assertTrue(self.denied(self.write('P5', self.project / 'app.py', agent_id='a1')))
        # 子代理也可以寫 PLAN
        self.assertEqual(self.write('P5', self.project / 'PLAN.md', agent_id='a1'), {})

    def test_saved_plan_is_found_in_a_big_folder(self):
        # 資料夾大到走不完（walk_limit），撞過、之後又改過的 PLAN 照樣算改過
        hook = load_hook()
        plan = self.project / 'deep' / 'PLAN.md'
        plan.parent.mkdir(parents=True)
        plan.write_text('x', encoding='utf-8')
        hook['TEXT']['walk_limit'] = 0
        record = {hook['key_of'](plan): [str(plan)]}
        self.assertEqual(hook['changed_plans'](str(self.project), 0.0, record), [str(plan)])
        self.assertEqual(hook['changed_plans'](str(self.project), 0.0, {}), [])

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
        # 現有的風格直接寫在說明裡，父 AI 不用列風格資料夾（Bash 列會被門禁擋）
        self.assertIn('現有的風格：' + TEXT['style_list_empty'], given)
        (self.STYLE / '公司回信').mkdir()
        (self.STYLE / '小說').mkdir()
        (self.STYLE / '小說' / TEXT['style_conversation_mark']).write_text('', encoding='utf-8')
        given = context(run({'hook_event_name': 'SessionStart', 'source': 'startup'}, '0'))
        self.assertIn('現有的風格：公司回信、小說（對話用）；', given)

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
        # 寫之前看門禁；讀 wei 的結果檔、風格之前放行，不跳權限詢問
        self.assertEqual(hooks['PreToolUse'][0]['matcher'], writers + '|^Read$')
        self.assertEqual(hooks['PostToolUse'][0]['matcher'], writers)
        # 寫好草稿的那個 hook 只寫材料，不等子 AI
        self.assertLessEqual(hooks['PostToolUse'][0]['hooks'][0]['timeout'], 60)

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

    def test_no_sub_ai(self):
        # wei 不開子 AI（太耗額度）：沒有子 AI 的說明檔、子代理，程式只開自帶的 PostgreSQL 的程式，不開 claude
        self.assertFalse((ROOT / 'agents').exists())
        self.assertFalse((ROOT / 'prompts').exists())
        source = HOOK.read_text(encoding='utf-8')
        for word in ("'claude'", '--safe-mode', 'claude-sonnet', 'shutil.which'):
            self.assertNotIn(word, source)

    def test_style_skill(self):
        self.assertEqual(frontmatter(ROOT / 'skills' / 'style' / 'SKILL.md')['name'], 'style')
        skill = (ROOT / 'skills' / 'style' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertIn('AskUserQuestion', skill)
        self.assertIn('$ARGUMENTS', skill)
        self.assertIn(TEXT['style_conversation_mark'], skill)

    def test_no_run_skill(self):
        # /wei:run 拿掉了：只剩 /wei:style 一個技能
        self.assertEqual(sorted(path.name for path in (ROOT / 'skills').iterdir()), ['style'])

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

    def test_no_words_sonnet_blocks(self):
        # 交給父 AI 的字寫成「存稿、審稿、定稿」；寫「對話框裡先不寫答案」，Sonnet 5.5 的安全機制會當成套取推理擋下整個回覆（PLAN.md 不交出去）
        shipped = filter(lambda path: all(['tests' not in path.relative_to(ROOT).parts, path.name != 'PLAN.md']), [*ROOT.rglob('*.md'), *ROOT.rglob('*.json'), *ROOT.rglob('*.py')])
        for path in shipped:
            self.assertNotIn('先不寫答案', path.read_text(encoding='utf-8'), path)


class Database(unittest.TestCase):
    # wei 自帶的 PostgreSQL：用到時才建、才開；只開本機 socket；最後一段對話關掉時關掉。
    # 用假的 initdb、pg_ctl、psql（照平台名放在外掛複本的 runtime/postgres/ 底下），被叫到就記一筆；真的 PG 由 tools/runtime/check.py 在每個平台上驗
    FAKE_PG = '''#!/usr/bin/env python3
import json, os, pathlib, sys
name, args = pathlib.Path(sys.argv[0]).name, sys.argv[1:]
with open(os.environ['PG_LOG'], 'a', encoding='utf-8') as log:
    log.write(json.dumps([name] + args) + '\\n')
data = pathlib.Path(args[args.index('-D') + 1]) if '-D' in args else None
if name == 'initdb':
    data.mkdir(parents=True)
    (data / 'PG_VERSION').write_text('18')
    (data / 'postgresql.conf').write_text('# initdb\\n')
if name == 'pg_ctl' and args[0] == 'status':
    sys.exit(0 if (data / 'running').exists() else 3)
if name == 'pg_ctl' and args[0] == 'start':
    (data / 'running').touch()
if name == 'pg_ctl' and args[0] == 'stop':
    (data / 'running').unlink()
if name == 'psql':
    print('1')
'''

    def setUp(self):
        shutil.rmtree(HOME, ignore_errors=True)
        self.plugin = WORK / 'plugin'
        shutil.rmtree(self.plugin, ignore_errors=True)
        for folder in ('hooks', 'text', 'rules'):
            shutil.copytree(ROOT / folder, self.plugin / folder)
        spec = json.loads((ROOT.parent.parent / 'tools' / 'runtime' / 'runtime.json').read_text(encoding='utf-8'))
        for platform in spec['platforms']:
            for name in ('initdb', 'pg_ctl', 'psql'):
                fake = self.plugin / 'runtime' / 'postgres' / platform['name'] / 'bin' / name
                fake.parent.mkdir(parents=True, exist_ok=True)
                fake.write_text(self.FAKE_PG, encoding='utf-8')
                fake.chmod(0o755)
        self.log = WORK / 'pg.jsonl'
        self.log.unlink(missing_ok=True)

    def env(self):
        return {**os.environ, 'HOME': str(HOME), 'CLAUDE_PLUGIN_DATA': str(DATA), 'PG_LOG': str(self.log)}

    def hook(self, payload, *part):
        done = subprocess.run([sys.executable, '-B', str(self.plugin / 'hooks' / 'wei.py'), *part], input=json.dumps(payload).encode(), capture_output=True, env=self.env())
        return json.loads(done.stdout.decode('utf-8'))

    def use(self):
        # 像之後要用資料庫的功能一樣叫 database()、query()：交回 [開好了沒, query 的結果]
        code = ('import io, json, runpy, sys\nsys.stdin = io.TextIOWrapper(io.BytesIO(b"{}"))\n'
                'sys.argv = sys.argv[1:]\nwei = runpy.run_path(sys.argv[0])\nsys.stdout = sys.__stdout__\n'
                'print(json.dumps([wei["database"](), list(wei["query"]("SELECT 1"))]))')
        done = subprocess.run([sys.executable, '-B', '-c', code, str(self.plugin / 'hooks' / 'wei.py')], capture_output=True, env=self.env())
        return json.loads(done.stdout.decode('utf-8').strip().splitlines()[-1])

    def pg_calls(self):
        return [json.loads(line) for line in self.log.read_text(encoding='utf-8').splitlines()] if self.log.exists() else []

    def test_opening_a_conversation_does_not_open_the_database(self):
        self.hook({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': 'D1'}, '0')
        self.assertTrue((DATA / TEXT['sessions_dir'] / 'D1').exists())
        self.assertEqual([call for call in self.pg_calls() if call[:2] != ['pg_ctl', 'status']], [])

    def test_created_once_and_opened_when_used(self):
        self.assertEqual(self.use(), [True, [0, '1', '']])
        self.assertEqual(self.use(), [True, [0, '1', '']])
        names = [call[0] + ' ' + call[1] for call in self.pg_calls() if call[0] != 'psql']
        self.assertEqual(names.count('initdb -D'), 1)
        self.assertEqual(names.count('pg_ctl start'), 1)
        database = DATA / TEXT['database_dir']
        conf = (database / 'postgresql.conf').read_text(encoding='utf-8')
        # 不開網路埠，只開資料庫資料夾裡的 socket；psql 也從那裡連
        self.assertIn("listen_addresses = ''", conf)
        self.assertIn("unix_socket_directories = '%s'" % database.as_posix(), conf)
        psql = next(call for call in self.pg_calls() if call[0] == 'psql')
        self.assertEqual(psql[psql.index('-h') + 1], database.as_posix())
        # 建的時候的暫存資料夾不留下
        self.assertEqual(sorted(path.name for path in DATA.iterdir() if path.name.startswith(TEXT['database_dir'])), [TEXT['database_dir']])

    def test_last_conversation_closes_the_database(self):
        for session in ('D2', 'D3'):
            self.hook({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': session}, '0')
        self.use()
        running = DATA / TEXT['database_dir'] / 'running'
        self.hook({'hook_event_name': 'SessionEnd', 'session_id': 'D2'})
        self.assertTrue(running.exists())
        self.hook({'hook_event_name': 'SessionEnd', 'session_id': 'D3'})
        self.assertFalse(running.exists())
        self.assertIn('stop', [call[1] for call in self.pg_calls() if call[0] == 'pg_ctl'])

    def test_closing_without_a_database_is_quiet(self):
        self.hook({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': 'D4'}, '0')
        self.assertEqual(self.hook({'hook_event_name': 'SessionEnd', 'session_id': 'D4'}), {})
        self.assertNotIn('stop', [call[1] for call in self.pg_calls() if call[0] == 'pg_ctl'])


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
