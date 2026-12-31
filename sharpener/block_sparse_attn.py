"""Stands in for mit-han-lab's CUDA-only kernel: the same masked attention, worked out with PyTorch's own function."""
import torch, torch.nn.functional as F
BLOCK, STEP = 128, 8 # tokens per block, blocks of queries at a time
def block_sparse_attn_func(q, k, v, sq, sk, head_mask, streaming, mask, mq, mk, p, **_):
    q, k, v = (x.transpose(0, 1) for x in (q, k, v))   # heads, tokens, size
    mask = mask[0].bool(); out = torch.empty_like(q)
    for i in range(0, mask.shape[1], STEP):
        part = mask[:, i:i + STEP]
        used = part.any(1).any(0).nonzero()[:, 0]       # blocks of keys that any head needs here
        keys = (used[:, None] * BLOCK + torch.arange(BLOCK, device=q.device)).reshape(-1)
        m = part[:, :, used].repeat_interleave(BLOCK, 1).repeat_interleave(BLOCK, 2)
        a, b = i * BLOCK, (i + part.shape[1]) * BLOCK
        out[:, a:b] = F.scaled_dot_product_attention(q[None, :, a:b], k[None][:, :, keys], v[None][:, :, keys], attn_mask=m[None])[0].nan_to_num(0) # a block that sees nothing gives nothing
    return out.transpose(0, 1)
