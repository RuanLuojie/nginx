# 影片轉文字用的映像：faster-whisper 和它要的每一個套件，版本都固定在 requirements.txt，每次建出來都一樣。
# av 用 18.1.1：19 版拿掉了 faster-whisper 讀影片時用的 metadata_errors 參數；只裝現成的 wheel，不在容器裡編譯。
FROM python:3.12-slim
COPY requirements.txt /app/requirements.txt
RUN pip install --no-cache-dir --only-binary=:all: -r /app/requirements.txt
ENV HF_HOME=/models HF_HUB_DISABLE_TELEMETRY=1 PYTHONDONTWRITEBYTECODE=1
COPY transcript.py /app/transcript.py
ENTRYPOINT ["python", "/app/transcript.py"]
