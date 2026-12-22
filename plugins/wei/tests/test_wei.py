# wei 的測試：hook 在每種事件給的東西、清掉 stress 留下的東西、宣告檔、不開子 AI、程式不用分支語法。不開 Claude，不花額度
import ast, atexit, json, os, pathlib, re, shutil, subprocess, sys, tempfile, time, unittest, unittest.mock

ROOT = pathlib.Path(__file__).resolve().parents[1]
HOOK = ROOT / 'hooks' / 'wei.py'
TEXT = json.loads((ROOT / 'text' / 'wei.json').read_text(encoding='utf-8'))
RUN = json.loads((ROOT / 'text' / 'running.json').read_text(encoding='utf-8'))
WORK = pathlib.Path(tempfile.mkdtemp(prefix='wei-test-'))
def wipe(folder):
    # 整個資料夾刪掉；git 的檔在 Windows 是唯讀的，先改成可寫再刪，不然會留下刪一半的版本庫
    def force(function, path, _):
        os.chmod(path, 0o700)
        function(path)
    if os.path.exists(folder):
        shutil.rmtree(folder, onerror=force)


# 測試完把這次的資料夾刪掉，不留在暫存資料夾裡
atexit.register(wipe, WORK)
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
        (DATA / 'sessions').mkdir(parents=True, exist_ok=True)
        (DATA / 'sessions' / 'S0').write_text('', encoding='utf-8')
        (DATA / 'postgres').mkdir(parents=True, exist_ok=True)
        (DATA / 'postgres' / 'PG_VERSION').write_text('18', encoding='utf-8')

    def test_gives_the_thinking_and_the_roles_file(self):
        output = run({'hook_event_name': 'SessionStart', 'source': 'startup', 'session_id': 'S1'})
        self.assertEqual(output['hookSpecificOutput']['hookEventName'], 'SessionStart')
        given = ''.join(self.given_parts())
        for title in ('找根本：', '唯一來源：', '文本：'):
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
        self.assertFalse((DATA / 'sessions').exists())
        self.assertFalse((DATA / 'postgres').exists())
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
        for title in ('找根本', '唯一來源', 'PLAN', '文本', '專案結構', '資料庫設計', '程式寫法'):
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


def ask(sentence, handling):
    # 請 Claude 原樣告訴使用者一句話的那一段
    return RUN['tell_ask'].replace('{{sentence}}', sentence).replace('{{do}}', handling)


