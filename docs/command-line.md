# Command-line tool

Restores and upscales the videos in a folder, without the web app. Set up the [requirements](worker.md#requirements) first.

```powershell
copy jobs.example.json jobs.json     # then list your videos in it
dotnet run -c Release -- "C:\path\to\Videos"
```

It is safe to stop. Run it again and it continues from the last finished segment, and skips finished videos.

Try settings on a few seconds first. This writes `<name>.preview.mkv`:

```powershell
dotnet run -c Release -- "C:\path\to\Videos" --file "Holiday 1994.mp4" --strength 0.4 --start 60 --duration 5
```

## What it does to each video

1. Removes compression blocks and light noise, at a constant frame rate, cut into 60-second segments.
2. Upscales each segment 2x with Video2X (`realesr-animevideov3`).
3. Mixes it with the resized original, in square pixels, at 1080 to 1440 lines.
4. Joins the segments and copies the original sound across.

The fast Real-ESRGAN video model gives clean edges but, at full strength, makes faces look drawn. Mixing keeps the clean
edges and a natural look.

Frame counts are checked at every step, and the final length against the original. The result is `<name>.upscaled.mkv`,
or `<name>.restored.mkv` when the job has a `restore` block.

## jobs.json

| Field | Meaning |
|---|---|
| `file` | Video name inside the folder |
| `strength` | How much AI picture to mix in, 0 to 1. Lower it when faces look drawn |
| `aiInputHeight` | Optional. Shrinks the picture before the AI pass, for soft video stored larger than its real detail |
| `redraw` | Optional. `true` redraws fine detail with a much heavier model, see [Redrawing detail](worker.md#redrawing-detail-optional) |
| `restore` | Optional. Repairs old tape or film first, see below |

### restore

Only `denoise` and `balance` are required.

| Setting | What it does |
|---|---|
| `denoise` | FFmpeg `hqdn3d` strengths |
| `balance` | How far each scene is pulled towards neutral colour, 0 to 1 |
| `lift` | Brightens midtones, 0 to 1 |
| `saturation` | Colour strength, 1 keeps it |
| `crop` | `width:height:x:y`, removes damaged edges |
| `clarity` | Clearer picture, 0 to 1: opens dark areas, uses the full range from black to white, tames strong tints and adds local contrast, scene by scene |
| `findStripes` | Looks for a fine vertical stripe pattern and removes it when there is one |
| `steady` | Evens out brightness that swings up and down quickly, only in the parts that do |
| `stripeFrequency` | Removes a fine vertical stripe pattern (cycles per pixel) |
| `soundNoiseReduction` | Cleans and levels the sound, with this much hiss reduction in dB |

Scenes are found automatically and each gets its own colour correction. Computer-made title cards are left alone. While
a video is being processed, `work/<name>/scenes.txt` lists its scenes.

## Notes

- Video2X 6.4.0 drops the last two frames of input that contains B-frames, so the intermediate files are encoded
  without them.
- `realesrgan-plus` looks a little more natural but took about 2 seconds per frame here.
