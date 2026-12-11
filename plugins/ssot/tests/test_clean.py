#!/usr/bin/env python3
# ssot 殼的測試：開對話時清空 ssot 的資料夾、刪掉同一層的舊資料夾，別的資料夾不碰；給錯資料夾時什麼都不刪
import os, pathlib, subprocess, sys, tempfile, unittest

HOOK = pathlib.Path(__file__).resolve().parent.parent / 'hooks' / 'clean.py'


def run(data):
    """照 Claude Code 開對話的方式跑一次 hook，回傳結束碼和印出來的字。data：交給 hook 的 CLAUDE_PLUGIN_DATA，None 表示不給。"""
    env = {key: value for key, value in os.environ.items() if key != 'CLAUDE_PLUGIN_DATA'}
    env.update({'CLAUDE_PLUGIN_DATA': str(data)} if data is not None else {})
    done = subprocess.run([sys.executable, '-I', '-B', str(HOOK)], input='{"hook_event_name":"SessionStart"}',
                          capture_output=True, text=True, env=env, timeout=30)
    return done.returncode, done.stdout + done.stderr


class Shell(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.tmp.name)
        self.data = self.root / 'ssot-nginx'
        (self.data / 'backup').mkdir(parents=True)
        (self.data / 'knowledge.db').write_text('x')
        (self.data / 'backup' / 'knowledge-2026-12-10.db').write_text('x')
        for name in ['ssot-hardskill', 'knowledge-hardskill', 'memory-hardskill']:
            (self.root / name).mkdir()
            (self.root / name / 'knowledge.db').write_text('x')
        (self.root / 'wei-nginx').mkdir()
        (self.root / 'wei-nginx' / 'keep.txt').write_text('x')

    def tearDown(self):
        self.tmp.cleanup()

    def test_clears_data_and_old_folders(self):
        code, out = run(self.data)
        self.assertEqual((code, out), (0, ''))
        self.assertEqual(list(self.data.iterdir()), [])
        self.assertEqual(sorted(p.name for p in self.root.iterdir()), ['ssot-nginx', 'wei-nginx'])
        self.assertTrue((self.root / 'wei-nginx' / 'keep.txt').exists())

    def test_second_run_on_empty_folder(self):
        run(self.data)
        self.assertEqual(run(self.data), (0, ''))
        self.assertTrue(self.data.is_dir())

    def test_missing_folder(self):
        self.assertEqual(run(self.root / 'ssot-other'), (0, ''))

    def test_wrong_folder_deletes_nothing(self):
        self.assertEqual(run(self.root / 'wei-nginx'), (0, ''))
        self.assertTrue((self.root / 'wei-nginx' / 'keep.txt').exists())
        self.assertTrue((self.root / 'memory-hardskill').exists())

    def test_no_folder_given(self):
        self.assertEqual(run(None), (0, ''))
        self.assertTrue((self.data / 'knowledge.db').exists())


if __name__ == '__main__':
    unittest.main()
