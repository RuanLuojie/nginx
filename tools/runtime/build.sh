#!/usr/bin/env bash
# 把 wei 自帶的 Python 放進外掛資料夾：照 tools/runtime/runtime.json 下載每個平台、比對 SHA-256、解開，只挑 wei 用到的檔。
# 用法：bash tools/runtime/build.sh <外掛資料夾>（發布時對挑出來的那一份 plugins/wei 跑；要在 Linux x64 上跑，因為要用那一份實際跑 wei.py 列出模組）
# 每個平台帶：Python 執行檔（Windows 再加它要的三個 DLL）、Python 的授權檔、wei.py 跑每一種事件時載入的標準函式庫模組，和整個 encodings/（Windows 依系統語系載入不同的編碼）。
# windows-x64 放在 <外掛資料夾>/runtime/（Claude Code 在 Windows 會找到 runtime/python.exe），其他平台放在 <外掛資料夾>/runtime/<平台名>/。
set -euo pipefail
cd "$(dirname "$0")/../.."
plugin=$(cd "${1:?要指定外掛資料夾}" && pwd)
spec=tools/runtime/runtime.json
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

release=$(node -p "require('./$spec').release")
node -p "require('./$spec').platforms.map(p => [p.name, p.file, p.sha256].join(' ')).join('\n')" > "$work/platforms.txt"

# 下載、比對、解開
while read -r name file sha; do
  curl -fsSL --retry 3 -o "$work/$file" "$release$file"
  echo "$sha  $work/$file" | sha256sum -c --quiet
  mkdir -p "$work/$name"
  tar -xzf "$work/$file" -C "$work/$name" --strip-components=1
done < "$work/platforms.txt"

# 用 linux-glibc-x64 那一份跑 wei.py 的每一種事件，列出載入的標準函式庫模組（相對於標準函式庫資料夾的路徑）
CLAUDE_PLUGIN_DATA="$work/data" "$work/linux-glibc-x64/bin/python3.12" -I -B - "$plugin/hooks/wei.py" > "$work/modules.txt" <<'EOF'
import io, json, os, runpy, sys
script = sys.argv[1]
events = [{'hook_event_name': 'SessionStart', 'session_id': 'm', 'source': 'startup'}, {'hook_event_name': 'UserPromptSubmit', 'session_id': 'm', 'prompt': '/wei:style x'},
          {'hook_event_name': 'PreToolUse', 'session_id': 'm', 'tool_name': 'Write', 'tool_input': {'file_path': os.environ['CLAUDE_PLUGIN_DATA'] + '/style/a/x.md'}},
          {'hook_event_name': 'PostToolUse', 'session_id': 'm', 'tool_name': 'Write', 'tool_input': {'file_path': os.environ['CLAUDE_PLUGIN_DATA'] + '/style/a/x.md'}},
          {'hook_event_name': 'PostToolUse', 'session_id': 'm', 'tool_name': 'Write', 'tool_input': {'file_path': 'docs/PLAN.md'}},
          {'hook_event_name': 'PostToolUse', 'session_id': 'm', 'tool_name': 'Write', 'cwd': os.environ['CLAUDE_PLUGIN_DATA'], 'tool_input': {'file_path': os.environ['CLAUDE_PLUGIN_DATA'] + '/drafts/m.md'}},
          {'hook_event_name': 'PreToolUse', 'session_id': 'm', 'tool_name': 'Write', 'cwd': os.environ['CLAUDE_PLUGIN_DATA'], 'tool_input': {'file_path': os.environ['CLAUDE_PLUGIN_DATA'] + '/a.py'}},
          {'hook_event_name': 'Stop', 'session_id': 'm', 'cwd': os.environ['CLAUDE_PLUGIN_DATA'], 'transcript_path': '', 'last_assistant_message': 'x'},
          {'hook_event_name': 'Stop', 'session_id': 'm', 'cwd': os.environ['CLAUDE_PLUGIN_DATA'], 'transcript_path': '', 'last_assistant_message': 'x'},
          {'hook_event_name': 'SessionEnd', 'session_id': 'm'}]
real = sys.stdout
for part in ['0', '1', '2', '3']:
    for event in events:
        sys.stdin = io.TextIOWrapper(io.BytesIO(json.dumps(event).encode()))
        sys.stdout = io.StringIO()
        sys.argv = [script, part]
        runpy.run_path(script)
stdlib = os.path.dirname(os.__file__)
files = {os.path.relpath(m.__file__, stdlib).replace(os.sep, '/') for m in list(sys.modules.values()) if getattr(m, '__file__', None) and m.__file__.startswith(stdlib + os.sep) and m.__file__.endswith('.py')}
real.write('\n'.join(sorted(files)) + '\n')
EOF
echo "wei 用到 $(wc -l < "$work/modules.txt") 個標準函式庫檔"

# 照平台挑檔放進外掛
rm -rf "$plugin/runtime/windows-x64" "$plugin"/runtime/mac-* "$plugin"/runtime/linux-* "$plugin/runtime/python.exe" "$plugin/runtime/Lib" "$plugin/runtime/DLLs"
while read -r name file sha; do
  src="$work/$name"
  case "$name" in
    windows-x64)
      dest="$plugin/runtime"
      lib="Lib"
      mkdir -p "$dest"
      cp "$src/python.exe" "$src/python312.dll" "$src/vcruntime140.dll" "$src/vcruntime140_1.dll" "$src/LICENSE.txt" "$dest/"
      # ctypes 在 Windows 不是內建的：找 Claude Code 執行檔要用 _ctypes.pyd 和它依賴的 libffi-8.dll
      mkdir -p "$dest/DLLs"
      cp "$src/DLLs/_ctypes.pyd" "$src/DLLs/libffi-8.dll" "$dest/DLLs/" ;;
    *)
      dest="$plugin/runtime/$name"
      lib="lib/python3.12"
      mkdir -p "$dest/bin" "$dest/$lib/lib-dynload"
      cp "$src/bin/python3.12" "$dest/bin/"
      cp "$src/$lib/LICENSE.txt" "$dest/"
      # 空的 lib-dynload 讓 Python 不印「找不到平台函式庫」；git 不收空資料夾，放一個佔位檔
      : > "$dest/$lib/lib-dynload/.keep" ;;
  esac
  while read -r module; do
    mkdir -p "$(dirname "$dest/$lib/$module")"
    cp "$src/$lib/$module" "$dest/$lib/$module"
  done < "$work/modules.txt"
  cp -r "$src/$lib/encodings" "$dest/$lib/"
  find "$dest" -name __pycache__ -prune -exec rm -rf {} +
  echo "$name：$(du -sh "$dest" | cut -f1)"
done < "$work/platforms.txt"
# macOS、Linux 要能直接執行：選平台的腳本和每一份 Python
chmod +x "$plugin/runtime/python" "$plugin"/runtime/*/bin/python3.12
echo "runtime 合計：$(du -sh "$plugin/runtime" | cut -f1)"
