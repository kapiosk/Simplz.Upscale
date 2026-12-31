# Redraws fine detail with FlashVSR on an AMD graphics card, for the restoration worker. See docs/worker.md.
FROM rocm/pytorch:rocm10.1.0_ubuntu24.04_py3.12_pytorch_release_2.14.0
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg git && rm -rf /var/lib/apt/lists/* && echo /usr/lib/wsl/lib > /etc/ld.so.conf.d/dxg.conf
RUN pip install --no-cache-dir --break-system-packages einops safetensors "omegaconf>=2.3" "diffusers>=0.33.1" "peft>=0.17" opencv-python-headless transformers accelerate psutil tqdm imageio imageio-ffmpeg sentencepiece ftfy pandas torchsde matplotlib modelscope
RUN git init -q /flashvsr && cd /flashvsr && git fetch -q --depth 1 https://github.com/OpenImagingLab/FlashVSR 0d403ee351905cb1d5eb802855cc4c1f0f4cf929 && git checkout -q FETCH_HEAD && rm -rf .git examples/WanVSR/inputs examples/WanVSR/assets
COPY *.py /app/
ENV HSA_ENABLE_DXG_DETECTION=1 MIOPEN_FIND_MODE=2 MIOPEN_USER_DB_PATH=/models/cache/db MIOPEN_CUSTOM_CACHE_DIR=/models/cache/bin PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1
VOLUME /models
EXPOSE 8080
CMD ["sh", "-c", "ldconfig 2>/dev/null; exec python3 /app/service.py"]
