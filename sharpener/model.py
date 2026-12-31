"""Redraws videos one after another. Reads a job per line, "<input> <output> <pictures to leave out at the start>", and reports on standard output.
A video goes through in pieces of eight pictures, so its length does not matter for the memory."""
import json, os, subprocess, sys
import numpy as np, torch, torch.nn.functional as F

os.chdir('/flashvsr/examples/WanVSR'); sys.path[:0] = ['/app', '/flashvsr', '.']
report, sys.stdout = sys.stdout, sys.stderr # the libraries print too
import transformers.modeling_utils as names
if not hasattr(names, 'PretrainedConfig'): names.PretrainedConfig = names.PreTrainedConfig # renamed in newer versions
from diffsynth import ModelManager, FlashVSRTinyLongPipeline
from diffsynth.pipelines.flashvsr_tiny_long import model_fn_wan_video
from utils.utils import Causal_LQ4x_Proj
from utils.TCDecoder import build_tcdecoder

MODELS, TYPE = '/models/flashvsr/', torch.bfloat16

def say(text): print(text, file=report, flush=True)

def check():
    """On some AMD cards under Windows, now and then a program gets wrong sums from its first moment to its last. Then a new one has to take over."""
    x, m = torch.randint(0, 255, (25, 1024, 896), dtype=torch.uint8), torch.randn(1024, 1024); n = torch.arange(1000.)
    if not (torch.equal(x.cuda().float().cpu(), x.float()) and abs(x.float().cuda().sum().item() / x.sum().item() - 1) < 1e-3
            and (m.cuda() @ m.cuda()).cpu().sub(m @ m).abs().max() < .05 and torch.equal(n.cuda().cumsum(0).cpu(), n.cumsum(0))):
        say('unwell'); sys.exit(1)

def load():
    manager = ModelManager(torch_dtype=TYPE, device='cpu'); manager.load_models([MODELS + 'diffusion_pytorch_model_streaming_dmd.safetensors'])
    pipe = FlashVSRTinyLongPipeline.from_model_manager(manager, device='cuda'); dit = pipe.denoising_model()
    dit.LQ_proj_in = Causal_LQ4x_Proj(in_dim=3, out_dim=1536, layer_num=1).to('cuda', dtype=TYPE)
    dit.LQ_proj_in.load_state_dict(torch.load(MODELS + 'LQ_proj_in.ckpt', map_location='cpu', weights_only=True))
    pipe.TCDecoder = build_tcdecoder(new_channels=[512, 256, 128, 128], new_latent_channels=784)
    pipe.TCDecoder.load_state_dict(torch.load(MODELS + 'TCDecoder.ckpt', map_location='cpu', weights_only=True), strict=False)
    pipe.to('cuda'); pipe.enable_vram_management(num_persistent_param_in_dit=None); pipe.init_cross_kv(); pipe.load_models_to_device(['dit', 'vae'])
    return pipe

