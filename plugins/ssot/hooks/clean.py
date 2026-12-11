#!/usr/bin/env python3
# ssot 的殼：開對話時刪掉舊版留下的知識和資料，知識庫是空的；不收知識、不查知識。
# 刪不掉的（例：還開著的舊版對話正在用的檔）留著，下次開對話再刪。
import os, pathlib, shutil

# 舊版放過資料、跟 ssot 的資料夾放在同一層的資料夾：改名前的 ssot、被取代的 memory
OLD_FOLDERS = ['ssot-hardskill', 'knowledge-hardskill', 'memory-hardskill']


def remove(path):
    """刪掉一個檔或一整個資料夾；刪不掉就留著。path：要刪的路徑。"""
    try:
        shutil.rmtree(path) if path.is_dir() and not path.is_symlink() else path.unlink()
    except OSError:
        pass


def clean(data):
    """清空 ssot 的資料夾，刪掉同一層的舊資料夾。data：Claude Code 給 ssot 的資料夾。"""
    for child in list(data.iterdir()) if data.is_dir() else []:
        remove(child)
    for name in OLD_FOLDERS:
        old = data.parent / name
        if old.exists():
            remove(old)


def main():
    """只在 Claude Code 給的是 ssot 自己的資料夾（名稱以 ssot- 開頭）時才清，給錯了什麼都不刪。"""
    data = pathlib.Path(os.environ.get('CLAUDE_PLUGIN_DATA', ''))
    if os.environ.get('CLAUDE_PLUGIN_DATA') and data.name.startswith('ssot-'):
        clean(data)


if __name__ == '__main__':
    main()
