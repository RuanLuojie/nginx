# stress：照 thinking 的思考過程，開一群沒有記憶的金魚去撞「要看的東西」。
# 每一輪：找方向 → 檢查偏離 → 每個方向推極端並撞所有方向 → 檢查偏離（偏了退回重做一次）
#         → 找交界處 → 檢查偏離；交界處不只一處時 → 找根本原因 → 檢查偏離（偏了退回重做，最多兩次）
# 停下來的原因寫在 status.json：resolved（找到唯一的問題點）、needs runs（要大象實際跑一次）、
# split（是好幾個互不相關的問題，各自再跑一套）、或其他失敗。再下一次同樣的指令就從停下的地方接著跑。
# 每隻金魚用 claude -p 的限制模式開，只有 Read、Grep、Glob、WebFetch，
# 再由 scope.py 擋住 --read 以外的資料夾、--host 以外的網站。
# 用法：python stress.py --run 這次的資料夾 --model sonnet --read 要讓金魚讀的資料夾 [--host 網站] [--workers N] [--rounds 6]
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（claude、檔案、JSON）只在「邊界」那一段處理。
import argparse, contextlib, functools, itertools, json, os, re, shutil, subprocess, sys, threading, time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROLES = HERE.parent / 'roles'
SCOPE = HERE / 'scope.py'
FORMAT = 1                          # state.json 的格式；改了格式就加一，並在 FORMATS 寫怎麼接舊的
SYSTEM = '你沒有對話記憶。你只知道交給你的工作說明，和你自己讀到的檔。用繁體中文回答。'
# 這些環境變數會讓金魚連回主對話或帶著主對話的身分，開金魚前拿掉
DROP = ('CLAUDECODE', 'CLAUDE_CODE_SESSION_ID', 'CLAUDE_CODE_REMOTE_SESSION_ID',
        'CLAUDE_CODE_MESSAGING_SOCKET', 'CLAUDE_CODE_MESSAGING_TOKEN', 'CLAUDE_CODE_CHILD_SESSION',
        'CLAUDE_ADDITIONAL_DIRECTORIES', 'CLAUDE_CODE_ADDITIONAL_DIRECTORIES_CLAUDE_MD')
RETRY_NOTE = '\n上一次交的{what}被檢查偏離的角色退回，原因寫在 returned.md。這次照規定重做，避開那個原因。'


def arguments(argv):
    parser = argparse.ArgumentParser()
    parser.add_argument('--run', required=True, help='這次的資料夾，裡面要有大象寫好的 task.md')
    parser.add_argument('--model', required=True, help='金魚用的模型，例：sonnet、haiku')
    parser.add_argument('--read', action='append', default=[], help='金魚可以讀的資料夾（可以給好幾次）')
    parser.add_argument('--host', action='append', default=[], help='金魚可以讀的網站（可以給好幾次）')
    parser.add_argument('--workers', type=int, default=0, help='最多同時開幾隻金魚；0＝要開的全部同時開（每隻大約 250MB 記憶體）')
    parser.add_argument('--rounds', type=int, default=6, help='最多回頭補幾輪')
    return parser.parse_args(argv)


# ---- 邊界：外部依賴只在這裡接例外，接到就交回正規化過的值 ----

class _Caught(contextlib.suppress):
    # 跟 contextlib.suppress 一樣吞掉指定的例外，另外留下接到的那一個
    error = None

    def __exit__(self, kind, error, trace):
        self.error = error
        return super().__exit__(kind, error, trace)


def guarded(kinds, call, fallback):
    # 跑 call；接到 kinds 裡的例外，就交回 fallback(那個例外)
    caught = _Caught(*kinds)
    with caught:
        return call()
    return fallback(caught.error)