def load_hook():
    # 不經過 stdin，直接拿 wei.py 裡的函式來測（拿掉最後一行：照跑法去讀輸入、印結果，或留版的那一句）
    source = HOOK.read_text(encoding='utf-8').rstrip().rsplit('\n', 1)[0]
    space = {'__file__': str(HOOK), '__name__': 'wei'}
    argv, sys.argv = sys.argv, [str(HOOK)]
    # 資料也寫到測試自己的資料夾，不碰這台真的那一份
    with unittest.mock.patch.dict(os.environ, {'CLAUDE_PLUGIN_DATA': str(DATA)}):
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
        # 交給父 AI 的是提醒：材料檔在哪、自己撞；交回材料的內容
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
        sentences = material.split('## 使用者在這段對話打的每一句')[1].split('## 這句話之後用 Write、Edit 改過的檔')[0]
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

    def test_material_lists_what_was_written_since_the_sentence(self):
        # 改過的檔從對話紀錄拿，不掃資料夾（別的對話在同一個資料夾改的不會混進來）；草稿不算；同一個檔只列一次；
        # 使用者的話裡有特別的換行字元（U+2028）、紀錄最後一行還沒寫完，都不影響
        say('C40', '幫我改首頁')
        (self.project / '別的對話改的.md').write_text('x', encoding='utf-8')
        def wrote(name, path, stamp):
            return {'type': 'assistant', 'timestamp': stamp, 'message': {'content': [{'type': 'tool_use', 'name': name, 'input': {'file_path': str(path)}}]}}
        self.log({'type': 'user', 'message': {'content': '前一段\u2028後一段'}},
                 wrote('Write', self.project / '之前改的.md', '2000-01-01T00:00:00'),
                 wrote('Write', self.project / '首頁.md', '2999-01-01T00:00:00'), wrote('Edit', self.project / '首頁.md', '2999-01-01T00:00:01'),
                 wrote('Read', self.project / '只讀的.md', '2999-01-01T00:00:02'), wrote('Write', DATA / TEXT['drafts_dir'] / 'C40.md', '2999-01-01T00:00:03'))
        with open(self.transcript, 'a', encoding='utf-8') as record:
            record.write('{"type": "user", "message": {"content": "寫到一半')
        self.draft('C40')
        material = self.material('C40').read_text(encoding='utf-8')
        listed = material.split('## 這句話之後用 Write、Edit 改過的檔')[1].split('## 規則')[0].strip()
        self.assertEqual(listed, '- ' + str(self.project / '首頁.md'))
        self.assertIn('前一段\u2028後一段', material)

    def test_a_draft_that_was_not_handled_is_finished_at_the_end(self):
        # 草稿存了，存好時的 hook 卻被停掉（草稿檔還在）：結束回覆時補做、交材料，不叫它重存；再結束就放行
        say('C41', '幫我改首頁')
        draft = DATA / TEXT['drafts_dir'] / 'C41.md'
        draft.parent.mkdir(parents=True, exist_ok=True)
        draft.write_text('改好了，首頁剩四個視窗。', encoding='utf-8')
        late = self.stop('C41', '改好了，首頁剩四個視窗。')
        self.assertEqual(late['decision'], 'block')
        self.assertTrue(late['reason'].startswith(TEXT['stop_late']))
        self.assertIn(str(self.material('C41')), late['reason'])
        self.assertIn('改好了，首頁剩四個視窗。', self.material('C41').read_text(encoding='utf-8'))
        self.assertFalse(draft.exists())
        self.assertEqual(self.stop('C41', '改好了，首頁剩四個視窗。'), {})
        # 前一句話留下的草稿不算這一句的：照樣叫它先存
        draft.write_text('上一句的', encoding='utf-8')
        os.utime(draft, (0, 0))
        say('C41', '再改一次')
        self.assertIn(str(draft), self.stop('C41', '好了')['reason'])

    def test_only_the_new_part_of_the_record_is_read(self):
        # 對話紀錄讀過的不再讀：第二次只讀新增的，拿到的跟從頭讀一樣；紀錄換了一份（變短）就從頭讀
        hook = load_hook()
        event = {'session_id': 'C42', 'transcript_path': str(self.transcript)}
        typed = lambda text: {'type': 'user', 'timestamp': '2026-01-01T00:00:00', 'message': {'content': text}}
        self.log(*[typed('第 %d 句' % number) for number in range(3)])
        self.assertEqual(hook['heard'](event, '')[0], ['第 0 句', '第 1 句', '第 2 句'])
        starts, lines = [], hook['transcript_lines']
        def watched(path, start):
            starts.append(start)
            return lines(path, start)
        hook['transcript_lines'] = watched
        size = self.transcript.stat().st_size
        with open(self.transcript, 'a', encoding='utf-8', newline='\n') as record:
            record.write(json.dumps(typed('第 3 句'), ensure_ascii=False) + '\n')
        self.assertEqual(hook['heard'](event, '')[0], ['第 0 句', '第 1 句', '第 2 句', '第 3 句'])
        self.assertEqual(starts, [size])
        self.log(typed('換了一份'))
        self.assertEqual(hook['heard'](event, '')[0], ['換了一份'])

    def test_a_check_that_was_stopped_is_told(self):
        # hook 做到一半被停掉（例：超過時間上限）：下一則訊息交給 Claude 是哪一種檢查，由它在回覆裡告訴使用者；一次只講一次，做完的、還在做的不講
        folder = DATA / TEXT['undone_dir']
        folder.mkdir(parents=True, exist_ok=True)
        ended = subprocess.Popen([sys.executable, '-c', ''])
        ended.wait()
        def mark(number, label, pid):
            (folder / 'C43.{}-1'.format(number)).write_text('{}\n{}\n'.format(label, pid), encoding='utf-8')
        def told(name):
            return run({'hook_event_name': name, 'session_id': 'C43', 'cwd': str(self.project), 'prompt': 'x'}, 'private')
        guard = TEXT['undone_names']['PreToolUse']
        mark(1, guard, ended.pid)
        mark(2, TEXT['undone_done'], '')
        os.utime(folder / 'C43.2-1', (0, 0))
        mark(3, TEXT['undone_names']['Stop'], os.getpid())
        said = told('UserPromptSubmit')
        sentence = TEXT['undone'].replace('{{names}}', guard)
        self.assertEqual(context(said), ask(sentence, TEXT['undone_do']))
        self.assertEqual(list(said), ['hookSpecificOutput'])
        self.assertEqual(told('UserPromptSubmit'), {})
        self.assertEqual([path.name for path in folder.glob('C43.*')], ['C43.3-1'])
        # 回覆要結束時沒講到：擋下，交回要講的事；講了就放行，之後的回覆不再管
        def reply(text, **extra):
            return run({'hook_event_name': 'Stop', 'session_id': 'C43', 'cwd': str(self.project), 'last_assistant_message': text, **extra})
        left = {'decision': 'block', 'reason': RUN['tell_left'] + context(said)}
        self.assertEqual(reply('加好了。'), left)
        self.assertEqual(reply('加好了。這次沒有檢查沒做完。', stop_hook_active=True), left)
        # 換了排版也算；同一輪又被擋下、重打時拿掉了，照樣擋
        self.assertEqual(reply('加好了。\n\n**' + sentence.replace('PLAN', '`PLAN`') + '** 已經補查，你不用做什麼。', stop_hook_active=True), {})
        self.assertEqual(reply('加好了。', stop_hook_active=True), left)
        self.assertEqual(reply('加好了。' + sentence, stop_hook_active=True), {})
        self.assertEqual(reply('再加一行。'), {})
        self.assertEqual(list((DATA / RUN['tell_dir']).glob('C43.*')), [])
        # 每一種會擋、會交東西的事件都有名字；正常跑完的不留紀錄
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        self.assertEqual(set(TEXT['undone_names']), set(hooks) - {'SessionEnd'})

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

    def test_material_has_the_plans_of_this_conversation(self):
        # 撞回覆的材料附上這段對話寫過的每一份 PLAN（前面的句子寫的也算），父 AI 拿這一句話之後做的事去對 PLAN 寫的目的；還沒寫過 PLAN 就照實寫沒有
        say('C30', '幫我加登入')
        self.assertIn(TEXT['no_plans'], self.got('C30', self.draft('C30')))
        plan = self.project / 'PLAN.md'
        self.written('C30', plan, '登入：讓帳號進站台\n- 錯三次鎖十分鐘')
        say('C30', '繼續')
        material = self.got('C30', self.draft('C30'))
        self.assertIn('- ' + str(plan), material)
        self.assertNotIn(TEXT['no_plans'], material)
        self.assertNotIn('{{', material)
        # 別段對話寫的 PLAN 不算
        say('C31', '繼續')
        self.assertIn(TEXT['no_plans'], self.got('C31', self.draft('C31')))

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
    # 這段對話還沒讀過、寫過那個專案的 PLAN，就不讓父 AI、子代理用 Write、Edit 改它的檔。
    # 分成 public、private 兩格的專案（git repo 只建在 public）：PLAN 在 private，機密那邊的東西寫不進 public；還沒分的專案，PLAN 就在專案裡
    def setUp(self):
        self.project = WORK / 'plan-project'
        wipe(self.project)
        self.public = self.project / TEXT['public_dir']
        self.private = self.project / TEXT['private_dir']
        (self.public / '.git').mkdir(parents=True)
        self.private.mkdir()

    def use(self, event, tool, session, path, cwd=None, agent_id=None):
        agent = {True: {}, False: {'agent_id': agent_id}}[agent_id is None]
        return run({'hook_event_name': event, 'tool_name': tool, 'session_id': session, 'cwd': str(cwd or self.project), 'tool_input': {'file_path': str(path), 'content': 'x'}, **agent})

    def write(self, session, path, **extra):
        return self.use('PreToolUse', 'Write', session, path, **extra)

    def read(self, session, path, **extra):
        return self.use('PreToolUse', 'Read', session, path, **extra)

    def reason(self, output):
        reason = output.get('hookSpecificOutput', {}).get('permissionDecisionReason', '')
        self.assertNotIn('{{', reason)
        return reason

    def put(self, path, text='功能：目的'):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')
        os.utime(path, (1, 1))
        return path

    def test_blocked_until_the_plan_is_read(self):
        plan = self.put(self.private / 'products' / 'Shop' / 'PLAN.md')
        drawing = self.private / 'products' / 'Shop' / 'blueprint' / 'home.png'
        say('P1', '幫我加一個功能')
        # 擋下時寫出是哪個專案、PLAN 在哪；讀不存在的不算
        self.assertIn('「plan-project」', self.reason(self.write('P1', self.public / 'src' / 'app.py')))
        self.assertIn(str(plan), self.reason(self.write('P1', self.public / 'src' / 'app.py')))
        self.read('P1', self.private / 'missing' / 'PLAN.md')
        self.assertTrue(self.reason(self.write('P1', self.public / 'src' / 'app.py')))
        self.read('P1', plan)
        self.assertEqual(self.write('P1', self.public / 'src' / 'app.py'), {})
        self.assertEqual(self.write('P1', self.public / 'src' / 'app.py', agent_id='a1'), {})
        # private 裡 PLAN 以外的東西（例：設計圖）也是照 PLAN 做的
        self.assertEqual(self.write('P1', drawing), {})
        # 手上有 PLAN 了：使用者再打一句話，不用為了改檔再改一次 PLAN；別段對話讀的不算
        say('P1', '好，繼續')
        self.assertEqual(self.write('P1', self.public / 'src' / 'app.py'), {})
        say('P2', '接著做')
        self.assertTrue(self.reason(self.write('P2', self.public / 'src' / 'app.py')))
        self.assertTrue(self.reason(self.write('P2', drawing)))

    def test_a_new_project_writes_its_plan_in_private(self):
        say('N1', '做一個新的站台')
        self.assertIn(str(self.private), self.reason(self.write('N1', self.public / 'app.py')))
        # public 裡不能新建 PLAN.md，告訴它排在 private 的同一個位置
        inside = self.reason(self.write('N1', self.public / 'products' / 'Shop' / 'PLAN.md'))
        plan = self.private / 'products' / 'Shop' / 'PLAN.md'
        self.assertIn(str(plan), inside)
        self.assertEqual(self.write('N1', plan), {})
        self.put(plan)
        self.assertIn(str(plan), context(self.use('PostToolUse', 'Write', 'N1', plan)))
        self.assertEqual(self.write('N1', self.public / 'app.py'), {})

    def test_what_belongs_in_private_stays_out_of_public(self):
        plan = self.put(self.private / 'PLAN.md')
        say('S1', '做實驗')
        self.read('S1', plan)
        for cell in TEXT['private_cells']:
            self.assertIn(str(self.private / cell / 'a' / 'note.md'), self.reason(self.write('S1', self.public / cell / 'a' / 'note.md')))
            self.assertEqual(self.write('S1', self.private / cell / 'a' / 'note.md'), {})
            # 只看 public 的第一層：程式自己的資料夾剛好同名不算
            self.assertEqual(self.write('S1', self.public / 'src' / 'Site' / cell / 'a.json'), {})
        # public 裡本來就有的 PLAN.md（例：接手別人的專案，對方的 repo 整個放進 public）照樣能改
        theirs = self.put(self.public / 'docs' / 'PLAN.md')
        self.assertEqual(self.write('S1', theirs), {})

    def test_a_product_cell_only_takes_what_the_rule_lists(self):
        # public 的 products/<產品>/ 只放宣告、說明、去處的資料夾；別的（例：設計圖、機器清單）擋下，告訴它 private 的同一格
        plan = self.put(self.private / 'products' / 'Shop' / 'PLAN.md')
        (self.public / 'deploy' / 'Server').mkdir(parents=True)
        shop = self.public / 'products' / 'Shop'
        say('C1', '做安裝檔')
        self.read('C1', plan)
        for path in (shop / 'product.json', shop / 'README.md', shop / 'Server' / 'Dockerfile', self.public / 'products' / 'README.md'):
            self.assertEqual(self.write('C1', path), {}, path)
        for rest in (('blueprint', 'home.png'), ('machines.json',), ('Desktop', 'Package.wxs')):
            self.assertIn(str(self.private.joinpath('products', 'Shop', *rest)), self.reason(self.write('C1', shop.joinpath(*rest))), rest)
        # 宣告裡列了這個去處就放得進去；已經在那裡的檔（例：接手別人的專案）照樣能改
        self.put(shop / 'product.json', '{"deploy": {"Desktop": "src/Shop.App"}}')
        self.assertEqual(self.write('C1', shop / 'Desktop' / 'Package.wxs'), {})
        self.assertEqual(self.write('C1', self.put(shop / 'notes' / 'old.md')), {})

    def test_works_when_the_conversation_is_opened_in_public(self):
        plan = self.put(self.private / 'PLAN.md')
        say('K1', '改一下')
        self.assertIn(str(plan), self.reason(self.write('K1', self.public / 'a.py', cwd=self.public)))
        self.assertIn(str(self.private / 'PLAN.md'), self.reason(self.write('K1', self.public / 'PLAN.md', cwd=self.public)))
        self.read('K1', plan, cwd=self.public)
        self.assertEqual(self.write('K1', self.public / 'a.py', cwd=self.public), {})

    def test_a_project_that_is_not_split_keeps_its_plan_inside(self):
        # 還沒分兩格的專案：程式只講它的 PLAN 實際在哪；裡面叫 public 的資料夾（例：網站的靜態檔）不算分了兩格
        old = WORK / 'plan-old'
        wipe(old)
        (old / '.git').mkdir(parents=True)
        plan = self.put(old / 'products' / 'Shop' / 'PLAN.md')
        static = old / 'src' / 'Site' / 'public' / 'robots.txt'
        say('M1', '接著做')
        reason = self.reason(self.write('M1', static, cwd=old))
        self.assertIn('「plan-old」', reason)
        self.assertIn(str(plan), reason)
        self.assertNotIn(TEXT['private_dir'], reason.replace(str(old), ''))
        self.read('M1', plan, cwd=old)
        self.assertEqual(self.write('M1', static, cwd=old), {})
        # 已經有的 PLAN 照樣能改，新的一份也寫在專案裡
        self.assertEqual(self.write('M1', plan, cwd=old), {})
        self.assertEqual(self.write('M1', old / 'deploy' / 'Server' / 'PLAN.md', cwd=old), {})
        self.assertEqual(self.write('M1', old / 'research' / 'a.md', cwd=old), {})

    def test_the_plan_of_another_project_does_not_count(self):
        # 對話開在放很多專案的資料夾：看要改的檔在哪個專案
        both = WORK / 'plan-many'
        wipe(both)
        for name in ('one', 'two'):
            (both / name / TEXT['public_dir'] / '.git').mkdir(parents=True)
            self.put(both / name / TEXT['private_dir'] / 'PLAN.md')
        say('O1', '改一下')
        self.read('O1', both / 'one' / TEXT['private_dir'] / 'PLAN.md', cwd=both)
        self.assertEqual(self.write('O1', both / 'one' / TEXT['public_dir'] / 'a.py', cwd=both), {})
        self.assertIn(str(both / 'two' / TEXT['private_dir'] / 'PLAN.md'), self.reason(self.write('O1', both / 'two' / TEXT['public_dir'] / 'a.py', cwd=both)))

    def test_plan_changed_any_way_counts(self):
        # 這一句話之後改過 PLAN 就算寫了，不管是怎麼改的（例：用終端機改的）
        say('P4', '幫我加一個功能')
        (self.private / 'PLAN.md').write_text('功能：目的', encoding='utf-8')
        self.assertEqual(self.write('P4', self.public / 'app.py'), {})

    def test_sub_ai_is_blocked_too(self):
        say('P5', '幫我加一個功能')
        self.assertTrue(self.reason(self.write('P5', self.public / 'app.py', agent_id='a1')))
        self.assertEqual(self.write('P5', self.private / 'PLAN.md', agent_id='a1'), {})

    def test_a_saved_plan_in_another_place_counts(self):
        # 放在別的位置的 PLAN（不是專案規定的那幾處）：撞過、之後又改過的照樣算改過
        hook = load_hook()
        plan = self.project / 'deep' / 'PLAN.md'
        plan.parent.mkdir(parents=True)
        plan.write_text('x', encoding='utf-8')
        record = {hook['key_of'](plan): [str(plan)]}
        self.assertEqual(hook['plans_in'](self.project, self.project / 'app.py'), [])
        self.assertEqual(hook['changed_plans'](str(self.project), 0.0, record, []), [str(plan)])
        self.assertEqual(hook['changed_plans'](str(self.project), 0.0, {}, []), [])

    def test_a_file_changed_in_the_same_tick_as_the_sentence_counts(self):
        # 檔案時間是一格一格跳的（Linux 一格 4 毫秒）：記下那句話之後馬上改的檔，修改時間會跟那句話一樣，也要算這一句話之後改的
        hook = load_hook()
        plan = self.project / 'deep' / 'PLAN.md'
        plan.parent.mkdir(parents=True)
        plan.write_text('x', encoding='utf-8')
        same = os.path.getmtime(plan)
        self.assertEqual(hook['changed_plans'](str(self.project), same, {}, [str(plan)]), [str(plan)])
        self.assertEqual(hook['changed_plans'](str(self.project), same, {hook['key_of'](plan): [str(plan)]}, []), [str(plan)])

    def test_plans_are_looked_for_only_where_they_belong(self):
        # 只看專案規定放 PLAN 的位置：最上層、products/deploy/src/plugins 底下的每一格、要改的檔往上的每一層；不掃整個資料夾，專案再大也一樣快
        hook = load_hook()
        old = WORK / 'plan-places'
        wipe(old)
        wanted = [old / 'PLAN.md', old / 'products' / 'Shop' / 'PLAN.md', old / 'deploy' / 'Server' / 'PLAN.md', old / 'src' / 'Site' / 'PLAN.md', old / 'docs' / 'guide' / 'PLAN.md']
        [self.put(path) for path in wanted + [old / 'research' / 'a' / 'PLAN.md', old / 'node_modules' / 'x' / 'PLAN.md']]
        def walked(*_):
            raise AssertionError('掃了資料夾')
        real, os.walk = os.walk, walked
        self.addCleanup(setattr, os, 'walk', real)
        self.assertEqual(sorted(hook['plans_in'](old, old / 'docs' / 'guide' / 'more' / 'a.md')), sorted(map(str, wanted)))

    def test_outside_the_project_and_without_a_sentence_are_free(self):
        say('P2', '問題')
        self.assertEqual(self.write('P2', WORK / 'scratch' / 'a.txt'), {})
        self.assertEqual(self.write('P3', self.public / 'app.py'), {})


