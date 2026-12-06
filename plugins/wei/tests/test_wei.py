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


# 假的 claude：照系統提示分出是找角色還是角色的子 AI，記下每一次被叫的參數，交回固定的字；
# FAKE_ROLES 是第一個找角色的子 AI 要列的角色（空的就回「零個」），FAKE_FAIL 有值就結束碼 1
FAKE_BIN = WORK / 'bin'
FAKE_LOG = WORK / 'calls.jsonl'
FAKE = '''#!/usr/bin/env python3
import json, os, sys
args = sys.argv[1:]
system = args[args.index('--system-prompt') + 1]
prompt = args[-1]
kind = '找角色' in system and 'finder' or 'role'
with open(os.environ['FAKE_LOG'], 'a', encoding='utf-8') as log:
    log.write(json.dumps({'kind': kind, 'args': args, 'cwd': os.getcwd()}, ensure_ascii=False) + '\\n')
if os.environ.get('FAKE_FAIL'):
    sys.stderr.write('壞掉了')
    sys.exit(1)
roles = os.environ.get('FAKE_ROLES', '')
if kind == 'finder' and '只找漏掉的角色' in prompt:
    print('### 角色\\n作者｜確認｜第 9 行\\n使用者｜重複的｜第 1 行')
elif kind == 'finder':
    print('### 角色\\n' + (roles.replace(';', '\\n') or '零個'))
else:
    print('### 問題\\n' + prompt.splitlines()[0] + '｜看不懂｜第 2 行')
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

    def test_gives_the_thinking_and_the_roles_file(self):
        output = run({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': 'S1'})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'SessionStart')
        given = ''.join(self.given_parts())
        for title in ('劃線：', '偏離：', '文本：'):
            self.assertIn(TEXT['rule_sep'] + title, given)
        self.assertIn(str(DATA / TEXT['roles_file']), context(output))
        # 這段對話的草稿檔、/wei:run 的材料檔，寫成絕對路徑
        self.assertIn(str(DATA / TEXT['drafts_dir'] / 'S1.md'), context(output))
        self.assertIn(str(DATA / TEXT['runs_dir'] / 'S1.md'), context(output))
        self.assertTrue(DATA.is_dir())

    def test_cleans_what_old_versions_left_and_nothing_else(self):
        run({'hook_event_name': 'SessionStart', 'source': 'startup'})
        self.assertFalse((HOME / '.stress-runs').exists())
        self.assertFalse((DATA.parent / 'stress-nginx').exists())
        self.assertFalse((DATA / 'reminded.json').exists())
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
    # 父 AI 寫好草稿：程式寫材料、自己開子 AI 撞完、刪掉草稿、把結果交回；結束回覆時定稿要是最後一次撞過的草稿，還沒撞過、對不上就擋，擋到對得上為止
    def setUp(self):
        for name in ('turns_dir', 'materials_dir', 'results_dir', 'drafts_dir', 'runs_dir', 'plans_dir'):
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
        # 撞的結果寫在結果檔，交給父 AI 的只說去讀它（子 AI 的字由 hook 直接塞給父 AI，Sonnet 5.5 會擋下回覆）
        path = DATA / TEXT['results_dir'] / (session + '.md')
        self.assertEqual(context(output), TEXT['result_ready'].replace('{{result}}', str(path)))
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

    def test_final_must_be_the_last_collided_draft(self):
        say('C14', '問題')
        self.draft('C14', '第一版\n')
        self.draft('C14', '  第二版  ')
        # 定稿跟最後一次撞過的草稿比，前後的空白不算
        self.assertEqual(self.stop('C14', '\n第二版\n'), {})
        for final in ('第一版', '第二版加了一句', ''):
            output = self.stop('C14', final)
            self.assertEqual(output['reason'], TEXT['stop_mismatch'].replace('{{draft}}', str(self.draft_path('C14'))), final)

    def test_final_from_the_transcript(self):
        # 結束事件沒給最後一段字，就從對話紀錄取最後一次用工具之後打的字
        say('C15', '問題')
        self.draft('C15', '定稿')
        self.log({'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'text', 'text': '先看一下'}, {'type': 'tool_use', 'name': 'Read', 'input': {}}]}},
                 {'type': 'user', 'timestamp': TS, 'message': {'content': [{'type': 'tool_result', 'content': 'x'}]}},
                 {'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'text', 'text': '定稿'}]}})
        event = {'hook_event_name': 'Stop', 'session_id': 'C15', 'transcript_path': str(self.transcript)}
        self.assertEqual(run(event), {})
        self.log({'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'text', 'text': '別的字'}]}})
        self.assertEqual(run(event)['decision'], 'block')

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

    def plan_result(self, session, path):
        hook = load_hook()
        name = session + TEXT['plan_tag'] + hook['hashlib'].sha1(hook['key_of'](path).encode('utf-8')).hexdigest()[:12] + '.md'
        return DATA / TEXT['materials_dir'] / name, DATA / TEXT['results_dir'] / name

    def test_saved_plan_is_collided(self):
        # 存好 PLAN.md（Write、Edit 都算，檔名不分大小寫）就撞那一份；每一份 PLAN 的材料、結果各自一個檔；不算回覆撞過
        say('C18', '幫我加登入')
        plan = self.project / 'src' / 'Plan.md'
        other = self.project / 'PLAN.md'
        for path, tool in ((plan, 'Edit'), (other, 'Write')):
            output = self.written('C18', path, '登入：讓帳號進站台\n- 錯三次鎖十分鐘', tool=tool, FAKE_ROLES='使用者｜登入｜第 1 行')
            material, result = self.plan_result('C18', path)
            self.assertEqual(context(output), TEXT['result_ready'].replace('{{result}}', str(result)))
            given = result.read_text(encoding='utf-8')
            self.assertTrue(given.startswith(TEXT['plan_done'].replace('{{plan}}', str(path))))
            self.assertIn('## 角色：使用者', given)
            text = material.read_text(encoding='utf-8')
            for part in (str(path), '幫我加登入', '* 角色的子 AI：', str(DATA / TEXT['roles_file'])):
                self.assertIn(part, text)
            self.assertNotIn('{{', text)
        self.assertTrue(self.plan_result('C18', plan)[1].exists())
        self.assertEqual(self.stop('C18')['decision'], 'block')
        # wei 自己資料夾裡的 PLAN.md 不撞
        self.assertEqual(self.written('C18', DATA / 'PLAN.md', 'x'), {})

    def test_failed_sub_ai_is_told_to_the_user(self):
        say('C19', '問題')
        output = self.draft('C19', FAKE_FAIL='1')
        self.assertIn(TEXT['failed_notice'].split('{{')[0] + '1 ', output['systemMessage'])
        self.assertIn(TEXT['finder_label'] + '：', output['systemMessage'])
        self.assertIn('壞掉了', output['systemMessage'])
        # 撞成的沒有這則訊息
        self.assertNotIn('systemMessage', self.draft('C19'))

    def test_draft_is_collided_and_removed(self):
        say('C2', '幫我把登入改成錯三次鎖十分鐘')
        output = self.draft('C2', FAKE_ROLES='使用者｜看懂回覆｜第 3 行;父 AI｜照做｜第 1 行')
        given = self.got('C2', output)
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'PostToolUse')
        # 不貼回草稿：把父 AI 自己的字貼回去要它照抄，Sonnet 5.5 會當成複製模型輸出擋下
        self.assertNotIn('我改好了登入', given)
        self.assertFalse(self.draft_path('C2').exists())
        # 材料：草稿、使用者這句話、漏掉的角色紀錄、對撞規則講兩種子 AI 的那兩條
        material = self.material('C2').read_text(encoding='utf-8')
        for text in ('我改好了登入', '幫我把登入改成錯三次鎖十分鐘', '* 找角色的子 AI：', '* 角色的子 AI：', str(DATA / TEXT['roles_file'])):
            self.assertIn(text, material)
        self.assertNotIn('{{', material)
        # 找角色兩次（第一次只給材料檔路徑，第二次加上已經列出的、只找漏掉的），角色去掉重複後每個一個
        made = calls()
        finders = [call['args'][-1] for call in made if call['kind'] == 'finder']
        self.assertEqual(finders[0], str(self.material('C2')))
        self.assertIn('只找漏掉的角色', finders[1])
        self.assertIn('使用者｜看懂回覆', finders[1])
        roles = sorted(call['args'][-1].splitlines()[0] for call in made if call['kind'] == 'role')
        self.assertEqual(roles, ['角色：作者', '角色：使用者', '角色：父 AI'])
        for name in ('使用者', '父 AI', '作者'):
            self.assertIn('## 角色：' + name + '\n\n### 問題\n角色：' + name, given)
        # 每一個子 AI：沒有記憶、只能讀、用 Sonnet 5.5、不留紀錄，在 wei 的資料夾跑
        for call in made:
            args = call['args']
            self.assertEqual(args[:2], ['-p', '--safe-mode'])
            self.assertEqual(args[args.index('--model') + 1], 'claude-sonnet-5-5')
            self.assertEqual(args[args.index('--tools') + 1], 'Read,Grep,Glob,WebFetch')
            self.assertEqual(args[args.index('--allowedTools') + 1], 'Read,Grep,Glob,WebFetch')
            self.assertIn('--no-session-persistence', args)
            self.assertEqual(pathlib.Path(call['cwd']).resolve(), DATA.resolve())
        # 撞過了，定稿是撞過的草稿就放行
        self.assertEqual(self.stop('C2'), {})

    def test_zero_roles_opens_only_the_finder(self):
        say('C3', '這是什麼')
        given = self.got('C3', self.draft('C3', '是一個工具'))
        self.assertEqual([call['kind'] for call in calls()], ['finder'])
        self.assertIn('零個', given)
        self.assertNotIn('是一個工具', given)
        self.assertEqual(self.stop('C3', '是一個工具'), {})

    def test_failed_sub_ai_is_reported(self):
        # 撞不成也照樣跟草稿比，不一直擋
        say('C4', '問題')
        given = self.got('C4', self.draft('C4', FAKE_FAIL='1'))
        self.assertIn(TEXT['no_answer_head'], given)
        self.assertIn(str(FAKE_BIN / 'claude'), given)
        self.assertIn('壞掉了', given)
        self.assertEqual(self.stop('C4'), {})

    def test_changed_files_are_listed_when_a_tool_changed_them(self):
        say('C5', '改一下')
        (self.project / 'app.py').write_text('x', encoding='utf-8')
        self.log({'type': 'assistant', 'timestamp': TS, 'message': {'content': [{'type': 'tool_use', 'name': 'Bash', 'input': {'command': 'echo x > app.py'}}]}})
        self.draft('C5')
        self.assertIn('app.py', self.material('C5').read_text(encoding='utf-8'))

    def test_run_material(self):
        # /wei:run：父 AI 整理的材料加上對撞規則那兩條，照同樣的順序撞
        say('C6', '/wei:run PLAN.md')
        path = DATA / TEXT['runs_dir'] / 'C6.md'
        given = self.got('C6', self.written('C6', path, '## 要看的東西\n\nPLAN.md 第 3 行', FAKE_ROLES='讀者｜照著做｜第 1 行'))
        material = self.material('C6').read_text(encoding='utf-8')
        self.assertIn('PLAN.md 第 3 行', material)
        self.assertIn('* 角色的子 AI：', material)
        self.assertFalse(path.exists())
        self.assertTrue(given.startswith(TEXT['run_done']))
        self.assertIn('## 角色：讀者', given)
        # 撞 /wei:run 不算這一句話的回覆撞過
        self.assertEqual(self.stop('C6')['decision'], 'block')

    def test_single_missing_role(self):
        # 補撞一個漏掉的角色：不開找角色的子 AI
        say('C7', '補撞')
        path = DATA / TEXT['runs_dir'] / 'C7.md'
        given = self.got('C7', self.written('C7', path, '角色：有閱讀障礙的人｜讀懂回覆\n## 要看的東西\n\n一段字'))
        made = calls()
        self.assertEqual([call['kind'] for call in made], ['role'])
        self.assertEqual(made[0]['args'][-1].splitlines()[:2], ['角色：有閱讀障礙的人', '要做成的事：讀懂回覆'])
        self.assertNotIn('角色：有閱讀障礙的人｜', self.material('C7').read_text(encoding='utf-8'))
        self.assertIn('## 角色：有閱讀障礙的人', given)

    def test_other_writes_do_not_collide(self):
        say('C8', '問題')
        self.assertEqual(self.written('C8', self.project / 'notes.md', 'x'), {})
        self.assertEqual(calls(), [])

    def test_own_files_skip_the_permission_prompt(self):
        say('C9', '問題')
        for path in (self.draft_path('C9'), DATA / TEXT['runs_dir'] / 'C9.md', DATA / TEXT['roles_file']):
            output = run({'hook_event_name': 'PreToolUse', 'tool_name': 'Write', 'session_id': 'C9', 'cwd': str(HOME), 'tool_input': {'file_path': str(path), 'content': 'x'}})
            self.assertEqual(output['hookSpecificOutput']['permissionDecision'], 'allow', path)
        # 讀撞的結果、讀風格（沒打 /wei:style 也可以讀）也放行；讀別的檔不管
        for path in (DATA / TEXT['results_dir'] / 'C9.md', DATA / TEXT['style_dir'] / TEXT['style_page_file']):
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
        self.written('C13', plan, '功能：目的')
        self.draft_path('C13').write_text('沒撞到的草稿', encoding='utf-8')
        run({'hook_event_name': 'SessionEnd', 'session_id': 'C13'})
        for path in self.plan_result('C13', plan) + (DATA / TEXT['plans_dir'] / 'C13.json',):
            self.assertFalse(path.exists(), path)
        self.assertFalse(self.material('C13').exists())
        self.assertFalse((DATA / TEXT['results_dir'] / 'C13.md').exists())
        self.assertFalse(self.draft_path('C13').exists())
        self.assertFalse((DATA / TEXT['turns_dir'] / 'C13.json').exists())


class RunningClaude(unittest.TestCase):
    # 子 AI 用正在跑這段對話的那支 Claude Code 開：CLAUDE_PID 那個程序的執行檔，不看檔名；問不到就用 PATH 上的
    def test_finds_the_running_claude(self):
        # Linux 原生安裝的執行檔叫版本號（~/.local/share/claude/versions/2.1.336），名字不是 claude 也要認
        fake = WORK / ('2.1.336' + pathlib.Path(sys.executable).suffix)
        shutil.copy(sys.executable, fake)
        process = subprocess.Popen([str(fake), '-c', 'import time; time.sleep(30)'])
        # 收尾照倒過來的順序：先收掉、再等它結束
        self.addCleanup(process.wait)
        self.addCleanup(process.kill)
        hook = load_hook()
        self.assertEqual(pathlib.Path(hook['EXE_OF'][sys.platform](process.pid)).resolve(), fake.resolve())
        os.environ['CLAUDE_PID'] = str(process.pid)
        self.addCleanup(os.environ.pop, 'CLAUDE_PID', None)
        self.assertEqual(pathlib.Path(hook['running_claude']()).resolve(), fake.resolve())

    def test_falls_back_to_the_path(self):
        hook = load_hook()
        self.addCleanup(os.environ.pop, 'CLAUDE_PID', None)
        os.environ['PATH'] = str(FAKE_BIN) + os.pathsep + os.environ['PATH']
        # 沒有 CLAUDE_PID、不是數字、那個程序已經不在
        gone = subprocess.Popen([sys.executable, '-c', ''])
        gone.wait()
        for value in (None, 'x', str(gone.pid)):
            os.environ.pop('CLAUDE_PID', None)
            os.environ.update({'CLAUDE_PID': value} if value else {})
            self.assertEqual(pathlib.Path(hook['running_claude']()).resolve(), (FAKE_BIN / 'claude').resolve(), value)


class PlanFirst(unittest.TestCase):
    # 這句話還沒寫 PLAN、或改過的 PLAN 沒撞過，就不讓父 AI、子代理用 Write、Edit 改對話資料夾底下的檔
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

    def test_plan_changed_without_collision_blocks(self):
        # 改過的 PLAN 現在的內容沒撞過（例：用終端機改的），擋下，叫它用 Write 存一次
        say('P4', '幫我加一個功能')
        plan = self.project / 'PLAN.md'
        plan.write_text('功能：目的', encoding='utf-8')
        output = self.write('P4', self.project / 'app.py')
        self.assertEqual(output['hookSpecificOutput']['permissionDecisionReason'], TEXT['plan_unsaved'].replace('{{plans}}', '- ' + str(plan)))
        self.save('P4', plan, '功能：目的')
        self.assertEqual(self.write('P4', self.project / 'app.py'), {})
        plan.write_text('功能：目的\n- 多一條', encoding='utf-8')
        self.assertTrue(self.write('P4', self.project / 'app.py')['hookSpecificOutput']['permissionDecisionReason'].startswith(TEXT['plan_unsaved'].split('{{')[0]))

    def test_sub_ai_is_blocked_too(self):
        say('P5', '幫我加一個功能')
        self.assertTrue(self.denied(self.write('P5', self.project / 'app.py', agent_id='a1')))
        # 子代理不能存 PLAN，不管在哪個資料夾
        for path in (self.project / 'PLAN.md', WORK / 'elsewhere' / 'Plan.md'):
            output = self.write('P5', path, agent_id='a1')
            self.assertEqual(output['hookSpecificOutput']['permissionDecisionReason'], TEXT['plan_by_agent'], path)

    def test_saved_plan_is_found_in_a_big_folder(self):
        # 資料夾大到走不完（walk_limit），撞過、之後又改過的 PLAN 照樣算改過
        hook = load_hook()
        plan = self.project / 'deep' / 'PLAN.md'
        plan.parent.mkdir(parents=True)
        plan.write_text('x', encoding='utf-8')
        hook['TEXT']['walk_limit'] = 0
        record = {hook['key_of'](plan): [str(plan), 'old']}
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
        # 寫好草稿的那個 hook 要等完兩個找角色和一輪角色的子 AI
        self.assertGreater(hooks['PostToolUse'][0]['hooks'][0]['timeout'], 3 * TEXT['child_timeout'])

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

    def test_sub_ai_prompts(self):
        # 兩種子 AI 的說明檔在 prompts/，不在 agents/（放在那裡父 AI 會看到、會自己開）；只能讀，做的事照材料裡的對撞規則
        self.assertFalse((ROOT / 'agents').exists())
        for name in (TEXT['finder_prompt_file'], TEXT['role_prompt_file']):
            body = (ROOT / TEXT['prompts_dir'] / name).read_text(encoding='utf-8')
            self.assertFalse(body.startswith('---'))
            self.assertIn('只能讀', body)
            self.assertIn('對撞規則', body)
        self.assertEqual(TEXT['child_tools'], ['Read', 'Grep', 'Glob', 'WebFetch'])
        self.assertEqual(TEXT['model'], 'claude-sonnet-5-5')

    def test_style_skill(self):
        self.assertEqual(frontmatter(ROOT / 'skills' / 'style' / 'SKILL.md')['name'], 'style')
        skill = (ROOT / 'skills' / 'style' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertIn('AskUserQuestion', skill)
        self.assertIn('$ARGUMENTS', skill)
        self.assertIn(TEXT['style_conversation_mark'], skill)

    def test_run_skill_writes_the_material(self):
        # /wei:run：父 AI 整理材料寫進檔，程式開子 AI；父 AI 不自己開
        skill = (ROOT / 'skills' / 'run' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertEqual(frontmatter(ROOT / 'skills' / 'run' / 'SKILL.md')['name'], 'run')
        self.assertIn('Write', skill)
        self.assertIn(TEXT['single_role_head'], skill)
        self.assertNotIn('wei:finder', skill)
        self.assertNotIn('wei:role', skill)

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
