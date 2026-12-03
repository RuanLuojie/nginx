# 影片轉文字：把 designmotionhq.com/patterns 每一篇的影片旁白轉成英文逐字稿，一篇一份文字檔。
# 在 Docker 裡跑，由同一個資料夾的 run.sh 開，不直接跑。
#   fetch：連網，列出每一篇，下載還沒轉過的影片到 /work，模型下載到 /models（已經有就不再下載）。
#   transcribe：不連網，把 /work 的影片轉成文字寫到 /out/<篇名>.txt，轉完刪掉影片。
# 後面可以接篇名，只做那幾篇（例：fetch visual-hierarchy）。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。
import concurrent.futures, pathlib, re, sys, urllib.request

SITE = 'https://designmotionhq.com'
MODEL = 'Systran/faster-whisper-small.en'
OUT = pathlib.Path('/out')
WORK = pathlib.Path('/work')
HEADERS = {'User-Agent': 'video-transcript'}
# 同時下載 4 支；同時轉 3 支、每支 6 個執行緒，共 18 個，留一些核心給電腦本身用
DOWNLOADS = 4
WORKERS = 3
THREADS = 6
NO_VIDEO = '沒有影片'
NO_SPEECH = '沒有旁白'


def attempt(name, work, *args):
    """跑一篇的工作；出錯不停下來，印出哪一篇、什麼錯，回傳成功與否。name：篇名；work：要跑的函式；args：給它的參數。"""
    with concurrent.futures.ThreadPoolExecutor(1) as pool:
        error = pool.submit(work, *args).exception()
    {True: lambda: print(f'失敗 {name}：{error!r}', flush=True), False: lambda: None}[error is not None]()
    return error is None


def get(url):
    """讀一個網址，回傳內容的位元組。url：要讀的網址。"""
    return urllib.request.urlopen(urllib.request.Request(url, headers=HEADERS), timeout=120).read()


def pages(wanted):
    """列出要做的篇名：/patterns 上的每一篇，有接篇名就只留那幾篇。wanted：使用者指定的篇名。"""
    found = sorted(set(re.findall(r'/patterns/([a-z0-9-]+)', get(SITE + '/patterns').decode('utf-8'))))
    return {True: lambda: list(filter(wanted.__contains__, found)), False: lambda: found}[bool(wanted)]()


def write(name, text):
    """把一篇的結果寫成 /out/<篇名>.txt，第一行是那一篇的網址；先寫成 .part 再改名，寫到一半中斷不會被當成轉過。name：篇名；text：逐字稿或「沒有旁白」。"""
    part = OUT / f'{name}.part'
    part.write_text(f'{SITE}/patterns/{name}\n\n{text}\n', encoding='utf-8')
    part.replace(OUT / f'{name}.txt')


def download(name, video):
    """把一篇的影片下載成 /work/<篇名>.mp4；先寫成 .part，下載完整才改名。name：篇名；video：影片網址。"""
    part = WORK / f'{name}.part'
    part.write_bytes(get(video))
    part.rename(WORK / f'{name}.mp4')


def fetch_one(name):
    """下載一篇的影片；頁面上沒有影片的只印出來、不寫檔，之後網站補上影片時再跑就會抓到。name：篇名。"""
    video = (re.findall(r'https://[^"\\\s]+\.mp4', get(f'{SITE}/patterns/{name}').decode('utf-8')) + [''])[0]
    {True: lambda: download(name, video), False: lambda: None}[bool(video)]()
    print({True: f'下載 {name}', False: f'{NO_VIDEO} {name}'}[bool(video)], flush=True)


def fetch(wanted):
    """下載模型和還沒轉過的影片，同時下載 DOWNLOADS 支。wanted：使用者指定的篇名。"""
    from huggingface_hub import snapshot_download
    snapshot_download(MODEL)
    todo = list(filter(lambda name: not (OUT / f'{name}.txt').exists(), pages(wanted)))
    print(f'要轉 {len(todo)} 篇', flush=True)
    with concurrent.futures.ThreadPoolExecutor(DOWNLOADS) as pool:
        return all(pool.map(lambda name: attempt(name, fetch_one, name), todo))


def transcribe_one(model, video):
    """把一支影片轉成文字、寫檔、刪掉影片；沒有人聲的寫「沒有旁白」。model：Whisper 模型；video：影片檔。"""
    segments, _ = model.transcribe(str(video), language='en', vad_filter=True)
    text = '\n'.join(segment.text.strip() for segment in segments)
    write(video.stem, {True: text, False: NO_SPEECH}[bool(text)])
    video.unlink()
    print(f'轉好 {video.stem}', flush=True)


def transcribe(wanted):
    """把 /work 裡每一支影片轉成文字，同時轉 WORKERS 支；轉失敗的不寫檔，下次再跑。wanted：不用，只為了和 fetch 同一種呼叫法。"""
    from faster_whisper import WhisperModel
    model = WhisperModel(MODEL, device='cpu', compute_type='int8', cpu_threads=THREADS, num_workers=WORKERS)
    with concurrent.futures.ThreadPoolExecutor(WORKERS) as pool:
        return all(pool.map(lambda video: attempt(video.stem, transcribe_one, model, video), sorted(WORK.glob('*.mp4'))))


# 有任何一篇失敗，結束碼是 1，run.sh 會照樣往下做完，最後回報失敗
sys.exit(int(not {'fetch': fetch, 'transcribe': transcribe}[sys.argv[1]](set(sys.argv[2:]))))