class PrivateHistory(unittest.TestCase):
    # private 不會推上去，由 wei 替它留版本紀錄：每一則訊息送進對話時和關對話時留一版，裡面刪掉、改掉的救得回來。
    # 留版在背景做（hook 馬上回來），測試等它留完再看
    UNKEPT = DATA / TEXT['unkept_dir']

    def setUp(self):
        wipe(self.UNKEPT)
        self.project = WORK / 'history-project'
        wipe(self.project)
        self.public = self.project / TEXT['public_dir']
        self.private = self.project / TEXT['private_dir']
        (self.public / '.git').mkdir(parents=True)
        self.drawing = self.private / 'products' / 'Shop' / 'blueprint' / 'install.md'
        self.drawing.parent.mkdir(parents=True)
        self.drawing.write_text('自己畫的四個視窗', encoding='utf-8')
        (self.private / 'run' / 'Postgres').mkdir(parents=True)
        (self.private / 'run' / 'Postgres' / 'base').write_text('資料庫的檔', encoding='utf-8')

    def send(self, event, cwd, prompt='改用正規精靈', planted=(), **env):
        # 送出一句話時管 private 的是另外一個 hook（參數 private）；這台電腦沒設定 git 的名字也要留得下
        mode = {'UserPromptSubmit': ['private']}.get(event, [])
        answer = run({'hook_event_name': event, 'session_id': 'H1', 'cwd': str(cwd), 'prompt': prompt}, *mode, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM='1', **env)
        self.settle(planted)
        return answer

    def settle(self, planted=()):
        # 等背景那一支留完：這一次的紀錄不見了（留成），或寫上沒留成；測試自己放的紀錄（planted）不等
        def finished(mark):
            # 檔不在了，或寫著留成了、沒留成；讀到空的是正在寫，還沒留完
            try:
                return mark.read_text(encoding='utf-8').splitlines()[:1] in ([TEXT['unkept_kept']], [TEXT['unkept_failed']])
            except OSError:
                return not os.path.exists(mark)
        def pending():
            return [mark for mark in self.UNKEPT.glob('*') if mark not in planted and not finished(mark)]
        limit = time.time() + 30
        while pending() and time.time() < limit:
            time.sleep(0.05)
        self.assertEqual(pending(), [])

    def plant(self, label, lines, age=0):
        # 放一份某一次請背景留版的紀錄：內容是 lines，寫好的時間是 age 秒前
        hook = load_hook()
        mark = self.UNKEPT / '{}-{}-1'.format(hook['short_hash'](hook['key_of'](self.private)), label)
        mark.parent.mkdir(parents=True, exist_ok=True)
        mark.write_text(''.join(line + '\n' for line in lines), encoding='utf-8')
        os.utime(mark, (time.time() - age,) * 2)
        return mark

    def git(self, *words):
        return subprocess.run(['git', '-C', str(self.private), *words], capture_output=True, text=True, encoding='utf-8').stdout.strip()

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_what_was_deleted_can_be_brought_back(self):
        self.send('UserPromptSubmit', self.project)
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '1')
        # 內容沒變不多留一版；對話開在 public 裡也一樣留
        self.send('UserPromptSubmit', self.public)
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '1')
        self.drawing.unlink()
        self.send('SessionEnd', self.public)
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '2')
        self.assertEqual(self.git('show', 'HEAD~1:products/Shop/blueprint/install.md'), '自己畫的四個視窗')
        # private 才有的格不留；沒有遠端
        self.assertEqual(self.git('ls-tree', '-r', '--name-only', 'HEAD~1'), 'products/Shop/blueprint/install.md')
        self.assertEqual(self.git('remote'), '')

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_a_conversation_with_no_typed_words_still_gets_rules_and_history(self):
        # 一整段對話都沒有使用者打的字，只有別的對話傳來的訊息（例：由另一段對話派工）：規則照樣交得到，private 照樣留版
        relayed = '<cross-session-message from="local_1" from-name="派工">\n把首頁改成四個視窗\n</cross-session-message>'
        def relay(part=0):
            return run({'hook_event_name': 'UserPromptSubmit', 'session_id': 'H2', 'cwd': str(self.public), 'prompt': relayed}, str(part), GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM='1')
        given = [context(relay(part)) for part in range(PARTS)]
        self.assertTrue(given[0].startswith('wei：'))
        self.assertTrue(given[1].startswith(TEXT['part_head']))
        self.assertEqual(self.send('UserPromptSubmit', self.public, relayed), {})
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '1')
        self.drawing.write_text('改成五個視窗', encoding='utf-8')
        self.assertEqual([relay(part) for part in range(PARTS)], [{}] * PARTS)
        self.assertEqual(self.send('UserPromptSubmit', self.public, relayed), {})
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '2')
        self.assertEqual(self.git('show', 'HEAD~1:products/Shop/blueprint/install.md'), '自己畫的四個視窗')
        # 沒有使用者打的字：不算他送出新的一句話
        self.assertFalse((DATA / 'turns' / 'H2.json').exists())

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_a_history_stopped_halfway_does_not_block_the_next_one(self):
        # 留到一半被停掉（例：電腦關機）會留下 git 的鎖檔：下一則訊息照樣留得成
        self.send('UserPromptSubmit', self.project)
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '1')
        store = self.private / '.git'
        (store / 'index.lock').write_bytes(b'')
        (store / TEXT['private_index'].format(4321)).write_bytes(b'')
        (store / (TEXT['private_index'].format(4321) + '.lock')).write_bytes(b'')
        stale = store / (TEXT['private_index'].format(1234) + '.lock')
        stale.write_bytes(b'')
        os.utime(stale, (0, 0))
        self.drawing.write_text('改成五個視窗', encoding='utf-8')
        self.send('UserPromptSubmit', self.project)
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '2')
        self.assertEqual(self.git('show', 'HEAD:products/Shop/blueprint/install.md'), '改成五個視窗')
        # 自己那一份用完就收走；被停掉沒收走的，放了很久的清掉，剛留下的不動（可能還有人在用）
        left = sorted(path.name for path in store.glob(TEXT['private_index'].format('*') + '*'))
        self.assertEqual(left, [TEXT['private_index'].format(4321), TEXT['private_index'].format(4321) + '.lock'])
        # 留完之後 private 自己的暫存區跟留下的那一版一樣，使用者自己下 git 指令看到的是乾淨的
        (store / 'index.lock').unlink()
        self.assertEqual(self.git('status', '--porcelain'), '')

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_a_history_that_could_not_be_kept_is_told_on_the_next_message(self):
        # 留不成（這裡是沒裝 git）：下一則訊息交給 Claude 是哪個資料夾，由它在回覆裡告訴使用者；一直留不成也只在這段對話講一次
        self.assertEqual(self.send('UserPromptSubmit', self.project, PATH=str(FAKE_BIN)), {})
        told = self.send('UserPromptSubmit', self.project, PATH=str(FAKE_BIN))
        self.assertEqual(context(told), ask(TEXT['unkept'].replace('{{folders}}', str(self.private)), TEXT['unkept_do']))
        self.assertEqual(list(told), ['hookSpecificOutput'])
        self.assertFalse((self.private / '.git').exists())
        self.assertEqual(self.send('UserPromptSubmit', self.project, PATH=str(FAKE_BIN)), {})
        # git 回來了：留成一版，沒有要講的
        self.assertEqual(self.send('UserPromptSubmit', self.project), {})
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '1')
        self.assertEqual(list(self.UNKEPT.glob('*')), [])
        # 留成之後又留不成：是另一次，再講
        self.drawing.write_text('改成五個視窗', encoding='utf-8')
        self.assertEqual(self.send('UserPromptSubmit', self.project, PATH=str(FAKE_BIN)), {})
        self.assertIn(str(self.private), context(self.send('UserPromptSubmit', self.project)))

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_a_history_whose_keeper_vanished_is_told(self):
        # 背景那一支中途不見了（例：被停掉）、一直沒開起來、紀錄寫不完整（例：磁碟滿了）：都是沒留成，下一則訊息講一次
        ended = subprocess.Popen([sys.executable, '-c', ''])
        ended.wait()
        gone = {'中途不見了': ([TEXT['unkept_pending'], str(self.private), str(ended.pid)], 0),
                '一直沒開起來': ([TEXT['unkept_pending'], str(self.private)], 3600),
                '紀錄寫不完整': ([], 3600)}
        for label, (lines, age) in gone.items():
            mark = self.plant(label, lines, age)
            self.assertIn(str(self.private), context(self.send('UserPromptSubmit', self.project)), label)
            self.assertFalse(mark.exists(), label)
            self.assertEqual(self.send('UserPromptSubmit', self.project), {}, label)
        # 還在留的（那一支還在跑、或剛請它留還在開）不算沒留成，紀錄留著
        working = [self.plant('還在跑', [TEXT['unkept_pending'], str(self.private), str(os.getpid())], 3600),
                   self.plant('還在開', [TEXT['unkept_pending'], str(self.private)]),
                   self.plant('正在寫', [])]
        self.assertEqual(self.send('UserPromptSubmit', self.project, planted=working), {})
        self.assertTrue(all(mark.exists() for mark in working))

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_a_record_being_read_is_not_taken_for_a_failure(self):
        # 背景留成的那一刻紀錄剛好有人在讀（Windows 上這時刪不掉）：不會被當成沒留成
        mark = self.plant('有人在讀', [TEXT['unkept_pending'], str(self.private)])
        with open(mark, encoding='utf-8'):
            subprocess.run([sys.executable, '-B', str(HOOK), 'keep', str(self.private), str(mark)], check=True,
                           env={**os.environ, 'CLAUDE_PLUGIN_DATA': str(DATA), 'GIT_CONFIG_GLOBAL': os.devnull, 'GIT_CONFIG_NOSYSTEM': '1'})
        self.assertEqual(self.git('rev-list', '--count', 'HEAD'), '1')
        self.assertEqual(self.send('UserPromptSubmit', self.project), {})
        self.assertFalse(mark.exists())

    @unittest.skipUnless(os.name == 'nt' and shutil.which('git'), '只有 Windows 的 git 會停下來問')
    def test_git_never_waits_for_an_answer_nobody_can_give(self):
        # 版本紀錄的檔被別的程式佔著時，Windows 的 git 會問要不要再試一次；背景那一支沒有人能回答，不能停在那裡等，要算沒留成、講出來
        self.send('UserPromptSubmit', self.project)
        branch = self.private / '.git' / self.git('symbolic-ref', 'HEAD')
        self.drawing.write_text('改成五個視窗', encoding='utf-8')
        with open(branch, encoding='utf-8'):
            self.send('UserPromptSubmit', self.project)
        # 檔放開之後，下一則訊息就留成；之前那一次沒留成照樣講
        self.assertIn(str(self.private), context(self.send('UserPromptSubmit', self.project)))
        self.assertEqual(self.git('show', 'HEAD:products/Shop/blueprint/install.md'), '改成五個視窗')

    @unittest.skipUnless(shutil.which('git'), '這台沒有 git')
    def test_two_messages_at_once_both_end_kept(self):
        # 兩則訊息同時送進同一個專案：兩邊背景各留各的，最後都留成，不會有一邊被當成沒留成
        self.send('UserPromptSubmit', self.project)
        for turn in range(3):
            self.drawing.write_text('第 {} 次改'.format(turn), encoding='utf-8')
            payload = json.dumps({'hook_event_name': 'UserPromptSubmit', 'session_id': 'H1', 'cwd': str(self.project), 'prompt': 'x'}).encode('utf-8')
            env = {**os.environ, 'CLAUDE_PLUGIN_DATA': str(DATA), 'GIT_CONFIG_GLOBAL': os.devnull, 'GIT_CONFIG_NOSYSTEM': '1'}
            both = [subprocess.Popen([sys.executable, '-B', str(HOOK), 'private'], stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env) for _ in range(2)]
            self.assertEqual([json.loads(one.communicate(payload)[0].decode('utf-8')) for one in both], [{}, {}])
            self.settle()
            self.assertEqual(self.send('Stop', self.project), {})
            self.assertEqual(self.git('show', 'HEAD:products/Shop/blueprint/install.md'), '第 {} 次改'.format(turn))

    def test_the_message_does_not_wait_for_the_history(self):
        # 送出一句話的 hook 裡，管 private 的那一個自己一個、時間上限跟別的一樣短：它只請背景留版，不等留完
        hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']
        modes = [hook['args'][-1] for hook in hooks['UserPromptSubmit'][0]['hooks']]
        self.assertEqual(modes, [str(part) for part in range(PARTS)] + ['private'])
        self.assertEqual({hook['timeout'] for hook in hooks['UserPromptSubmit'][0]['hooks'] + hooks['SessionEnd'][0]['hooks']}, {5})

    def test_nothing_is_made_elsewhere(self):
        # 還沒分兩格的專案、放很多專案的資料夾：不建任何 repo；沒裝 git 也不出錯
        old = WORK / 'history-old'
        wipe(old)
        (old / 'products').mkdir(parents=True)
        self.send('SessionStart', old)
        self.assertEqual(self.send('UserPromptSubmit', old), {})
        self.assertEqual(self.send('UserPromptSubmit', WORK), {})
        self.assertFalse((old / '.git').exists())
        self.assertFalse((WORK / '.git').exists())
        self.assertEqual(self.send('UserPromptSubmit', self.project, PATH=str(FAKE_BIN)), {})
        self.assertFalse((self.private / '.git').exists())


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
                    # 用外掛自帶的 Python：exec 形式，Windows 找到 runtime/python.exe，Linux 跑 runtime/python 那支 sh 腳本
                    self.assertEqual(hook['command'], '${CLAUDE_PLUGIN_ROOT}/runtime/python')
                    self.assertEqual(hook['args'][:3], ['-I', '-B', '${CLAUDE_PLUGIN_ROOT}/hooks/wei.py'])
        writers = '^Write$|^Edit$|^MultiEdit$|^NotebookEdit$|^Bash$|^PowerShell$'
        # 寫之前看門禁；讀 wei 的結果檔、風格之前放行，不跳權限詢問
        self.assertEqual(hooks['PreToolUse'][0]['matcher'], writers + '|^Read$')
        self.assertEqual(hooks['PostToolUse'][0]['matcher'], writers)
        # 寫好草稿的那個 hook 只寫材料，不等子 AI
        self.assertLessEqual(hooks['PostToolUse'][0]['hooks'][0]['timeout'], 60)

    def test_session_start_has_one_hook_per_part(self):
        # 送出一句話也一樣：開著的對話換上新版時，規則是在這個事件交的；送出一句話多一個管 private 版本紀錄的
        for name, more in (('SessionStart', []), ('UserPromptSubmit', ['private'])):
            hooks = json.loads((ROOT / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks'][name][0]['hooks']
            modes = [str(part) for part in range(PARTS)] + more
            self.assertEqual([hook['args'] for hook in hooks], [['-I', '-B', '${CLAUDE_PLUGIN_ROOT}/hooks/wei.py', mode] for mode in modes], name)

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
        self.assertEqual(names, {'windows-x64', 'linux-glibc-x64', 'linux-glibc-arm64', 'linux-musl-x64', 'linux-musl-arm64'})
        self.assertIn('bin/python3.12', launcher)

    def test_no_sub_ai(self):
        # wei 不開子 AI（太耗額度）：沒有子 AI 的說明檔、子代理，程式只開 git（替 private 留版本紀錄），不開 claude
        self.assertFalse((ROOT / 'agents').exists())
        self.assertFalse((ROOT / 'prompts').exists())
        source = HOOK.read_text(encoding='utf-8')
        for word in ("'claude'", '--safe-mode', 'claude-sonnet', 'subprocess'):
            self.assertNotIn(word, source)
        self.assertEqual(set(re.findall(r'shutil\.which\(([^)]*)\)', source)), {"'git'"})
        self.assertEqual(set(re.findall(r'spawn\w*\([^,]*,\s*([^,]*),', source)), {"shutil.which('git')"})

    def test_style_skill(self):
        self.assertEqual(frontmatter(ROOT / 'skills' / 'style' / 'SKILL.md')['name'], 'style')
        skill = (ROOT / 'skills' / 'style' / 'SKILL.md').read_text(encoding='utf-8')
        self.assertIn('AskUserQuestion', skill)
        self.assertIn('$ARGUMENTS', skill)
        self.assertIn(TEXT['style_conversation_mark'], skill)

    def test_no_run_skill(self):
        # 技能只有兩個：/wei:style、/wei:remove
        self.assertEqual(sorted(path.name for path in (ROOT / 'skills').iterdir()), ['remove', 'style'])
        self.assertEqual(frontmatter(ROOT / 'skills' / 'remove' / 'SKILL.md')['name'], 'remove')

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


class Siblings(unittest.TestCase):
    # 同市集的外掛開著、這段對話卻沒啟動（例：被同名外掛蓋掉）：第一句話告訴使用者一次。外掛移除後，還開著的對話叫 hook 不留東西
    def setUp(self):
        self.work = pathlib.Path(tempfile.mkdtemp(prefix='wei-sib-'))
        self.addCleanup(shutil.rmtree, self.work, True)
        self.plugins = self.work / 'plugins'
        self.data = self.plugins / 'data' / 'wei-nginx'
        # 程式放一份到像快取的位置，才能放 .orphaned_at
        self.root = self.plugins / 'cache' / 'nginx' / 'wei' / '1'
        shutil.copytree(ROOT / 'hooks', self.root / 'hooks')
        shutil.copytree(ROOT / 'text', self.root / 'text')
        shutil.copytree(ROOT / 'rules', self.root / 'rules')
        shutil.copytree(ROOT / '.claude-plugin', self.root / '.claude-plugin')
        self.sibling = self.plugins / 'cache' / 'nginx' / 'ssot' / '1'
        (self.sibling / 'text').mkdir(parents=True)
        (self.sibling / 'text' / 'running.json').write_text('{"dir": "running"}', encoding='utf-8')
        self.enable({'wei@nginx': True, 'ssot@nginx': True, 'other@else': True})
        self.install('wei', 'ssot')

    def enable(self, plugins):
        (self.work / 'settings.json').write_text(json.dumps({'enabledPlugins': plugins}), encoding='utf-8')

    def install(self, *names):
        places = {name + '@nginx': [{'installPath': str(self.plugins / 'cache' / 'nginx' / name / '1')}] for name in names}
        (self.plugins / 'installed_plugins.json').write_text(json.dumps({'version': 2, 'plugins': places}), encoding='utf-8')

    def send(self, name, *part, **extra):
        env = {**os.environ, 'CLAUDE_PLUGIN_DATA': str(self.data), 'HOME': str(self.work), 'USERPROFILE': str(self.work)}
        done = subprocess.run([sys.executable, '-B', str(self.root / 'hooks' / 'wei.py'), *part], input=json.dumps({'hook_event_name': name, 'session_id': 'A', 'cwd': str(self.work), 'prompt': '你好', **extra}).encode(), capture_output=True, env=env)
        return json.loads(done.stdout.decode('utf-8'))

    def test_tells_once_when_a_sibling_did_not_start(self):
        self.send('SessionStart')
        first = self.send('UserPromptSubmit')
        self.assertIn('ssot', context(first))
        self.assertNotIn('{{', context(first))
        # 不用再撞稿的時候（這裡是沒記到這一句話）才看講了沒
        (self.data / 'turns' / 'A.json').unlink()
        self.assertEqual(self.send('Stop', last_assistant_message='好了'), {'decision': 'block', 'reason': RUN['tell_left'] + context(first)})
        self.assertEqual(self.send('Stop', last_assistant_message=RUN['silent'].replace('{{names}}', 'ssot') + '重開一段對話就好'), {})
        self.assertEqual(list(first), ['hookSpecificOutput'])
        self.assertEqual(self.send('UserPromptSubmit'), {})

    def test_quiet_when_the_sibling_started(self):
        mark = self.plugins / 'data' / 'ssot-nginx' / 'running' / 'A'
        mark.parent.mkdir(parents=True)
        mark.touch()
        self.send('SessionStart')
        self.assertEqual(self.send('UserPromptSubmit'), {})

    def test_only_the_first_running_plugin_tells(self):
        # 三個裡一個沒啟動：有啟動的兩個，只由名稱排前面的說
        other = self.plugins / 'cache' / 'nginx' / 'disegno' / '1' / 'text'
        other.mkdir(parents=True)
        (other / 'running.json').write_text('{"dir": "running"}', encoding='utf-8')
        self.enable({'wei@nginx': True, 'ssot@nginx': True, 'disegno@nginx': True})
        self.install('wei', 'ssot', 'disegno')
        mark = self.plugins / 'data' / 'disegno-nginx' / 'running' / 'A'
        mark.parent.mkdir(parents=True)
        mark.touch()
        self.send('SessionStart')
        self.assertEqual(self.send('UserPromptSubmit') == {}, True)

    def test_quiet_when_disabled_or_too_old_to_mark(self):
        self.enable({'wei@nginx': True, 'ssot@nginx': False})
        self.send('SessionStart')
        self.assertEqual(self.send('UserPromptSubmit'), {})
        self.enable({'wei@nginx': True, 'ssot@nginx': True})
        (self.sibling / 'text' / 'running.json').unlink()
        self.send('SessionStart', session_id='B')
        self.assertEqual(self.send('UserPromptSubmit', session_id='B'), {})

    def test_mark_lasts_as_long_as_the_session(self):
        [self.send('SessionStart', str(part)) for part in range(PARTS)]
        self.assertEqual(sorted(path.name for path in (self.data / 'running').iterdir()), ['A', 'A.1', 'A.2', 'A.3'])
        self.send('SessionEnd')
        self.assertEqual(list((self.data / 'running').iterdir()), [])

    def started(self):
        # 開對話時每個 hook 交的那一份
        return [context(self.send('SessionStart', str(part), session_id='S')) for part in range(PARTS)]

    def test_gives_the_rules_on_the_first_sentence_when_loaded_into_an_open_conversation(self):
        # 開著的對話換上這一版：沒有開對話的事件，第一個事件就是送出一句話；這一句話每個 hook 交自己那一份，跟開對話時交的一樣
        # 這時不看別的外掛有沒有啟動（一起載入的外掛還在記），也照樣記下這一句話
        expected = self.started()
        self.assertTrue(expected[0].startswith('wei：'))
        first = [self.send('UserPromptSubmit', str(part)) for part in range(PARTS)]
        self.assertEqual([context(output) for output in first], [text.replace(str(self.data / 'drafts' / 'S.md'), str(self.data / 'drafts' / 'A.md')) for text in expected])
        self.assertEqual([output.get('hookSpecificOutput', {'hookEventName': 'UserPromptSubmit'})['hookEventName'] for output in first], ['UserPromptSubmit'] * PARTS)
        self.assertFalse(any('沒有啟動' in context(output) for output in first))
        self.assertEqual(json.loads((self.data / 'turns' / 'A.json').read_text(encoding='utf-8'))['prompt'], '你好')
        version = json.loads((ROOT / '.claude-plugin' / 'plugin.json').read_text(encoding='utf-8'))['version']
        self.assertEqual([(self.data / 'running' / name).read_text(encoding='utf-8') for name in ('A', 'A.1', 'A.2', 'A.3')], [version] * PARTS)

    def test_the_sentence_after_that_looks_at_the_siblings(self):
        # 交完規則之後的那一句話才看：一起載入的外掛記好了就不說；真的沒啟動的只說一次，而且只有第 0 份的 hook 說
        [self.send('UserPromptSubmit', str(part)) for part in range(PARTS)]
        second = [self.send('UserPromptSubmit', str(part)) for part in range(PARTS)]
        self.assertIn('ssot', context(second[0]))
        self.assertEqual(second[1:], [{}] * (PARTS - 1))
        self.assertEqual([self.send('UserPromptSubmit', str(part)) for part in range(PARTS)], [{}] * PARTS)
        mark = self.plugins / 'data' / 'ssot-nginx' / 'running' / 'B'
        mark.parent.mkdir(parents=True)
        mark.touch()
        [self.send('UserPromptSubmit', str(part), session_id='B') for part in range(PARTS)]
        self.assertEqual([self.send('UserPromptSubmit', str(part), session_id='B') for part in range(PARTS)], [{}] * PARTS)

    def test_gives_the_rules_again_when_the_record_is_from_another_version(self):
        # 紀錄是別的版本留下的（開著的對話又換了一版；0.9.0 記的是空的檔）：這一版的規則再交一次
        for old in ('', '0.0.1'):
            [self.send('SessionStart', str(part)) for part in range(PARTS)]
            [(self.data / 'running' / name).write_text(old, encoding='utf-8') for name in ('A', 'A.1', 'A.2', 'A.3')]
            given = [context(self.send('UserPromptSubmit', str(part))) for part in range(PARTS)]
            self.assertTrue(given[0].startswith('wei：'), old)
            self.assertTrue(given[1].startswith(TEXT['part_head']), old)
            self.assertEqual([self.send('UserPromptSubmit', str(part)) for part in range(1, PARTS)], [{}] * (PARTS - 1))

    def test_gives_the_rules_again_after_compaction_even_with_a_record(self):
        # 對話被壓縮之後 Claude 手上沒有規則了：紀錄是這一版，開對話的事件還是每一份都交
        expected = [context(self.send('SessionStart', str(part))) for part in range(PARTS)]
        self.assertEqual([context(self.send('SessionStart', str(part), source='compact')) for part in range(PARTS)], expected)
        self.assertTrue(all(expected[:3]))

    def test_leaves_nothing_after_removal(self):
        (self.root / '.orphaned_at').touch()
        self.install('ssot')
        for name in ('SessionStart', 'UserPromptSubmit', 'PreToolUse', 'PostToolUse', 'Stop', 'SessionEnd'):
            self.assertEqual(self.send(name), {}, name)
        self.assertFalse(self.data.exists())

    def test_old_version_keeps_working_after_an_update(self):
        (self.root / '.orphaned_at').touch()
        self.assertNotEqual(self.send('SessionStart'), {})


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
