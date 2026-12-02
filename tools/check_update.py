# 發布前檢查：已經裝了舊版的人按「更新」之後，資料有沒有跟著過來。
# 做法：開一個全新、隔離的 HOME（不碰你真的設定），用舊版的 repo 當本機市集裝好外掛、開一次對話讓它建資料，
# 在資料資料夾放一個 MARKER 檔當作「舊資料」，再把市集換成現在的 repo、更新、開一次對話，最後看新版讀的資料資料夾裡有沒有舊資料。
# 會開兩次 claude -p（haiku、只回一個字），花很少的額度。
# 用法：python tools/check_update.py 外掛的舊名字 舊版的 commit [--config python=python3] [--keep]
#   例：python tools/check_update.py knowledge 65a6adf --config python=python3
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。
import argparse, json, os, shutil, subprocess, sys, tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('plugin', help='舊版裡外掛的名字')
parser.add_argument('commit', help='舊版的 commit')
parser.add_argument('--config', action='append', default=[], help='安裝時要給的選項，例：python=python3')
parser.add_argument('--keep', action='store_true', help='跑完不刪暫存資料夾，方便自己看')
ARGS = parser.parse_args()

CLAUDE = {None: 'claude'}.get(shutil.which('claude'), shutil.which('claude'))
WORK = Path(tempfile.mkdtemp(prefix='hardskill-update-'))
HOME, MARKET = WORK / 'home', WORK / 'market'
HOME.mkdir()
DROP = ('CLAUDECODE', 'CLAUDE_CODE_SESSION_ID', 'CLAUDE_CODE_REMOTE_SESSION_ID', 'CLAUDE_CODE_MESSAGING_SOCKET',
        'CLAUDE_CODE_MESSAGING_TOKEN', 'CLAUDE_CODE_CHILD_SESSION')
ENV = dict(filter(lambda item: item[0] not in DROP, os.environ.items()), HOME=str(HOME), USERPROFILE=str(HOME))
DATA = HOME / '.claude' / 'plugins' / 'data'


def claude(*args):
    done = subprocess.run([CLAUDE, *args], cwd=WORK, env=ENV, capture_output=True, text=True, stdin=subprocess.DEVNULL, timeout=600)
    return (done.stdout + done.stderr).strip()


def session():
    return claude('-p', 'reply ok', '--model', 'haiku', '--max-turns', '1', '--no-session-persistence')


def fill_market(files):
    shutil.rmtree(MARKET, ignore_errors=True)
    files(MARKET)
    shutil.rmtree(MARKET / '.git', ignore_errors=True)


def old_market(target):
    target.mkdir()
    archive = subprocess.run(['git', 'archive', '--format=tar', ARGS.commit], cwd=REPO, capture_output=True, check=True).stdout
    subprocess.run(['tar', '-x', '-C', str(target)], input=archive, check=True)


def new_market(target):
    shutil.copytree(REPO, target, ignore=shutil.ignore_patterns('.git', '__pycache__'))


def settings():
    data = json.loads((HOME / '.claude' / 'settings.json').read_text(encoding='utf-8'))
    return {key: data.get(key, {}) for key in ('enabledPlugins', 'pluginConfigs')}


def folders():
    listing = lambda: {folder.name: sorted(path.name for path in folder.iterdir()) for folder in sorted(DATA.iterdir())}
    return {True: listing, False: dict}[DATA.exists()]()


report = {}
fill_market(old_market)
report['舊版：加市集'] = claude('plugin', 'marketplace', 'add', str(MARKET))
install = ['plugin', 'install', '%s@hardskill' % ARGS.plugin] + [part for value in ARGS.config for part in ('--config', value)]
report['舊版：安裝'] = claude(*install)
report['舊版：開一次對話'] = session()
report['舊版：資料資料夾'] = folders()
[(DATA / name / 'MARKER').write_text('舊版留下的資料', encoding='utf-8') for name in folders()]
fill_market(new_market)
report['新版：更新市集'] = claude('plugin', 'marketplace', 'update', 'hardskill')
report['新版：開一次對話'] = session()
report['新版：外掛清單'] = claude('plugin', 'list')
report['新版：設定'] = settings()
report['新版：資料資料夾'] = folders()
enabled_keys = settings()['enabledPlugins']
enabled = [key.split('@')[0] for key, on in filter(lambda item: all((item[1], item[0].endswith('@hardskill'))), enabled_keys.items())]
reading = {name: 'MARKER' in folders().get('%s-hardskill' % name, []) for name in enabled}
report['結果：新版讀的資料資料夾裡有舊資料'] = reading
had_data = bool(report['舊版：資料資料夾'])
# 判斷：舊版有沒有建資料資料夾 → 有就要新版讀得到舊資料；沒有就沒有資料要接
passed = {True: all((bool(reading), all(reading.values()))), False: True}[had_data]
report['結果：舊版有沒有資料資料夾'] = had_data
print(json.dumps(report, ensure_ascii=False, indent=1))
print({True: '\n通過', False: '\n沒通過：新版讀的資料資料夾裡沒有舊資料，或外掛沒有被啟用'}[passed])
{True: lambda: None, False: lambda: shutil.rmtree(WORK, ignore_errors=True)}[ARGS.keep]()
sys.exit({True: 0, False: 1}[passed])