def probe(file):
    s = json.loads(subprocess.check_output(['ffprobe', '-v', 'error', '-select_streams', 'v:0', '-count_packets', '-show_entries',
        'stream=width,height,sample_aspect_ratio,r_frame_rate,color_space,nb_read_packets', '-of', 'json', file]))['streams'][0]
    a, b = map(int, s.get('sample_aspect_ratio', '1:1').split(':')); shape = s['width'] * (a / b if a and b else 1) / s['height']
    # Tape and small film show no more at 1024 lines than at 768, which takes half the time. The model works in blocks of 128.
    short = 768 if min(s['width'], s['height']) <= 576 else 1024; long = min(short * 15 // 8 // 128 * 128, max(short, round(short * max(shape, 1 / shape) / 128) * 128))
    return *((long, short) if shape >= 1 else (short, long)), s['r_frame_rate'], 'bt709' if s.get('color_space') == 'bt709' else 'smpte170m', int(s['nb_read_packets'])

class Pictures:
    """The input by picture number. The last one repeats, and pictures that are no longer needed are dropped."""
    def __init__(self, file, w, h):
        self.w, self.h, self.first, self.kept, self.ended = w, h, 0, [], False
        self.process = subprocess.Popen(['ffmpeg', '-v', 'error', '-i', file, '-vf', f'scale={w}:{h}:flags=bicubic', '-fps_mode', 'passthrough', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-'], stdout=subprocess.PIPE)
    def __call__(self, a, b, drop=False):
        while self.first + len(self.kept) < b:
            data = b'' if self.ended else self.process.stdout.read(self.w * self.h * 3)
            if len(data) == self.w * self.h * 3: self.kept.append(torch.from_numpy(np.frombuffer(data, np.uint8).reshape(self.h, self.w, 3).copy()))
            elif not self.kept: raise RuntimeError('the video has no pictures')
            else: self.ended = True; self.kept.append(self.kept[-1])
        x = (torch.stack(self.kept[a - self.first:b - self.first]).float() / 127.5 - 1).to(TYPE).permute(3, 0, 1, 2)[None].contiguous().cuda()
        if drop: self.kept, self.first = self.kept[b - self.first:], b
        return x

@torch.no_grad()
def redraw(pipe, source, target, skip):
    w, h, rate, matrix, total = probe(source); pictures = Pictures(source, w, h)
    dit, blocks = pipe.dit, len(pipe.dit.blocks); dit.LQ_proj_in.clear_cache(); pipe.TCDecoder.clean_mem()
    noise = torch.Generator('cuda').manual_seed(0); keys, values = [None] * blocks, [None] * blocks; done = step = 0
    out = subprocess.Popen(['ffmpeg', '-v', 'error', '-y', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{w}x{h}', '-r', rate, '-i', '-', '-vf', f'scale=out_color_matrix={matrix}:out_range=tv,format=yuv420p',
        '-c:v', 'libx264', '-preset', 'veryfast', '-crf', '10', '-bf', '0', '-colorspace', matrix, '-color_range', 'tv', target], stdin=subprocess.PIPE)
    try:
        while done < total:
            # The first step looks at 25 pictures and gives 21; every next one looks at 8 more and gives 8.
            starts = [(max(0, i * 4 - 3), (i + 1) * 4 - 3) for i in range(7)] if step == 0 else [(step * 8 + 17 + i * 4, step * 8 + 21 + i * 4) for i in range(2)]
            seen = None
            for a, b in starts:
                part = dit.LQ_proj_in.stream_forward(pictures(a, b))
                if part is not None: seen = part if seen is None else [torch.cat([x, y], 1) for x, y in zip(seen, part)]
            x = torch.randn((1, 16, 6 if step == 0 else 2, h // 8, w // 8), generator=noise, device='cuda', dtype=TYPE)
            guess, keys, values = model_fn_wan_video(dit, x=x, timestep=pipe.timestep, context=None, LQ_latents=seen, is_full_block=False, is_stream=True, pre_cache_k=keys, pre_cache_v=values,
                topk_ratio=2.0 * 768 * 1280 / (h * w), kv_ratio=3.0, cur_process_idx=step, t_mod=pipe.t_mod, t=pipe.t, local_range=11)
            like = pictures(done, 21 + step * 8, drop=True)
            new = pipe.TCDecoder.decode_video((x - guess).transpose(1, 2), parallel=False, show_progress_bar=False, cond=like).transpose(1, 2).mul_(2).sub_(1)
            new = pipe.ColorCorrector(new, like, clip_range=(-1, 1), chunk_size=None, method='adain')[0].float()
            new = new.cpu(); small = lambda p: F.avg_pool2d(p.float().cpu().transpose(0, 1), 64)
            # Redrawn or not, from a distance it has to be the same picture. This also catches broken numbers.
            if not (small(new) - small(like[0])).abs().mean() < .1: raise RuntimeError('the graphics card returned a broken picture')
            new = new[:, max(0, skip - done):total - done] # leaves out the start, which only led in, and repeats at the end
            if new.shape[1]: out.stdin.write(((new.clamp(-1, 1) + 1) * 127.5).round().byte().permute(1, 2, 3, 0).contiguous().numpy().tobytes())
            done += like.shape[2]; step += 1; say(f'at {min(done, total)}')
    finally:
        pictures.process.kill(); out.stdin.close(); code = out.wait()
    if code: raise RuntimeError('the result could not be written')

check(); pipe = load(); check(); say('ready')
for line in sys.stdin:
    source, target, skip = line.split()
    try: redraw(pipe, source, target, int(skip)); say('done')
    except Exception as e: say('failed ' + ' '.join(str(e).split())[:300]); sys.exit(1) # start clean for the next one