def run_claude(command, prompt, folder, env):
    # <remarks>外部依賴缺陷：claude 找不到時丟 OSError，跑太久丟 TimeoutExpired；兩種都當成這隻金魚沒跑完</remarks>
    call = lambda: subprocess.run(command, input=prompt.encode('utf-8'), capture_output=True, cwd=folder, env=env, timeout=1200).stdout.decode('utf-8', 'replace')
    return guarded((OSError, subprocess.TimeoutExpired), call, lambda error: json.dumps({'is_error': True, 'result': 'goldfish did not finish: %s' % error}))


def parse_json(text, fallback):
    # <remarks>外部依賴缺陷：claude 交回的不是 JSON 時丟 ValueError</remarks>
    return guarded((ValueError,), lambda: json.loads(text), lambda error: dict(fallback, result='goldfish did not finish: %s' % error))


# ---- 共用的小工具 ----

def section(text, title):
    found = re.findall(r'^###\s*' + re.escape(title) + r'[^\n]*\n(.*?)(?=^###\s|\Z)', text, re.S | re.M)
    return (found + [''])[0].strip()


def empty(text):
    return text.strip('。 *') in ('無', '')


def unresolved(point):
    return re.sub(r'^[*\s]+', '', point).startswith('還分不出來')


def rows(block):
    """一個方向一行；寫成好幾行的（中間沒有｜，或用｜開頭的），接在上一條後面。"""
    chunks = re.split(r'\n(?=[ \t]*(?!｜)[^\n｜]*｜)', block)
    joined = (' '.join(line.strip() for line in chunk.splitlines()).strip() for chunk in chunks)
    return [re.sub(r'^[-*\d.\s]+', '', row).strip() for row in filter(lambda row: '｜' in row, joined)]


def verdicts(block):
    """從檢查偏離的逐條判斷裡取出 {第一欄: (通過或偏了, 整行)}。"""
    def read(line):
        cells = [cell.strip() for cell in re.sub(r'^[-*\s]+', '', line.strip()).split('｜')]
        found = list(filter(lambda verdict: verdict in ('通過', '偏了'), (cell[:2] for cell in cells[1:3])))
        return cells[0].strip('`* '), (found + [None])[0], line.strip()
    read_lines = filter(lambda parsed: parsed[1] is not None, map(read, block.splitlines()))
    return {first: (verdict, line) for first, verdict, line in read_lines}


def listing(directions):
    return '\n'.join('%s｜%s' % (key, text) for key, text in directions.items())


def numbered(title, items):
    return title + '\n' + {True: '無', False: '\n'.join('%s｜%s' % item for item in items.items())}[not items]


