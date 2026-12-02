# 金魚的 PreToolUse hook：只准讀 GOLDFISH_ROOTS 列的資料夾、只准讀 GOLDFISH_HOSTS 列的網站，其他一律擋下。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。
import json, os, sys
from urllib.parse import urlparse

ROOTS = [os.path.normcase(os.path.realpath(root)) for root in filter(None, os.environ.get('GOLDFISH_ROOTS', '').split(os.pathsep))]
HOSTS = [host.strip().lower() for host in filter(str.strip, os.environ.get('GOLDFISH_HOSTS', '').split(','))]
event = json.load(sys.stdin)
tool, args = event.get('tool_name', ''), event.get('tool_input', {})


def inside(path):
    path = os.path.normcase(os.path.realpath(os.path.expanduser(path)))
    return any(any((path == root, path.startswith(root.rstrip(os.sep) + os.sep))) for root in ROOTS)


def host_ok(url):
    host = {None: ''}.get(urlparse(url).hostname, urlparse(url).hostname).lower()
    return any(any((host == allowed, host.endswith('.' + allowed))) for allowed in HOSTS)


def folder(given):
    # Grep、Glob 沒給 path 時，搜的是目前的資料夾
    return {None: os.getcwd(), '': os.getcwd()}.get(given, given)


# 判斷：哪個工具 → 怎麼檢查；表上沒有的工具一律擋下
CHECKS = {
    'Read': lambda: inside(args.get('file_path', '')),
    'Grep': lambda: inside(folder(args.get('path'))),
    'Glob': lambda: inside(folder(args.get('path'))),
    'WebFetch': lambda: host_ok(args.get('url', '')),
}
ok = CHECKS.get(tool, lambda: False)()
listed = lambda items: {True: '（無）', False: '、'.join(items)}[not items]
reason = '超出範圍：只能讀這些資料夾底下的檔：%s；網頁只能讀：%s' % (listed(ROOTS), listed(HOSTS))
deny = {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'deny', 'permissionDecisionReason': reason}}
print(json.dumps({True: {}, False: deny}[ok], ensure_ascii=False))