class Run:
    """一次流程：一個資料夾、一個模型。"""

    def __init__(self, argv):
        self.args = arguments(argv)
        self.track = Path(self.args.run).resolve()
        self.task = (self.track / 'task.md').read_text(encoding='utf-8')
        self.state_file = self.track / 'state.json'
        self.runs = self.track / 'runs_done'      # 大象實際跑過的結果，每個檔一個實驗
        self.lock = threading.Lock()
        self.common = (ROLES / 'common.md').read_text(encoding='utf-8').strip()
        self.claude = {None: 'claude'}.get(shutil.which('claude'), shutil.which('claude'))
        self.settings = self.write_settings()
        self.refusals = {}                       # 被模型的安全機制擋下的金魚 → Request ID

    # ---- 紀錄、狀態 ----

    def log(self, **event):
        with self.lock, open(self.track / 'log.jsonl', 'a', encoding='utf-8') as stream:
            stream.write(json.dumps(dict(at=time.strftime('%Y-%m-%d %H:%M:%S'), **event), ensure_ascii=False) + '\n')

    def stop(self, reason, **detail):
        detail = dict(detail, refused=dict(self.refusals))
        self.log(stage='stop', reason=reason, **detail)
        (self.track / 'status.json').write_text(json.dumps(dict(reason=reason, **detail), ensure_ascii=False, indent=1), encoding='utf-8')
        return dict(reason=reason, **detail)

    def save(self, state):
        self.state_file.write_text(json.dumps(state, ensure_ascii=False, indent=1), encoding='utf-8')

    def load(self):
        fresh = lambda: {'format': FORMAT, 'round': 1, 'directions': {}, 'gaps': ''}
        saved = lambda: json.loads(self.state_file.read_text(encoding='utf-8'))
        return {True: saved, False: fresh}[self.state_file.exists()]()

    # ---- 開一隻金魚 ----

    def role(self, name, **fill):
        text = (ROLES / (name + '.md')).read_text(encoding='utf-8').replace('{{COMMON}}', self.common)
        text = functools.reduce(lambda done, item: done.replace('{{%s}}' % item[0], item[1]), fill.items(), text)
        return re.sub(r'\{\{\w+\}\}', '', text)

    def run_files(self):
        return {'runs/' + path.name: path.read_text(encoding='utf-8') for path in sorted(self.runs.glob('*.md'))}

    def write_settings(self):
        path = self.track / '.lock' / 'settings.json'
        path.parent.mkdir(exist_ok=True)
        command = '"%s" "%s"' % (sys.executable, SCOPE)
        path.write_text(json.dumps({'hooks': {'PreToolUse': [{'matcher': 'Read|Grep|Glob|WebFetch',
                        'hooks': [{'type': 'command', 'command': command}]}]}}), encoding='utf-8')
        return path

    def goldfish(self, name, prompt, files):
        """開一隻金魚：建它自己的資料夾，只放它要讀的東西。回傳 (交回的文字, 是否失敗)。"""
        folder = self.track / name
        shutil.rmtree(folder, ignore_errors=True)
        folder.mkdir(parents=True)
        written = dict({'task.md': self.task, 'prompt.md': prompt}, **files)
        [((folder / relative).parent.mkdir(parents=True, exist_ok=True), (folder / relative).write_text(content, encoding='utf-8'))
         for relative, content in written.items()]
        reads = [str(Path(path).resolve()) for path in self.args.read]
        env = dict(filter(lambda item: item[0] not in DROP, os.environ.items()),
                   GOLDFISH_ROOTS=os.pathsep.join([str(folder)] + reads), GOLDFISH_HOSTS=','.join(self.args.host))
        command = [self.claude, '-p', '--restricted', '--strict-mcp-config', '--tools', 'Read,Grep,Glob,WebFetch',
                   '--model', self.args.model, '--system-prompt', SYSTEM, '--no-session-persistence',
                   '--settings', str(self.settings), '--output-format', 'json'] + [part for path in reads for part in ('--add-dir', path)]
        self.log(stage='start', name=name)
        output = run_claude(command, prompt, folder, env)
        (folder / 'result.json').write_text(output, encoding='utf-8')
        result = parse_json(output, {'is_error': True})
        text = {None: ''}.get(result.get('result'), result.get('result'))
        refused = result.get('stop_reason') == 'refusal'
        failed = any((refused, bool(result.get('is_error', False))))
        (folder / 'answer.md').write_text(text, encoding='utf-8')
        request = (re.findall(r'req_[A-Za-z0-9]+', text) + [''])[0]
        self.refusals.update({True: {name: request}, False: {}}[refused])
        self.log(stage='done', name=name, failed=failed, refused=refused, request=request,
                 cost=result.get('total_cost_usd'), turns=result.get('num_turns'))
        return text, failed

    def parallel(self, call, jobs):
        """jobs：{key: call 的參數}。全部同時開；--workers 有給，就最多同時開那麼多隻。交回 {key: call 的結果}。"""
        size = max(1, min(len(jobs), {0: len(jobs)}.get(self.args.workers, self.args.workers)))
        with ThreadPoolExecutor(size) as pool:
            started = {key: pool.submit(call, *args) for key, args in jobs.items()}
            return {key: job.result() for key, job in started.items()}

    # ---- 推極端、互相撞 ----

    def push_one(self, tag, directions, key, retry=''):
        name = '%s_push_%s%s' % (tag, key, {True: '', False: '_retry'}[not retry])
        files = dict({'directions.md': listing(directions), 'mine.md': '%s｜%s' % (key, directions[key])}, **self.run_files())
        files.update({True: {}, False: {'returned.md': retry}}[not retry])
        extra = {True: '', False: RETRY_NOTE.format(what='報告')}[not retry]
        return self.goldfish(name, self.role('push', RETRY=extra), files)

    def check_one(self, tag, attempt, key, text):
        """一份報告一隻檢查偏離。交回 (退回的原因，通過就是空字串, 是否失敗)。"""
        checked, failed = self.goldfish('%s_drift_push_%s%s' % (tag, key, attempt), self.role('drift_push'),
                                        dict({'report.md': text}, **self.run_files()))
        verdict = re.sub(r'^[-*`\s]+', '', section(checked, '判斷'))
        return {True: verdict, False: ''}[all((not failed, verdict.startswith('偏了')))], failed

    def check_push(self, tag, attempt, reports):
        """每份報告各一隻檢查偏離，同時開：交回 {方向: 退回的原因}。沒有報告就不開金魚。"""
        judged = self.parallel(self.check_one, {key: (tag, attempt, key, text) for key, text in reports.items()})
        bad = {key: reason for key, (reason, failed) in filter(lambda item: bool(item[1][0]), judged.items())}
        failed = sorted(key for key, (reason, broke) in filter(lambda item: item[1][1], judged.items()))
        self.log(stage='drift_push', round=tag, attempt={True: 'first', False: attempt}[not attempt], bad=sorted(bad), checked=len(judged), failed=failed)
        return bad

    def why_missing(self, tag, key, retry):
        # 判斷：這隻是被安全機制擋下，還是執行失敗 → 寫給找交界處的金魚看的原因
        name = '%s_push_%s%s' % (tag, key, retry)
        blocked = '被模型的安全機制擋下（Request ID：%s），沒有報告。這不代表這個方向沒問題，只是沒有人推過它。' % self.refusals.get(name, '')
        failed = '執行失敗，沒有報告。這不代表這個方向沒問題，只是沒有人推過它。'
        return {True: blocked, False: failed}[name in self.refusals]

    def push_all(self, tag, directions):
        """每個方向各一隻：推極端並撞所有方向。偏了的退回重做一次，重做還是偏了就拿掉。"""
        done = self.parallel(self.push_one, {key: (tag, directions, key) for key in directions})
        missing = {key: self.why_missing(tag, key, '') for key, (text, failed) in filter(lambda item: item[1][1], done.items())}
        reports = {key: text for key, (text, failed) in filter(lambda item: not item[1][1], done.items())}
        first_bad = self.check_push(tag, '', reports)
        redone = self.parallel(self.push_one, {key: (tag, directions, key, reason) for key, reason in first_bad.items()})
        missing.update({key: self.why_missing(tag, key, '_retry') for key, (text, failed) in filter(lambda item: item[1][1], redone.items())})
        again = {key: text for key, (text, failed) in filter(lambda item: not item[1][1], redone.items())}
        [reports.pop(key) for key in first_bad]
        reports.update(again)
        second_bad = self.check_push(tag, '_retry', again)
        missing.update({key: '重做後檢查偏離還是判偏了：' + reason for key, reason in second_bad.items()})
        [reports.pop(key) for key in second_bad]
        return reports, missing

    # ---- 交界處、根本原因：做完交給檢查偏離，偏了退回重做，最多兩次 ----

    def checked_step(self, tag, kind, files, what):
        outcome = {'made': None, 'status': 'not run', 'reason': '', 'go': True}
        def attempt(number):
            name = '%s_%s%s' % (tag, kind, {True: '', False: '_retry%d' % number}[number == 0])
            back = {True: {}, False: {'returned.md': outcome['reason']}}[not outcome['reason']]
            extra = {True: '', False: RETRY_NOTE.format(what=what)}[not outcome['reason']]
            made, failed = self.goldfish(name, self.role(kind, RETRY=extra), dict(files, **back))
            def check():
                checked, check_failed = self.goldfish(name.replace(kind, 'drift_' + kind), self.role('drift_' + kind),
                                                      dict(files, **{kind + '.md': made}, **back))
                verdict = section(checked, '判斷')
                self.log(stage='drift_' + kind, round=tag, attempt=number, failed=check_failed, verdict=verdict[:200])
                drifted = all((not check_failed, verdict.startswith('偏了')))
                status = {(True, False): 'drift check failed', (False, False): 'checked', (False, True): 'still drifted after retries'}[(check_failed, drifted)]
                outcome.update(made=made, status=status, reason={True: verdict, False: ''}[drifted], go=drifted)
            blocked = {True: 'blocked by safeguard', False: kind + ' failed'}[name in self.refusals]
            {True: lambda: outcome.update(made=None, status=blocked, go=False), False: check}[failed]()
        [attempt(number) for number in itertools.takewhile(lambda number: outcome['go'], range(3))]
        return outcome['made'], outcome['status']

    # ---- 一輪 ----

    def find_directions(self, state, tag):
        gap_text = {True: '', False: ('\n這是第 %d 次找方向。已經有的方向寫在 old_directions.md（每個有編號），不要重寫，只交新的。'
                                      '上一次對撞後，還缺下面這些才分得出問題點，只針對它們補新的方向：\n%s\n') % (state['round'], state['gaps'])}[not state['gaps']]
        found, failed = self.goldfish(tag + '_finder', self.role('finder', GAPS=gap_text),
                                      dict({'old_directions.md': listing(state['directions'])}, **self.run_files()))
        start = state.setdefault('next_id', len(state['directions']) + 1)
        found_rows = [re.sub(r'^`?D\d+`?\s*｜', '', row) for row in rows(section(found, '方向'))]
        new = {'D%02d' % (start + number): row for number, row in enumerate(found_rows)}
        state['next_id'] = start + len(new)
        return dict(state.pop('pending', {}), **new), failed

    def judge_directions(self, state, tag, new):
        judged, failures = {}, []
        def attempt(suffix):
            todo = dict(filter(lambda item: item[0] not in judged, new.items()))
            run = lambda: self.goldfish(tag + '_drift_dirs' + suffix, self.role('drift_dirs'), dict({'directions.md': listing(todo)}, **self.run_files()))
            checked, failed = {True: lambda: ('', False), False: run}[not todo]()
            failures.append(failed)
            judged.update({True: {}, False: verdicts(section(checked, '逐一判斷'))}[failed])
        [attempt(suffix) for suffix in itertools.takewhile(lambda suffix: not any(failures), ('', '_retry'))]
        passed = dict(filter(lambda item: judged.get(item[0], ('',))[0] == '通過', new.items()))
        self.log(stage='directions', round=tag, found=sorted(new), passed=sorted(passed), unjudged=sorted(set(new) - set(judged)))
        state['directions'].update(passed)
        state.setdefault('dropped', {}).update({key: '%s｜%s' % (text, judged.get(key, ('', '沒有被判斷'))[1]) for key, text in filter(lambda item: item[0] not in passed, new.items())})
        self.save(state)
        return any(failures)

    def one_round(self, state):
        tag = 'r%d' % state['round']
        context = {'tag': tag}
        steps = (
            lambda: {True: lambda: self.stop('round limit', round='r%d' % (state['round'] - 1)), False: lambda: None}[state['round'] > self.args.rounds](),
            lambda: self.step_directions(state, context),
            lambda: {True: lambda: self.stop('no directions passed', round=tag), False: lambda: None}[not state['directions']](),
            lambda: self.step_collide(state, context),
            lambda: self.step_root(state, context),
            lambda: self.step_finish(state, context),
        )
        return next(filter(None, (step() for step in steps)), None)

    def step_directions(self, state, context):
        new, failed = self.find_directions(state, context['tag'])
        stopped = {True: lambda: self.stop('finder failed', round=context['tag']), False: lambda: None}[failed]()
        judge = lambda: {True: lambda: self.stop('drift_dirs failed', round=context['tag']), False: lambda: None}[self.judge_directions(state, context['tag'], new)]()
        return {True: lambda: stopped, False: judge}[bool(stopped)]()

    def step_collide(self, state, context):
        tag = context['tag']
        reports, missing = self.push_all(tag, state['directions'])
        self.log(stage='pushed', round=tag, reports=sorted(reports), missing=missing)
        context['files'] = dict({'directions.md': listing(state['directions']),
                                 'dropped.md': numbered('被檢查偏離擋下、所以沒有推極端的方向（編號｜方向｜當時的判斷）：', state['dropped']),
                                 'missing.md': numbered('通過了方向的檢查、但沒有報告的方向（編號｜原因）：', missing),
                                 **{'reports/%s.md' % key: text for key, text in reports.items()}}, **self.run_files())
        joined, status = self.checked_step(tag, 'junction', context['files'], '交界處報告')
        context.update(answer=joined, final=tag + '_junction')
        record = lambda: (context.update(point=section(joined, '交界處'), gaps=section(joined, '還缺的'), to_run=section(joined, '要實際跑一次才知道的')),
                          self.log(stage='junction', round=tag, status=status, resolved=not unresolved(context['point']), point=context['point'][:300]))
        return {True: lambda: self.stop(status, round=tag), False: lambda: (record(), None)[1]}[joined is None]()

    def step_root(self, state, context):
        """交界處不只一處：交給第 3 步看是不是同一個根本。"""
        tag = context['tag']
        def root():
            found, status = self.checked_step(tag, 'root', dict(context['files'], **{'junction.md': context['answer']}), '根本原因報告')
            def record():
                context.update(point=section(found, '唯一的問題點'), gaps=section(found, '還缺的'),
                               to_run=section(found, '要實際跑一次才知道的'), final=tag + '_root')
                self.log(stage='root', round=tag, status=status, resolved=not unresolved(context['point']), point=context['point'][:300])
                split = re.sub(r'^[*\s]+', '', context['point']).startswith('是好幾個問題')
                write = lambda: ((self.track / 'problems.md').write_text(context['point'], encoding='utf-8'),
                                 self.stop('split', round=tag, file='problems.md', answer=context['final']))[1]
                return {True: write, False: lambda: None}[split]()
            return {True: lambda: self.stop(status, round=tag), False: record}[found is None]()
        return {True: root, False: lambda: None}[unresolved(context['point'])]()

    def step_finish(self, state, context):
        tag = context['tag']
        def resolved():
            (self.track / 'result.md').write_text(context['point'], encoding='utf-8')
            return self.stop('resolved', round=tag, file='result.md', answer=context['final'])
        def next_round():
            state['round'] += 1
            state['gaps'] = {True: '', False: context['gaps']}[empty(context['gaps'])]
            self.save(state)
            def needs_runs():
                (self.track / ('to_run_%s.md' % tag)).write_text(context['to_run'], encoding='utf-8')
                return self.stop('needs runs', round=tag, file='to_run_%s.md' % tag, answer=context['final'])
            no_gaps = lambda: {True: lambda: self.stop('unresolved with no gaps', round=tag, answer=context['final']), False: lambda: None}[not state['gaps']]()
            return {True: no_gaps, False: needs_runs}[empty(context['to_run'])]()
        return {True: next_round, False: resolved}[unresolved(context['point'])]()

    def main(self):
        state = self.load()
        self.log(stage='runs_given', files=sorted(self.run_files()), resume=self.state_file.exists())
        wrong_format = lambda: self.stop('state format %s is not %d; start a new folder' % (state.get('format'), FORMAT))
        rounds = lambda: next(filter(None, (self.one_round(state) for _ in itertools.count())))
        result = {True: rounds, False: wrong_format}[state.get('format', 1) == FORMAT]()
        return result


# 直接執行時才跑；被測試 import 時不跑
{True: lambda: Run(sys.argv[1:]).main(), False: lambda: None}[__name__ == '__main__']()
